using Mauren.Extensions.Plugins.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins.Hosting
{
    /// <summary>
    /// A background service that listens for plugin load events 
    /// and automatically starts or stops <see cref="IHostedService"/> 
    /// instances provided by loaded plugin containers.
    /// </summary>
    /// 
    /// <typeparam name="TContract">
    /// The plugin contract <see langword="interface"/> or 
    /// base <see langword="class"/> <see langword="type"/>.
    /// </typeparam>
    internal class HostedServiceManager<TContract> : BackgroundService, IPluginLifecycleHandler<TContract>
    {
        /// <summary>
        /// The <see cref="ILogger{TCategoryName}"/> used to record operation logs.
        /// </summary>
        private readonly ILogger<HostedServiceManager<TContract>> _logger;

        /// <summary>
        /// The host application's lifetime.
        /// </summary>
        private readonly IHostApplicationLifetime _hostApplicationLifetime;

        /// <summary>
        /// The plugin loader service.
        /// </summary>
        private readonly IPluginLoader<TContract> _pluginLoader;

        /// <summary>
        /// A thread-safe registry tracking running hosted services, keyed by the 
        /// plugin context identifier.
        /// </summary>
        private readonly ConcurrentDictionary<String, IEnumerable<IHostedService>> _runningHostedServices;

        /// <summary>
        /// Initializes a new instance of the <see cref="HostedServiceManager{TContract}"/>
        /// <see langword="class"/>.
        /// </summary>
        /// 
        /// <param name="logger">
        /// The <see cref="ILogger{TCategoryName}"/> used to record service lifecycle events.
        /// </param>
        /// 
        /// <param name="pluginLoader">
        /// The plugin loader orchestrating plugin lifecycles.
        /// </param>
        /// 
        /// <param name="hostApplicationLifetime">
        /// The host application lifetime used to coordinate graceful shutdowns.
        /// </param>
        public HostedServiceManager(ILogger<HostedServiceManager<TContract>> logger, IPluginLoader<TContract> pluginLoader,
            IHostApplicationLifetime hostApplicationLifetime)
        {
            _logger = logger;
            _pluginLoader = pluginLoader;
            _hostApplicationLifetime = hostApplicationLifetime;

            _runningHostedServices = new();
        }

        /// <inheritdoc/>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Subscribe to plugin lifecycle notifications
            using IDisposable subscription = _pluginLoader.Subscribe(this);

            // Catch up on plugins that were loaded before this service started; the subscription above
            // happens first so no plugin can be missed, and RunAsync ignores plugins it already started
            foreach (IPluginContext<TContract> pluginContext in _pluginLoader.Plugins)
            {
                // Skip plugins that were unloaded since the snapshot was taken
                if (_pluginLoader.Plugins.Contains(pluginContext) is false) continue;

                await RunAsync(pluginContext).ConfigureAwait(false);
            }

            try
            {
                // Keep the background service alive indefinitely until cancellation is requested
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken).ConfigureAwait(false);
            }
            // Swallow exception; expected behavior during graceful shutdown
            catch (OperationCanceledException) { }
        }

        /// <inheritdoc/>
        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            try
            {
                // Stop the background loop first, which also unsubscribes from the plugin loader so
                // that no plugin can start new hosted services while they are being stopped below
                await base.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Ensure all running plugin services stop gracefully when the host application stops
                await StopAllAsync().ConfigureAwait(false);
            }
        }

        /// <inheritdoc/>
        ValueTask IPluginLifecycleHandler<TContract>.OnLoadedAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken)
        {
            return new ValueTask(RunAsync(plugin));
        }

        /// <inheritdoc/>
        ValueTask IPluginLifecycleHandler<TContract>.OnUnloadingAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken)
        {
            // The loader waits for this to complete before disposing the plugin's service provider
            return new ValueTask(StopPluginAsync(plugin.Id));
        }

        /// <summary>
        /// Resolves and starts all <see cref="IHostedService"/> instances 
        /// registered in the plugin's child container.
        /// </summary>
        /// 
        /// <param name="pluginContext">
        /// </param>
        /// 
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous run operation.
        /// </returns>
        private async Task RunAsync(IPluginContext<TContract> pluginContext)
        {
            try
            {
                // Get a collection of all hosted services from the plugin context's service provider
                List<IHostedService> hostedServices = pluginContext.Provider.GetServices<IHostedService>()
                    .Where((IHostedService hostedService) =>
                    {
                        // Get the Assembly in which the hosted service is defined
                        Assembly serviceAssembly = hostedService.GetType().Assembly;
                        // Get the Assembly Load Context's assemblies
                        IEnumerable<Assembly> contextAssemblies = pluginContext.Context.Assemblies;

                        return contextAssemblies.Contains(serviceAssembly);
                    })
                    .ToList();

                // If no hosted services were found, return
                if (hostedServices.Count == 0) return;

                if (_logger.IsEnabled(LogLevel.Information))
                    _logger.Log(LogLevel.Information, "Starting {count} hosted services for plugin {id}", hostedServices.Count, pluginContext.Id);

                // Reserve the plugin's slot before starting anything; if one is already held, the plugin
                // was started already (e.g. seen by both the catch-up snapshot and the loaded event)
                List<IHostedService> reservation = new();
                if (_runningHostedServices.TryAdd(pluginContext.Id, reservation) is false) return;

                // Iterate over the collection of hosted services
                foreach (IHostedService hostedService in hostedServices)
                {
                    try
                    {
                        // Start the hosted service and provide the host application's stopping cancellation token
                        await hostedService.StartAsync(_hostApplicationLifetime.ApplicationStopping).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        if (_logger.IsEnabled(LogLevel.Error))
                            _logger.Log(LogLevel.Error, exception, "Plugin hosted service '{serviceType}' in plugin '{pluginId}' failed to start.", hostedService.GetType(), pluginContext.Id);
                    }
                }

                // Replace the reservation with the started hosted services
                if (_runningHostedServices.TryUpdate(pluginContext.Id, hostedServices, reservation) is false)
                {
                    // The plugin was unloaded while its services were starting; stop them again
                    await StopHostedServicesAsync(pluginContext.Id, hostedServices).ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                if (_logger.IsEnabled(LogLevel.Error))
                    _logger.Log(LogLevel.Error, exception, "Could not resolve or start hosted services from plugin {pluginId}", pluginContext.Id);
            }
        }

        /// <summary>
        /// Stops all running <see cref="IHostedService"/> instances 
        /// associated with the provided plugin identifier.
        /// </summary>
        /// 
        /// <param name="pluginId">
        /// The identifier of the plugin to stop.
        /// </param>
        /// 
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous stop operation.
        /// </returns>
        private async Task StopPluginAsync(String pluginId)
        {
            // Try to remove the hosted services from the registry under the plugin context's id
            if (_runningHostedServices.TryRemove(pluginId, out IEnumerable<IHostedService>? hostedServices) is false)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                    _logger.Log(LogLevel.Debug, "No hosted services were running for plugin '{pluginId}'", pluginId);

                // Return, nothing to do
                return;
            }

            await StopHostedServicesAsync(pluginId, hostedServices).ConfigureAwait(false);
        }

        /// <summary>
        /// Stops the provided <see cref="IHostedService"/> instances belonging to the specified plugin.
        /// </summary>
        /// 
        /// <param name="pluginId">
        /// The identifier of the plugin the hosted services belong to.
        /// </param>
        /// 
        /// <param name="hostedServices">
        /// The hosted services to stop.
        /// </param>
        /// 
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous stop operation.
        /// </returns>
        private async Task StopHostedServicesAsync(String pluginId, IEnumerable<IHostedService> hostedServices)
        {
            // Nothing to do (and nothing to log) for an empty reservation
            if (hostedServices.Any() is false) return;

            if (_logger.IsEnabled(LogLevel.Information))
                _logger.Log(LogLevel.Information, "Stopping {count} hosted services for plugin {id}", hostedServices.Count(), pluginId);

            IEnumerable<Task> stopHostedServiceTasks = hostedServices.Select(async (IHostedService hostedService) =>
            {
                try
                {
                    // Provide a bounded timeout cancellation token source for standard graceful shutdowns
                    using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(5));

                    // Stop the hosted service
                    await hostedService.StopAsync(cancellationTokenSource.Token).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    if (_logger.IsEnabled(LogLevel.Error))
                        _logger.Log(LogLevel.Error, exception, "Plugin hosted service '{serviceType}' in plugin '{pluginId}' failed to stop.", hostedService.GetType(), pluginId);
                }
            });

            // Wait for all hosted services to stop
            await Task.WhenAll(stopHostedServiceTasks);
        }

        /// <summary>
        /// Stops all <see cref="IHostedService"/> instances 
        /// across all loaded plugins during a host application shutdown sequence.
        /// </summary>
        /// 
        /// <returns>
        /// A <see cref="Task"/> that represents the asynchronous stop operation.
        /// </returns>
        private async Task StopAllAsync()
        {
            // Get a collection of all hosted service shutdown tasks
            IEnumerable<Task> stopHostedServiceTasks = _runningHostedServices.Keys.Select(StopPluginAsync);

            // Wait for all hosted services to stop
            await Task.WhenAll(stopHostedServiceTasks).ConfigureAwait(false);
        }
    }
}
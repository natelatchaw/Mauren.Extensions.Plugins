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
using Microsoft.Extensions.Options;

namespace Mauren.Extensions.Plugins.Hosting;

/// <summary>
/// A hosted service that listens for plugin load events
/// and automatically starts or stops <see cref="IHostedService"/>
/// instances provided by loaded plugin containers.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract <see langword="interface"/> or
/// base <see langword="class"/> <see langword="type"/>.
/// </typeparam>
internal sealed class HostedServiceManager<TContract> : IHostedService, IPluginLifecycleHandler<TContract>, IDisposable
{
    /// <summary>
    /// The <see cref="ILogger{TCategoryName}"/> used to record operation logs.
    /// </summary>
    private readonly ILogger<HostedServiceManager<TContract>> _logger;

    /// <summary>
    /// The timeout applied when stopping plugin hosted services.
    /// </summary>
    private readonly TimeSpan _shutdownTimeout;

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
    private readonly ConcurrentDictionary<String, PluginHostedServicesEntry> _runningHostedServices;

    /// <summary>
    /// The active subscription handle registered with <see cref="_pluginLoader"/> while the host is running.
    /// </summary>
    private IDisposable? _subscription;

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
    ///
    /// <param name="hostOptions">
    /// Optional host options supplying <see cref="HostOptions.ShutdownTimeout"/>.
    /// </param>
    public HostedServiceManager(ILogger<HostedServiceManager<TContract>> logger, IPluginLoader<TContract> pluginLoader,
        IHostApplicationLifetime hostApplicationLifetime, IOptions<HostOptions>? hostOptions = null)
    {
        _logger = logger;
        _pluginLoader = pluginLoader;
        _hostApplicationLifetime = hostApplicationLifetime;
        _shutdownTimeout = hostOptions?.Value.ShutdownTimeout ?? TimeSpan.FromSeconds(5);

        _runningHostedServices = new();
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Subscribe to plugin lifecycle notifications synchronously during host startup so that
        // plugins loaded immediately after StartAsync completes are never missed
        IDisposable subscription = _pluginLoader.Subscribe(this);
        Interlocked.Exchange(ref _subscription, subscription)?.Dispose();

        // Subscribe before snapshotting so concurrent loads cannot be missed;
        // duplicate observations are safe because handling is idempotent
        foreach (IPluginContext<TContract> pluginContext in _pluginLoader.Plugins)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Skip plugins that were unloaded or reloaded since the snapshot was taken
            if (!_pluginLoader.TryGetPlugin(pluginContext.Id, out IPluginContext<TContract>? current) ||
                !ReferenceEquals(current, pluginContext))
            {
                continue;
            }
            
            await RunAsync(pluginContext, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Unsubscribe from the plugin loader first so no plugin can start new hosted services
        // while existing ones are being stopped below
        Interlocked.Exchange(ref _subscription, null)?.Dispose();

        // Ensure all running plugin services stop gracefully when the host application stops
        await StopAllAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Interlocked.Exchange(ref _subscription, null)?.Dispose();

        foreach (String pluginId in _runningHostedServices.Keys)
        {
            if (_runningHostedServices.TryRemove(pluginId, out PluginHostedServicesEntry? entry))
            {
                entry.DisposeTokenSource();
            }
        }
    }

    /// <inheritdoc/>
    ValueTask IPluginLifecycleHandler<TContract>.OnLoadedAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken)
    {
        return new ValueTask(RunAsync(plugin, cancellationToken));
    }

    /// <inheritdoc/>
    ValueTask IPluginLifecycleHandler<TContract>.OnUnloadingAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken)
    {
        // The loader waits for this to complete before disposing the plugin's service provider
        return new ValueTask(StopPluginAsync(plugin.Id, cancellationToken));
    }

    /// <summary>
    /// Resolves and starts all <see cref="IHostedService"/> instances
    /// registered in the plugin's child container.
    /// </summary>
    ///
    /// <param name="pluginContext">
    /// The loaded <see cref="IPluginContext{TContract}"/> whose plugin-defined hosted services should be started.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token used to observe startup cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous run operation.
    /// </returns>
    private async Task RunAsync(IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
    {
        try
        {
            // Get the Assembly Load Context's assemblies
            HashSet<Assembly> contextAssemblies = [.. pluginContext.Context.Assemblies];
            // Get a collection of all hosted services from the plugin context's service provider
            List<IHostedService> hostedServices = pluginContext.Provider
                .GetServices<IHostedService>()
                .Where(hostedService =>
                {
                    // Get the Assembly in which the hosted service is defined
                    Assembly serviceAssembly = hostedService.GetType().Assembly;

                    return contextAssemblies.Contains(serviceAssembly);
                })
                .ToList();

            // If no hosted services were found, return
            if (hostedServices.Count == 0) return;

            if (_logger.IsEnabled(LogLevel.Information))
                _logger.Log(LogLevel.Information, "Starting {count} hosted services for plugin {id}",
                    hostedServices.Count, pluginContext.Id);

            // Link a per-plugin token to host shutdown so callbacks registered by plugin services
            // are detached from ApplicationStopping when this plugin unloads
            CancellationTokenSource stoppingTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
                _hostApplicationLifetime.ApplicationStopping);
            CancellationToken stoppingToken = stoppingTokenSource.Token;

            // Reserve the plugin's slot before starting anything; if one is already held, the plugin
            // was started already (e.g. seen by both the catch-up snapshot and the loaded event)
            PluginHostedServicesEntry reservation = new([], stoppingTokenSource);
            if (!_runningHostedServices.TryAdd(pluginContext.Id, reservation))
            {
                reservation.DisposeTokenSource();
                return;
            }

            List<IHostedService> startedServices = [];
            Boolean promoted = false;
            try
            {
                // Create a linked CTS from the host cancellation token
                using CancellationTokenSource startTokenSource =
                    CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, cancellationToken);

                // Iterate over the collection of hosted services
                foreach (IHostedService hostedService in hostedServices)
                {
                    if (startTokenSource.IsCancellationRequested) break;

                    try
                    {
                        if (hostedService is IHostedLifecycleService lifecycleService)
                        {
                            await lifecycleService.StartingAsync(startTokenSource.Token).ConfigureAwait(false);
                        }

                        // Start the hosted service and provide the per-plugin stopping cancellation token
                        await hostedService.StartAsync(stoppingToken).ConfigureAwait(false);
                        // Add the hosted service that was started to the list of started services
                        startedServices.Add(hostedService);

                        if (hostedService is IHostedLifecycleService startedLifecycleService)
                        {
                            await startedLifecycleService.StartedAsync(startTokenSource.Token).ConfigureAwait(false);
                        }
                    }
                    catch (Exception exception)
                    {
                        if (_logger.IsEnabled(LogLevel.Error))
                        {
                            _logger.Log(LogLevel.Error, exception,
                                "Plugin hosted service '{serviceType}' in plugin '{pluginId}' failed to start.",
                                hostedService.GetType(), pluginContext.Id);
                        }
                    }
                }

                PluginHostedServicesEntry active = new(startedServices, stoppingTokenSource);
                // Replace the reservation with the started hosted services
                if (_runningHostedServices.TryUpdate(pluginContext.Id, active, reservation))
                {
                    promoted = true;
                }
                else
                {
                    // The plugin was unloaded while its services were starting; stop them and release the CTS
                    await StopEntryAsync(pluginContext.Id, active, cancellationToken).ConfigureAwait(false);
                    promoted = true;
                }
            }
            finally
            {
                // Clean up the reservation if an unexpected exception occurred before promotion
                if (!promoted)
                {
                    _runningHostedServices.TryRemove(
                        new KeyValuePair<String, PluginHostedServicesEntry>(pluginContext.Id, reservation));
                    reservation.Cancel();
                    reservation.DisposeTokenSource();
                }
            }
        }
        catch (Exception exception)
        {
            if (_logger.IsEnabled(LogLevel.Error))
                _logger.Log(LogLevel.Error, exception,
                    "Could not resolve or start hosted services from plugin {pluginId}", pluginContext.Id);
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
    /// <param name="cancellationToken">
    /// A token used to observe shutdown cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous stop operation.
    /// </returns>
    private async Task StopPluginAsync(String pluginId, CancellationToken cancellationToken)
    {
        // Try to remove the hosted services from the registry under the plugin context's id
        if (!_runningHostedServices.TryRemove(pluginId, out PluginHostedServicesEntry? entry))
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Log(LogLevel.Debug, "No hosted services were running for plugin '{pluginId}'", pluginId);
            }

            // Return, nothing to do
            return;
        }

        await StopEntryAsync(pluginId, entry, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Cancels the plugin's linked stopping token, stops all hosted services in <paramref name="entry"/>,
    /// and disposes the linked <see cref="CancellationTokenSource"/> to detach from host shutdown.
    /// </summary>
    ///
    /// <param name="pluginId">
    /// The identifier of the plugin being stopped.
    /// </param>
    ///
    /// <param name="entry">
    /// The tracked <see cref="PluginHostedServicesEntry"/> containing the plugin's hosted services
    /// and linked stopping token source.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token used to observe shutdown cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous stop operation.
    /// </returns>
    private async Task StopEntryAsync(String pluginId, PluginHostedServicesEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            entry.Cancel();
            await StopHostedServicesAsync(pluginId, entry.Services, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            entry.DisposeTokenSource();
        }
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
    /// <param name="cancellationToken">
    /// A token used to observe shutdown cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous stop operation.
    /// </returns>
    private async Task StopHostedServicesAsync(String pluginId, IReadOnlyList<IHostedService> hostedServices, CancellationToken cancellationToken)
    {
        // Nothing to do (and nothing to log) for an empty reservation
        if (hostedServices.Count == 0) return;

        if (_logger.IsEnabled(LogLevel.Information))
            _logger.Log(LogLevel.Information, "Stopping {count} hosted services for plugin {id}", hostedServices.Count, pluginId);

        IEnumerable<Task> stopHostedServiceTasks = hostedServices.Select(async hostedService =>
        {
            // Bound shutdown to the configured host ShutdownTimeout and caller cancellation token
            using CancellationTokenSource timeoutSource = new(_shutdownTimeout);
            using CancellationTokenSource linkedSource =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);

            // Execute each lifecycle phase independently so a failing StoppingAsync never skips StopAsync
            if (hostedService is IHostedLifecycleService stoppingLifecycleService)
            {
                try
                {
                    await stoppingLifecycleService.StoppingAsync(linkedSource.Token).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    if (_logger.IsEnabled(LogLevel.Error))
                        _logger.Log(LogLevel.Error, exception, "Plugin hosted service '{serviceType}' in plugin '{pluginId}' failed during StoppingAsync.", hostedService.GetType(), pluginId);
                }
            }

            try
            {
                // Stop the hosted service
                await hostedService.StopAsync(linkedSource.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                if (_logger.IsEnabled(LogLevel.Error))
                    _logger.Log(LogLevel.Error, exception, "Plugin hosted service '{serviceType}' in plugin '{pluginId}' failed to stop.", hostedService.GetType(), pluginId);
            }

            if (hostedService is IHostedLifecycleService stoppedLifecycleService)
            {
                try
                {
                    await stoppedLifecycleService.StoppedAsync(linkedSource.Token).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    if (_logger.IsEnabled(LogLevel.Error))
                        _logger.Log(LogLevel.Error, exception, "Plugin hosted service '{serviceType}' in plugin '{pluginId}' failed during StoppedAsync.", hostedService.GetType(), pluginId);
                }
            }
        });

        // Wait for all hosted services to stop
        await Task.WhenAll(stopHostedServiceTasks).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops all <see cref="IHostedService"/> instances
    /// across all loaded plugins during a host application shutdown sequence.
    /// </summary>
    ///
    /// <param name="cancellationToken">
    /// A token used to observe shutdown cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous stop operation.
    /// </returns>
    private async Task StopAllAsync(CancellationToken cancellationToken)
    {
        // Get a collection of all hosted service shutdown tasks
        IEnumerable<Task> stopHostedServiceTasks = _runningHostedServices.Keys
            .Select(pluginId => StopPluginAsync(pluginId, cancellationToken));

        // Wait for all hosted services to stop
        await Task.WhenAll(stopHostedServiceTasks).ConfigureAwait(false);
    }

    /// <summary>
    /// Tracks the running <see cref="IHostedService"/> instances and linked stopping
    /// <see cref="CancellationTokenSource"/> for a single loaded plugin.
    /// </summary>
    ///
    /// <param name="services">
    /// The plugin-defined <see cref="IHostedService"/> instances tracked by this entry.
    /// </param>
    ///
    /// <param name="stoppingTokenSource">
    /// The per-plugin <see cref="CancellationTokenSource"/> linked to host application shutdown.
    /// </param>
    private sealed class PluginHostedServicesEntry(
        IReadOnlyList<IHostedService> services,
        CancellationTokenSource stoppingTokenSource)
    {
        /// <summary>
        /// Tracks whether the linked <see cref="CancellationTokenSource"/> has already been disposed
        /// (<c>1</c> if disposed, <c>0</c> otherwise).
        /// </summary>
        private Int32 _disposed;

        /// <summary>
        /// Gets the plugin-defined <see cref="IHostedService"/> instances tracked by this entry.
        /// </summary>
        public IReadOnlyList<IHostedService> Services { get; } = services;

        /// <summary>
        /// Cancels the plugin's linked stopping token if it has not already been disposed.
        /// </summary>
        public void Cancel()
        {
            if (Volatile.Read(ref _disposed) != 0) return;

            try
            {
                stoppingTokenSource.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed concurrently
            }
        }

        /// <summary>
        /// Disposes the plugin's linked <see cref="CancellationTokenSource"/> at most once,
        /// detaching it from the host's stopping token.
        /// </summary>
        public void DisposeTokenSource()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                stoppingTokenSource.Dispose();
            }
        }
    }
}

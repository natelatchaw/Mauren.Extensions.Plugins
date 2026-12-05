using Mauren.Extensions.Plugins.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins.Endpoints
{
    /// <summary>
    /// An ASP.NET Core <see cref="EndpointDataSource"/> that dynamically exposes endpoints
    /// mapped by loaded <typeparamref name="TContract"/> plugins and removes them on unload.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract interface or base class type.
    /// </typeparam>
    public sealed class PluginEndpointDataSource<TContract> : EndpointDataSource, IPluginLifecycleHandler<TContract>, IDisposable
    {
        private readonly ILogger<PluginEndpointDataSource<TContract>> _logger;
        private readonly IPluginLoader<TContract> _pluginLoader;
        private readonly IEndpointRegistrationStrategy _registrationStrategy;
        private readonly IDisposable _subscription;

        private readonly Lock _lock;
        private readonly Dictionary<String, IReadOnlyList<Endpoint>> _pluginEndpoints;

        private IReadOnlyList<Endpoint> _endpoints;
        private CancellationTokenSource _changeTokenSource;
        private CancellationChangeToken _changeToken;

        /// <summary>
        /// Initializes a new instance of the <see cref="PluginEndpointDataSource{TContract}"/> class
        /// and subscribes to <paramref name="pluginLoader"/>.
        /// </summary>
        ///
        /// <param name="logger">
        /// The logger used to record endpoint registration and teardown events.
        /// </param>
        ///
        /// <param name="pluginLoader">
        /// The plugin loader whose loaded plugins are monitored for endpoints.
        /// </param>
        ///
        /// <param name="registrationStrategy">
        /// The strategy used to discover and map endpoints from plugin types.
        /// </param>
        public PluginEndpointDataSource(ILogger<PluginEndpointDataSource<TContract>> logger, IPluginLoader<TContract> pluginLoader, IEndpointRegistrationStrategy registrationStrategy)
        {
            _logger = logger;
            _pluginLoader = pluginLoader;
            _registrationStrategy = registrationStrategy;

            _lock = new();
            _pluginEndpoints = new();

            _endpoints = [];
            _changeTokenSource = new();
            _changeToken = new(_changeTokenSource.Token);

            _subscription = _pluginLoader.Subscribe(this);

            // Subscribe before taking the snapshot so that no plugin can be missed;
            // Register is idempotent (keyed by plugin ID) so a plugin seen by both is harmless
            foreach (IPluginContext<TContract> pluginContext in _pluginLoader.Plugins)
            {
                // Skip plugins that were unloaded since the snapshot was taken
                if (_pluginLoader.Plugins.Contains(pluginContext) is false) continue;

                Register(pluginContext);
            }
        }

        /// <inheritdoc/>
        public override IReadOnlyList<Endpoint> Endpoints
        {
            get
            {
                lock(_lock)
                {
                    return _endpoints;
                }
            }
        }

        /// <inheritdoc/>
        public override IChangeToken GetChangeToken()
        {
            lock (_lock)
            {
                return _changeToken;
            }
        }

        /// <inheritdoc/>
        ValueTask IPluginLifecycleHandler<TContract>.OnLoadedAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken)
        {
            // Mapping endpoints is synchronous, CPU-bound work
            Register(plugin);
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc/>
        ValueTask IPluginLifecycleHandler<TContract>.OnUnloadingAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken)
        {
            Unregister(plugin);
            return ValueTask.CompletedTask;
        }

        private void Register(IPluginContext<TContract> pluginContext)
        {
            try
            {
                // Initialize a new endpoint route builder via the plugin context's service provider
                PluginEndpointRouteBuilder endpointRouteBuilder = new(pluginContext.Provider);
                Boolean wereAnyMapped = false;

                // Iterate over the assemblies contained by the plugin context
                foreach (Assembly assembly in pluginContext.Context.Assemblies)
                {
                    // Iterate over the loadable types in the assembly
                    foreach (Type type in GetLoadableTypes(assembly))
                    {
                        // Skip types that do not meet the strategy's criteria
                        if (_registrationStrategy.ProvidesEndpoints.Invoke(type) is false) continue;

                        // Apply the type's endpoint registration logic
                        _registrationStrategy.Apply(type, endpointRouteBuilder);

                        wereAnyMapped = true;
                    }
                }

                // If no endpoints were mapped (e.g. a reloaded plugin removed its endpoints),
                // ensure any previously registered endpoints for this plugin are cleared
                if (wereAnyMapped is false)
                {
                    Unregister(pluginContext);
                    return;
                }

                IReadOnlyList<Endpoint> endpoints = endpointRouteBuilder.BuildEndpoints();
                if (endpoints.Count == 0)
                {
                    Unregister(pluginContext);
                    return;
                }

                CancellationTokenSource cancellationTokenSource;
                lock (_lock)
                {
                    // Store the built endpoints under the plugin context's ID
                    _pluginEndpoints[pluginContext.Id] = endpoints;
                    // Swap the active change token and return the old cancellation token source
                    cancellationTokenSource = RebuildAndSwapTokenLocked();
                }

                // Cancel the old cancellation token source
                cancellationTokenSource.Cancel();
                // Dispose the old cancellation token source
                cancellationTokenSource.Dispose();

                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.Log(LogLevel.Information, "Registered {count} endpoints from plugin {id}", endpoints.Count, pluginContext.Id);
                }
            }
            catch (Exception exception)
            {
                if (_logger.IsEnabled(LogLevel.Error))
                {
                    _logger.Log(LogLevel.Error, exception, "Failed to map endpoints for plugin {id}", pluginContext.Id);
                }
            }
        }

        private void Unregister(IPluginContext<TContract> pluginContext)
        {
            CancellationTokenSource? cancellationTokenSource = null;

            lock (_lock)
            {
                // If the plugin context was removed by ID successfully
                if (_pluginEndpoints.Remove(pluginContext.Id))
                {
                    // Swap the active change token and return the old cancellation token source
                    cancellationTokenSource = RebuildAndSwapTokenLocked();
                }
            }

            if (cancellationTokenSource is not null)
            {
                // Cancel the old cancellation token source
                cancellationTokenSource.Cancel();
                // Dispose the old cancellation token source
                cancellationTokenSource.Dispose();

                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.Log(LogLevel.Information, "Unregistered endpoints for plugin {id}", pluginContext.Id);
                }
            }
        }

        private CancellationTokenSource RebuildAndSwapTokenLocked()
        {
            // Flatten all currently loaded plugins' endpoints into a fresh immutable snapshot
            _endpoints = _pluginEndpoints.Values
                .SelectMany((IReadOnlyList<Endpoint> list) => list)
                .ToList()
                .AsReadOnly();

            // Swap the token before cancelling the old one so listeners immediately see the new token
            CancellationTokenSource changeTokenSource = _changeTokenSource;
            // Initialize a new token source
            _changeTokenSource = new();
            // Replace the change token
            _changeToken = new(_changeTokenSource.Token);
            // Return the old change token source
            return changeTokenSource;
        }

        private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                return exception.Types.OfType<Type>();
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _subscription.Dispose();

            lock (_lock)
            {
                _changeTokenSource.Dispose();
            }
        }
    }
}

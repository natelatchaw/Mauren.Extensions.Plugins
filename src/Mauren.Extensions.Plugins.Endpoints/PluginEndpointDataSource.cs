using Mauren.Extensions.Plugins.Endpoints.Internal;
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

namespace Mauren.Extensions.Plugins.Endpoints;

/// <summary>
/// An ASP.NET Core <see cref="EndpointDataSource"/> that dynamically exposes endpoints
/// mapped by loaded <typeparamref name="TContract"/> plugins and removes them on unload.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginEndpointDataSource<TContract> : EndpointDataSource, IPluginLifecycleHandler<TContract>, IDisposable
{
    /// <summary>
    /// The logger used to record endpoint registration, removal, and mapping errors.
    /// </summary>
    private readonly ILogger<PluginEndpointDataSource<TContract>> _logger;

    /// <summary>
    /// The host application's root <see cref="IServiceProvider"/>.
    /// </summary>
    private readonly IServiceProvider _hostServiceProvider;

    /// <summary>
    /// The collection of mappers used to discover and register endpoints from plugin assemblies.
    /// </summary>
    private readonly IReadOnlyList<IPluginEndpointMapper> _endpointMappers;

    /// <summary>
    /// The plugin loader whose lifecycle events drive dynamic endpoint updates.
    /// </summary>
    private readonly IPluginLoader<TContract> _pluginLoader;

    /// <summary>
    /// The subscription handle used to unsubscribe from <see cref="_pluginLoader"/> on disposal.
    /// </summary>
    private readonly IDisposable _subscription;

    /// <summary>
    /// Synchronizes access to <see cref="_pluginEndpoints"/>, <see cref="_endpoints"/>,
    /// <see cref="_changeTokenSource"/>, and <see cref="_changeToken"/>.
    /// </summary>
    private readonly Lock _lock;

    /// <summary>
    /// The currently registered endpoints grouped by plugin context identifier.
    /// </summary>
    private readonly Dictionary<String, IReadOnlyList<Endpoint>> _pluginEndpoints;

    /// <summary>
    /// The flattened immutable snapshot of all active plugin endpoints.
    /// </summary>
    private IReadOnlyList<Endpoint> _endpoints;

    /// <summary>
    /// The cancellation token source backing <see cref="_changeToken"/>.
    /// </summary>
    private CancellationTokenSource _changeTokenSource;

    /// <summary>
    /// The current change token signaling ASP.NET Core routing when endpoints change.
    /// </summary>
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
    /// <param name="hostServiceProvider">
    /// The host application's root <see cref="IServiceProvider"/>.
    /// </param>
    ///
    /// <param name="endpointMappers">
    /// The collection of <see cref="IPluginEndpointMapper"/> instances used to discover and map endpoints from plugin assemblies.
    /// </param>
    internal PluginEndpointDataSource(ILogger<PluginEndpointDataSource<TContract>> logger,
        IPluginLoader<TContract> pluginLoader, IServiceProvider hostServiceProvider,
        IReadOnlyList<IPluginEndpointMapper> endpointMappers)
    {
        _logger = logger;
        _pluginLoader = pluginLoader;
        _hostServiceProvider = hostServiceProvider;
        _endpointMappers = endpointMappers;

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
            lock (_lock)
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

    /// <summary>
    /// Discovers, wraps, and registers all endpoints contributed by <paramref name="pluginContext"/>,
    /// notifying routing listeners of the updated endpoint snapshot.
    /// </summary>
    ///
    /// <param name="pluginContext">
    /// The loaded <see cref="IPluginContext{TContract}"/> whose endpoints should be mapped.
    /// </param>
    private void Register(IPluginContext<TContract> pluginContext)
    {
        try
        {
            // Initialize a new endpoint route builder via the plugin context's service provider
            PluginEndpointRouteBuilder endpointRouteBuilder = new(pluginContext.Provider);
            IReadOnlyList<Assembly> assemblies = pluginContext.Context.Assemblies.ToList();

            foreach (IPluginEndpointMapper endpointMapper in _endpointMappers)
            {
                endpointMapper.MapEndpoints(assemblies, endpointRouteBuilder, _hostServiceProvider);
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
                _logger.Log(LogLevel.Information, "Registered {count} endpoints from plugin {id}", endpoints.Count,
                    pluginContext.Id);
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

    /// <summary>
    /// Removes any endpoints registered for <paramref name="pluginContext"/> and notifies
    /// routing listeners if the active endpoint set changed.
    /// </summary>
    ///
    /// <param name="pluginContext">
    /// The <see cref="IPluginContext{TContract}"/> whose endpoints should be unregistered.
    /// </param>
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

    /// <summary>
    /// Rebuilds the flattened <see cref="_endpoints"/> snapshot and rotates <see cref="_changeToken"/>.
    /// Must be called while holding <see cref="_lock"/>.
    /// </summary>
    ///
    /// <returns>
    /// The previous <see cref="CancellationTokenSource"/> to cancel and dispose outside the lock.
    /// </returns>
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

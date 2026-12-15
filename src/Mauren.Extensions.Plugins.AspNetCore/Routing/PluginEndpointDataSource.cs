using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// An ASP.NET Core <see cref="EndpointDataSource"/> that dynamically exposes endpoints
/// mapped by loaded <typeparamref name="TContract"/> plugins and removes them on unload.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginEndpointDataSource<TContract> : EndpointDataSource, IPluginLifecycleHandler<TContract>,
    IDisposable
{
    /// <summary>
    /// The named-options key used to isolate <see cref="PluginEndpointOptions"/> for <typeparamref name="TContract"/>.
    /// </summary>
    internal static readonly String OptionsName = typeof(TContract).FullName ?? typeof(TContract).Name;

    /// <summary>
    /// The default maximum time to wait for in-flight HTTP requests to drain on plugin unload.
    /// </summary>
    private static readonly TimeSpan DefaultUnloadDrainTimeout = TimeSpan.FromSeconds(5);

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
    private readonly IReadOnlyList<IPluginEndpointMapper> _pluginEndpointMappers;

    /// <summary>
    /// The plugin loader whose lifecycle events drive dynamic endpoint updates.
    /// </summary>
    private readonly IPluginLoader<TContract> _pluginLoader;

    /// <summary>
    /// Optional options monitor used to configure endpoint registration and unload draining behavior.
    /// </summary>
    ///
    /// <remarks>
    /// When <see langword="null"/>, a 5-second unload drain timeout is used.
    /// </remarks>
    private readonly IOptionsMonitor<PluginEndpointOptions>? _optionsMonitor;

    /// <summary>
    /// The subscription handle used to unsubscribe from <see cref="_pluginLoader"/> on disposal.
    /// </summary>
    private readonly IDisposable _subscription;

    /// <summary>
    /// Synchronizes access to <see cref="_pluginEndpoints"/>, <see cref="_endpoints"/>,
    /// <see cref="_conventions"/>, <see cref="_finallyConventions"/>,
    /// <see cref="_changeTokenSource"/>, and <see cref="_changeToken"/>.
    /// </summary>
    private readonly Lock _lock;

    /// <summary>
    /// The currently registered base (pre-convention) endpoints grouped by plugin context identifier.
    /// </summary>
    private readonly Dictionary<String, PluginEndpointRegistration> _pluginEndpoints;

    /// <summary>
    /// Standard endpoint conventions registered via <see cref="PluginEndpointConventionBuilder.Add"/>.
    /// </summary>
    private readonly List<Action<EndpointBuilder>> _conventions = [];

    /// <summary>
    /// Final endpoint conventions registered via <see cref="PluginEndpointConventionBuilder.Finally"/>.
    /// </summary>
    private readonly List<Action<EndpointBuilder>> _finallyConventions = [];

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
    /// Indicates whether this data source has been disposed.
    /// </summary>
    private Boolean _disposed;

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
    /// <param name="pluginEndpointMappers">
    /// The collection of <see cref="IPluginEndpointMapper"/> instances used to discover and map endpoints from plugin assemblies.
    /// </param>
    ///
    /// <param name="optionsMonitor">
    /// Optional <see cref="IOptionsMonitor{TOptions}"/> supplying <see cref="PluginEndpointOptions"/>
    /// (such as <see cref="PluginEndpointOptions.UnloadDrainTimeout"/>).
    /// Defaults to a 5-second unload drain timeout when <see langword="null"/>.
    /// </param>
    internal PluginEndpointDataSource(ILogger<PluginEndpointDataSource<TContract>> logger,
        IPluginLoader<TContract> pluginLoader, IServiceProvider hostServiceProvider,
        IReadOnlyList<IPluginEndpointMapper> pluginEndpointMappers,
        IOptionsMonitor<PluginEndpointOptions>? optionsMonitor = null)
    {
        _logger = logger;
        _pluginLoader = pluginLoader;
        _hostServiceProvider = hostServiceProvider;
        _pluginEndpointMappers = pluginEndpointMappers;
        _optionsMonitor = optionsMonitor;

        _lock = new Lock();
        _pluginEndpoints = [];

        _endpoints = [];
        _changeTokenSource = new CancellationTokenSource();
        _changeToken = new CancellationChangeToken(_changeTokenSource.Token);
        _disposed = false;

        _subscription = _pluginLoader.Subscribe(this);

        // Subscribe before snapshotting so concurrent loads cannot be missed;
        // duplicate observations are safe because handling is idempotent
        foreach (IPluginContext<TContract> pluginContext in _pluginLoader.Plugins)
        {
            // Skip plugins that were unloaded or reloaded since the snapshot was taken
            if (!_pluginLoader.TryGetPlugin(pluginContext.Id, out IPluginContext<TContract>? current) ||
                !ReferenceEquals(current, pluginContext))
            {
                continue;
            }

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

    /// <summary>
    /// Adds an endpoint convention to apply to all current and future endpoints exposed by this data source.
    /// </summary>
    ///
    /// <param name="convention">
    /// The convention delegate to apply to each <see cref="EndpointBuilder"/>.
    /// </param>
    internal void AddConvention(Action<EndpointBuilder> convention)
    {
        ArgumentNullException.ThrowIfNull(convention);
        AddConventionCore(_conventions, convention);
    }

    /// <summary>
    /// Adds a final endpoint convention to apply after all standard conventions on all current
    /// and future endpoints exposed by this data source.
    /// </summary>
    ///
    /// <param name="convention">
    /// The final convention delegate to apply to each <see cref="EndpointBuilder"/>.
    /// </param>
    internal void AddFinallyConvention(Action<EndpointBuilder> convention)
    {
        ArgumentNullException.ThrowIfNull(convention);
        AddConventionCore(_finallyConventions, convention);
    }

    /// <summary>
    /// Re-runs endpoint mapping for all currently loaded plugins so newly added mapper
    /// configurations (such as render modes chained after mapping) take effect immediately.
    /// </summary>
    internal void RemapLoadedPlugins()
    {
        IReadOnlyCollection<IPluginContext<TContract>> loadedPluginContexts = _pluginLoader.Plugins;
        if (loadedPluginContexts.Count == 0)
        {
            return;
        }

        // Initialize a list with capacity for all loaded plugin contexts
        List<PluginEndpointUpdate> pendingPluginUpdates = new(loadedPluginContexts.Count);
        // Iterate over loaded plugin contexts
        foreach (IPluginContext<TContract> pluginContext in loadedPluginContexts)
        {
            // Skip plugins that were unloaded or reloaded since the snapshot was taken
            if (!_pluginLoader.TryGetPlugin(pluginContext.Id, out IPluginContext<TContract>? current) ||
                !ReferenceEquals(current, pluginContext))
            {
                continue;
            }

            // If the attempt to build a plugin update was successful 
            if (TryBuildPluginUpdate(pluginContext, out PluginEndpointUpdate? pluginUpdate))
            {
                // Add the built PluginEndpointUpdate to the pendingPluginUpdates
                pendingPluginUpdates.Add(pluginUpdate);
            }
        }

        // Commit the list of pending PluginEndpointUpdate items
        CommitPendingPluginUpdates(pendingPluginUpdates);
    }

    /// <summary>
    /// Atomically applies a batch of pending endpoint updates under a single lock acquisition,
    /// rebuilding the endpoint snapshot and rotating the change token at most once.
    /// </summary>
    ///
    /// <remarks>
    /// If rebuilding the snapshot throws (for example, from a failing convention), all entries
    /// modified by this batch are rolled back to their previous state.
    /// </remarks>
    ///
    /// <param name="values">
    /// The pending <see cref="PluginEndpointUpdate"/> items to apply.
    /// </param>
    private void CommitPendingPluginUpdates(params IEnumerable<PluginEndpointUpdate> values)
    {
        CancellationTokenSource? cancellationTokenSource = null;
        PluginEndpointUpdate[] pluginUpdates = values as PluginEndpointUpdate[] ?? [.. values];
        List<PluginEndpointRollback> rollback = new(pluginUpdates.Length);

        if (pluginUpdates.Length == 0)
        {
            return;
        }
        
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            foreach (PluginEndpointUpdate pluginUpdate in pluginUpdates)
            {
                Boolean hadPrevious = _pluginEndpoints.TryGetValue(pluginUpdate.PluginId, out PluginEndpointRegistration? previousRegistration);

                if (pluginUpdate.ExistingGate is not null &&
                    (previousRegistration is null || !ReferenceEquals(previousRegistration.Gate, pluginUpdate.ExistingGate)))
                {
                    continue;
                }

                switch (pluginUpdate.Registration)
                {
                    case null when !hadPrevious:
                        continue;
                    case null:
                        rollback.Add(new PluginEndpointRollback(pluginUpdate.PluginId, previousRegistration, hadPrevious));
                        _pluginEndpoints.Remove(pluginUpdate.PluginId);
                        break;
                    case { } registration:
                        rollback.Add(new PluginEndpointRollback(pluginUpdate.PluginId, previousRegistration, hadPrevious));
                        _pluginEndpoints[pluginUpdate.PluginId] = registration;
                        break;
                }
            }

            if (rollback.Count == 0)
            {
                return;
            }

            try
            {
                cancellationTokenSource = RebuildAndSwapTokenLocked();
            }
            catch
            {
                foreach (PluginEndpointRollback entryRollback in rollback)
                {
                    switch (entryRollback.Registration)
                    {
                        case not null when entryRollback.HadPrevious:
                            _pluginEndpoints[entryRollback.PluginId] = entryRollback.Registration;
                            break;
                        default:
                            _pluginEndpoints.Remove(entryRollback.PluginId);
                            break;
                    }
                }

                throw;
            }
        }
        
        cancellationTokenSource.Cancel();
        cancellationTokenSource.Dispose();

        if (_logger.IsEnabled(LogLevel.Information))
        {
            foreach (PluginEndpointUpdate pluginUpdate in pluginUpdates)
            {
                if (pluginUpdate.Registration is null)
                {
                    continue;
                }

                _logger.Log(LogLevel.Information, "Registered {Count} endpoints from plugin {Id}",
                    pluginUpdate.Registration.Endpoints.Count, pluginUpdate.PluginId);
            }
        }
    }

    /// <summary>
    /// Builds a pending endpoint update for <paramref name="pluginContext"/> outside the registry lock,
    /// reusing any existing <see cref="PluginRequestGate"/> so in-flight requests drain cleanly on unload.
    /// </summary>
    ///
    /// <param name="pluginContext">
    /// The loaded <see cref="IPluginContext{TContract}"/> whose endpoints should be mapped.
    /// </param>
    ///
    /// <param name="pluginUpdate">
    /// When this method returns <see langword="true"/>, contains the constructed
    /// <see cref="PluginEndpointUpdate"/> (with a <see langword="null"/> registration when the plugin maps zero endpoints);
    /// otherwise, <see langword="null"/>.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if mapping succeeded and the data source is not disposed;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private Boolean TryBuildPluginUpdate(IPluginContext<TContract> pluginContext,
        [NotNullWhen(true)] out PluginEndpointUpdate? pluginUpdate)
    {
        try
        {
            PluginRequestGate? existingGate;
            lock (_lock)
            {
                if (_disposed)
                {
                    pluginUpdate = null;
                    return false;
                }

                existingGate = _pluginEndpoints.TryGetValue(pluginContext.Id, out PluginEndpointRegistration? existingRegistration)
                    ? existingRegistration.Gate
                    : null;
            }

            PluginRequestGate gate = existingGate ?? new PluginRequestGate();
            PluginEndpointRouteBuilder pluginEndpointRouteBuilder = new(pluginContext.Provider, gate);
            IReadOnlyList<Assembly> assemblies = [.. pluginContext.Context.Assemblies];

            foreach (IPluginEndpointMapper pluginEndpointMapper in _pluginEndpointMappers)
            {
                pluginEndpointMapper.MapEndpoints(assemblies, pluginEndpointRouteBuilder, _hostServiceProvider);
            }

            IReadOnlyList<Endpoint> endpoints = pluginEndpointRouteBuilder.BuildEndpoints();
            PluginEndpointRegistration? registration = endpoints is { Count: 0 } ? null : new PluginEndpointRegistration(endpoints, gate);
            pluginUpdate = new PluginEndpointUpdate(pluginContext.Id, registration, existingGate);
            return true;
        }
        catch (Exception exception)
        {
            if (_logger.IsEnabled(LogLevel.Error))
            {
                _logger.Log(LogLevel.Error, exception, "Failed to map endpoints for plugin {Id}", pluginContext.Id);
            }

            pluginUpdate = null;
            return false;
        }
    }

    /// <inheritdoc/>
    ValueTask IPluginLifecycleHandler<TContract>.OnLoadedAsync(IPluginContext<TContract> plugin,
        CancellationToken cancellationToken)
    {
        // Mapping endpoints is synchronous, CPU-bound work
        Register(plugin);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    async ValueTask IPluginLifecycleHandler<TContract>.OnUnloadingAsync(IPluginContext<TContract> plugin,
        CancellationToken cancellationToken)
    {
        PluginRequestGate? gate = Unregister(plugin);
        if (gate is not null)
        {
            TimeSpan unloadDrainTimeout = _optionsMonitor?.Get(OptionsName) switch
            {
                { } options => options.UnloadDrainTimeout,
                _ => DefaultUnloadDrainTimeout,
            };
            await gate.DrainAsync(unloadDrainTimeout, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    void IDisposable.Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;

            _disposed = true;
            _pluginEndpoints.Clear();
            _endpoints = [];
            _changeTokenSource.Dispose();
        }

        _subscription.Dispose();
    }

    /// <summary>
    /// Appends <paramref name="convention"/> to <paramref name="conventions"/> and rebuilds the
    /// active endpoint snapshot if any plugins are already registered.
    /// </summary>
    ///
    /// <param name="conventions">
    /// The target convention list (<see cref="_conventions"/> or <see cref="_finallyConventions"/>).
    /// </param>
    ///
    /// <param name="convention">
    /// The convention delegate to register.
    /// </param>
    private void AddConventionCore(List<Action<EndpointBuilder>> conventions, Action<EndpointBuilder> convention)
    {
        CancellationTokenSource? cancellationTokenSource = null;

        lock (_lock)
        {
            if (_disposed) return;

            conventions.Add(convention);

            // Only rebuild and signal routing if plugins are already loaded;
            // otherwise conventions will be applied automatically as plugins load
            if (_pluginEndpoints.Count > 0)
            {
                try
                {
                    cancellationTokenSource = RebuildAndSwapTokenLocked();
                }
                catch
                {
                    // Roll back the convention if applying it to existing endpoints failed
                    conventions.RemoveAt(conventions.Count - 1);
                    throw;
                }
            }
        }

        if (cancellationTokenSource is not null)
        {
            cancellationTokenSource.Cancel();
            cancellationTokenSource.Dispose();
        }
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
        if (TryBuildPluginUpdate(pluginContext, out PluginEndpointUpdate? pluginUpdate))
        {
            CommitPendingPluginUpdates(pluginUpdate);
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
    ///
    /// <returns>
    /// The <see cref="PluginRequestGate"/> for the removed plugin, or <see langword="null"/> if none was registered.
    /// </returns>
    private PluginRequestGate? Unregister(IPluginContext<TContract> pluginContext)
    {
        PluginRequestGate? gate = null;
        CancellationTokenSource? cancellationTokenSource = null;

        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

            // If the plugin context was removed by ID successfully
            if (_pluginEndpoints.Remove(pluginContext.Id, out PluginEndpointRegistration? entry))
            {
                gate = entry.Gate;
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

        return gate;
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
        IReadOnlyList<Endpoint> builtEndpoints = _pluginEndpoints.Values
            .SelectMany(entry => entry.Endpoints)
            .Select(ApplyConventionsLocked)
            .ToList()
            .AsReadOnly();

        _endpoints = builtEndpoints;

        // Swap the token before cancelling the old one so listeners immediately see the new token
        CancellationTokenSource changeTokenSource = _changeTokenSource;
        // Initialize a new token source
        _changeTokenSource = new CancellationTokenSource();
        // Replace the change token
        _changeToken = new CancellationChangeToken(_changeTokenSource.Token);
        // Return the old change token source
        return changeTokenSource;
    }

    /// <summary>
    /// Applies all registered standard and final conventions to <paramref name="endpoint"/>.
    /// Must be called while holding <see cref="_lock"/>.
    /// </summary>
    ///
    /// <param name="endpoint">
    /// The base plugin <see cref="Endpoint"/> to customize.
    /// </param>
    ///
    /// <returns>
    /// A new <see cref="Endpoint"/> with conventions applied, or <paramref name="endpoint"/>
    /// unchanged if no conventions are registered.
    /// </returns>
    private Endpoint ApplyConventionsLocked(Endpoint endpoint)
    {
        // Avoid rebuilding endpoints when no host conventions were configured
        if (_conventions.Count == 0 && _finallyConventions.Count == 0)
        {
            return endpoint;
        }

        EndpointBuilder builder = endpoint switch
        {
            RouteEndpoint routeEndpoint => new RouteEndpointBuilder(routeEndpoint.RequestDelegate,
                routeEndpoint.RoutePattern, routeEndpoint.Order)
            {
                DisplayName = routeEndpoint.DisplayName,
                ApplicationServices = _hostServiceProvider,
            },
            _ => new DefaultEndpointBuilder
            {
                RequestDelegate = endpoint.RequestDelegate,
                DisplayName = endpoint.DisplayName,
                ApplicationServices = _hostServiceProvider,
            },
        };

        foreach (Object metadata in endpoint.Metadata)
        {
            builder.Metadata.Add(metadata);
        }

        foreach (Action<EndpointBuilder> convention in _conventions)
        {
            convention.Invoke(builder);
        }

        foreach (Action<EndpointBuilder> finallyConvention in _finallyConventions)
        {
            finallyConvention.Invoke(builder);
        }

        return builder.Build();
    }

    /// <summary>
    /// Minimal <see cref="EndpointBuilder"/> for customizing non-<see cref="RouteEndpoint"/> instances.
    /// </summary>
    private sealed class DefaultEndpointBuilder : EndpointBuilder
    {
        /// <inheritdoc />
        public override Endpoint Build() => new(RequestDelegate, new EndpointMetadataCollection(Metadata), DisplayName);
    }

    /// <summary>
    /// Tracks the registered base endpoints and request drain gate for a single loaded plugin.
    /// </summary>
    ///
    /// <param name="Endpoints">
    /// The pre-convention endpoints contributed by the plugin.
    /// </param>
    ///
    /// <param name="Gate">
    /// The <see cref="PluginRequestGate"/> coordinating in-flight request draining on unload.
    /// </param>
    private sealed record PluginEndpointRegistration(IReadOnlyList<Endpoint> Endpoints, PluginRequestGate Gate);

    /// <summary>
    /// Represents a pending endpoint addition, replacement, or removal for a single plugin.
    /// </summary>
    ///
    /// <param name="PluginId">
    /// The unique identifier of the plugin being updated.
    /// </param>
    ///
    /// <param name="Registration">
    /// The new <see cref="PluginEndpointRegistration"/> to store, or <see langword="null"/> to remove the plugin's endpoints.
    /// </param>
    ///
    /// <param name="ExistingGate">
    /// The <see cref="PluginRequestGate"/> observed prior to mapping, used to detect concurrent
    /// unload or replacement when committing.
    /// </param>
    private sealed record PluginEndpointUpdate(String PluginId, PluginEndpointRegistration? Registration, PluginRequestGate? ExistingGate);

    /// <summary>
    /// Captures the prior registry state for a single plugin so a failed batch commit can be rolled back.
    /// </summary>
    ///
    /// <param name="PluginId">
    /// The unique identifier of the plugin whose entry was modified.
    /// </param>
    ///
    /// <param name="Registration">
    /// The prior <see cref="PluginEndpointRegistration"/> to restore, or <see langword="null"/> if none existed.
    /// </param>
    ///
    /// <param name="HadPrevious">
    /// <see langword="true"/> if an entry existed for <paramref name="PluginId"/> before the commit;
    /// otherwise, <see langword="false"/>.
    /// </param>
    private sealed record PluginEndpointRollback(String PluginId, PluginEndpointRegistration? Registration, Boolean HadPrevious);
}

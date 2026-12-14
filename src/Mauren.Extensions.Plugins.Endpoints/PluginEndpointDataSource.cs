using Mauren.Extensions.Plugins.Endpoints.Internal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    private readonly IReadOnlyList<IPluginEndpointMapper> _endpointMappers;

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
    private readonly Dictionary<String, PluginEntry> _pluginEndpoints;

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
    /// <param name="endpointMappers">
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
        IReadOnlyList<IPluginEndpointMapper> endpointMappers,
        IOptionsMonitor<PluginEndpointOptions>? optionsMonitor = null)
    {
        _logger = logger;
        _pluginLoader = pluginLoader;
        _hostServiceProvider = hostServiceProvider;
        _endpointMappers = endpointMappers;
        _optionsMonitor = optionsMonitor;

        _lock = new();
        _pluginEndpoints = [];

        _endpoints = [];
        _changeTokenSource = new();
        _changeToken = new(_changeTokenSource.Token);
        _disposed = false;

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
        IReadOnlyCollection<IPluginContext<TContract>> loadedPlugins = _pluginLoader.Plugins;
        if (loadedPlugins.Count == 0)
        {
            return;
        }

        foreach (IPluginContext<TContract> pluginContext in loadedPlugins)
        {
            // Skip plugins that were unloaded since the snapshot was taken
            if (_pluginLoader.Plugins.Contains(pluginContext) is false) continue;

            Register(pluginContext);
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
    public void Dispose()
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
        try
        {
            PluginRequestGate? existingGate;
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                existingGate = _pluginEndpoints.TryGetValue(pluginContext.Id, out PluginEntry? existingEntry)
                    ? existingEntry.Gate
                    : null;
            }

            // Reuse the existing gate when remapping a live plugin so in-flight requests
            // from the previous endpoint snapshot are still drained on unload
            PluginRequestGate gate = existingGate ?? new PluginRequestGate();
            // Initialize a new endpoint route builder via the plugin context's service provider
            PluginEndpointRouteBuilder endpointRouteBuilder = new(pluginContext.Provider, gate);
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
                if (_disposed)
                {
                    return;
                }

                Boolean hadPrevious = _pluginEndpoints.TryGetValue(pluginContext.Id, out PluginEntry? previousEntry);
                // If we attempted to reuse a gate but the plugin was unloaded or replaced while mapping,
                // abort instead of resurrecting stale endpoints with a potentially drained gate
                if (existingGate is not null &&
                    (previousEntry is null || ReferenceEquals(previousEntry.Gate, existingGate) is false))
                {
                    return;
                }

                // Store the built endpoints under the plugin context's ID
                _pluginEndpoints[pluginContext.Id] = new PluginEntry(endpoints, gate);

                try
                {
                    // Swap the active change token and return the old cancellation token source
                    cancellationTokenSource = RebuildAndSwapTokenLocked();
                }
                catch
                {
                    // Roll back so a failing convention does not leave broken endpoints in the registry
                    if (hadPrevious && previousEntry is not null)
                    {
                        _pluginEndpoints[pluginContext.Id] = previousEntry;
                    }
                    else
                    {
                        _pluginEndpoints.Remove(pluginContext.Id);
                    }

                    throw;
                }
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
            if (_pluginEndpoints.Remove(pluginContext.Id, out PluginEntry? entry))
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
    private sealed record PluginEntry(IReadOnlyList<Endpoint> Endpoints, PluginRequestGate Gate);
}

/// <summary>
/// Minimal <see cref="EndpointBuilder"/> for customizing non-<see cref="RouteEndpoint"/> instances.
/// </summary>
file sealed class DefaultEndpointBuilder : EndpointBuilder
{
    /// <inheritdoc />
    public override Endpoint Build() => new(RequestDelegate, new EndpointMetadataCollection(Metadata), DisplayName);
}

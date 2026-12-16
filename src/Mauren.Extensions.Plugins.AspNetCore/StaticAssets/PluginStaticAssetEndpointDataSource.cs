using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// An ASP.NET Core <see cref="EndpointDataSource"/> that dynamically exposes static web asset
/// endpoints mapped for loaded <typeparamref name="TContract"/> plugins and removes them on unload.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginStaticAssetEndpointDataSource<TContract> : EndpointDataSource,
    IPluginLifecycleHandler<TContract>, IDisposable
{
    /// <summary>
    /// The default maximum time to wait for in-flight asset requests to drain on plugin unload.
    /// </summary>
    private static readonly TimeSpan DefaultUnloadDrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The logger used to record static asset registration, removal, and discovery events.
    /// </summary>
    private readonly ILogger<PluginStaticAssetEndpointDataSource<TContract>> _logger;

    /// <summary>
    /// The plugin loader whose lifecycle events drive dynamic static asset updates.
    /// </summary>
    private readonly IPluginLoader<TContract> _pluginLoader;

    /// <summary>
    /// The ordered collection of <see cref="IPluginStaticAssetProvider{TContract}"/> instances
    /// queried when a plugin loads.
    /// </summary>
    private readonly IReadOnlyList<IPluginStaticAssetProvider<TContract>> _providers;

    /// <summary>
    /// The reactive stylesheet registry backing <see cref="IPluginStaticAssets"/>.
    /// </summary>
    private readonly PluginStaticAssetRegistry _registry;

    /// <summary>
    /// Optional options monitor used to configure unload draining behavior.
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
    /// Synchronizes access to <see cref="_pluginAssets"/>, <see cref="_endpoints"/>,
    /// <see cref="_conventions"/>, <see cref="_finallyConventions"/>,
    /// <see cref="_changeTokenSource"/>, <see cref="_changeToken"/>, and <see cref="_disposed"/>.
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// The currently registered static asset builders grouped by plugin context identifier.
    /// </summary>
    private readonly Dictionary<String, PluginStaticAssetRegistration> _pluginAssets;

    /// <summary>
    /// Standard endpoint conventions registered via <see cref="AddConvention"/>.
    /// </summary>
    private readonly List<Action<EndpointBuilder>> _conventions = [];

    /// <summary>
    /// Final endpoint conventions registered via <see cref="AddFinallyConvention"/>.
    /// </summary>
    private readonly List<Action<EndpointBuilder>> _finallyConventions = [];

    /// <summary>
    /// The flattened immutable snapshot of all active static asset endpoints.
    /// </summary>
    private IReadOnlyList<Endpoint> _endpoints;

    /// <summary>
    /// The cancellation token source backing <see cref="_changeToken"/>.
    /// </summary>
    private CancellationTokenSource _changeTokenSource;

    /// <summary>
    /// The current change token signaling ASP.NET Core routing when static asset endpoints change.
    /// </summary>
    private CancellationChangeToken _changeToken;

    /// <summary>
    /// Indicates whether this data source has been disposed.
    /// </summary>
    private Boolean _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginStaticAssetEndpointDataSource{TContract}"/> class
    /// and subscribes to <paramref name="pluginLoader"/>.
    /// </summary>
    ///
    /// <param name="logger">
    /// The logger used to record static asset registration and teardown events.
    /// </param>
    ///
    /// <param name="pluginLoader">
    /// The plugin loader whose loaded plugins are monitored for static assets.
    /// </param>
    ///
    /// <param name="providers">
    /// The collection of <see cref="IPluginStaticAssetProvider{TContract}"/> instances used to discover
    /// static assets from loaded plugins.
    /// </param>
    ///
    /// <param name="registry">
    /// The reactive stylesheet registry backing <see cref="IPluginStaticAssets"/>.
    /// </param>
    ///
    /// <param name="optionsMonitor">
    /// Optional <see cref="IOptionsMonitor{TOptions}"/> supplying <see cref="PluginEndpointOptions"/>
    /// (such as <see cref="PluginEndpointOptions.UnloadDrainTimeout"/>).
    /// Defaults to a 5-second unload drain timeout when <see langword="null"/>.
    /// </param>
    internal PluginStaticAssetEndpointDataSource(ILogger<PluginStaticAssetEndpointDataSource<TContract>> logger,
        IPluginLoader<TContract> pluginLoader, IEnumerable<IPluginStaticAssetProvider<TContract>> providers,
        PluginStaticAssetRegistry registry, IOptionsMonitor<PluginEndpointOptions>? optionsMonitor = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(pluginLoader);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(registry);

        _logger = logger;
        _pluginLoader = pluginLoader;
        _providers = [.. providers];
        _registry = registry;
        _optionsMonitor = optionsMonitor;

        _pluginAssets = new Dictionary<String, PluginStaticAssetRegistration>(StringComparer.Ordinal);

        _endpoints = [];
        _changeTokenSource = new CancellationTokenSource();
        _changeToken = new CancellationChangeToken(_changeTokenSource.Token);
        _disposed = false;

        _subscription = _pluginLoader.Subscribe(this);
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
    /// Adds an endpoint convention to apply to all current and future static asset endpoints
    /// exposed by this data source.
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
    /// and future static asset endpoints exposed by this data source.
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

    /// <inheritdoc/>
    async ValueTask IPluginLifecycleHandler<TContract>.OnLoadedAsync(IPluginContext<TContract> pluginContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pluginContext);
        await RegisterAsync(pluginContext, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    async ValueTask IPluginLifecycleHandler<TContract>.OnUnloadingAsync(IPluginContext<TContract> pluginContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pluginContext);
        await UnregisterAsync(pluginContext, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    void IDisposable.Dispose()
    {
        CancellationTokenSource? cancellationTokenSource;
        String[] pluginIds;

        lock (_lock)
        {
            if (_disposed) return;

            _disposed = true;
            pluginIds = [.. _pluginAssets.Keys];
            _pluginAssets.Clear();
            _endpoints = [];
            cancellationTokenSource = _changeTokenSource;
        }

        _subscription.Dispose();

        foreach (String pluginId in pluginIds)
        {
            _registry.Remove(pluginId);
        }

        cancellationTokenSource.Dispose();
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
            if (_pluginAssets.Count > 0)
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
    /// Discovers and registers static web assets contributed by <paramref name="pluginContext"/>,
    /// replacing any previous registration for the same plugin and removing stale entries when
    /// zero assets are discovered.
    /// </summary>
    ///
    /// <param name="pluginContext">
    /// The loaded <see cref="IPluginContext{TContract}"/> whose static assets should be registered.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token that cancels asset discovery and unload draining.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="ValueTask"/> representing the asynchronous registration operation.
    /// </returns>
    private async ValueTask RegisterAsync(IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
    {
        String? assemblyName = pluginContext.EntryAssembly.GetName().Name;
        if (String.IsNullOrWhiteSpace(assemblyName))
        {
            return;
        }

        List<PluginStaticAsset> discoveredAssets = [];
        HashSet<String> seenPaths = new(StringComparer.OrdinalIgnoreCase);

        foreach (IPluginStaticAssetProvider<TContract> provider in _providers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<PluginStaticAsset> assets = await provider
                .DiscoverAsync(pluginContext, cancellationToken)
                .ConfigureAwait(false);

            foreach (PluginStaticAsset asset in assets)
            {
                if (!StaticAssetPathValidator.TryNormalize(asset.RequestPath, out String? normalizedPath))
                {
                    continue;
                }

                // Earlier providers win on duplicate normalized request paths
                if (!seenPaths.Add(normalizedPath))
                {
                    continue;
                }

                discoveredAssets.Add(asset with { RequestPath = normalizedPath });
            }
        }

        if (discoveredAssets.Count == 0)
        {
            await UnregisterAsync(pluginContext, cancellationToken).ConfigureAwait(false);
            return;
        }

        PluginRequestGate gate = new();
        List<RouteEndpointBuilder> builders = new(discoveredAssets.Count);
        foreach (PluginStaticAsset asset in discoveredAssets)
        {
            builders.Add(PluginStaticAssetEndpointFactory.CreateEndpointBuilder(assemblyName, asset, gate));
        }

        CancellationTokenSource? cancellationTokenSource = null;
        PluginStaticAssetRegistration? previousRegistration = null;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            Boolean hadPrevious = _pluginAssets.TryGetValue(pluginContext.Id, out previousRegistration);
            _pluginAssets[pluginContext.Id] = new PluginStaticAssetRegistration(builders, gate);

            try
            {
                cancellationTokenSource = RebuildAndSwapTokenLocked();
            }
            catch
            {
                // Roll back so a throwing convention never leaves half-applied state
                if (hadPrevious && previousRegistration is not null)
                {
                    _pluginAssets[pluginContext.Id] = previousRegistration;
                }
                else
                {
                    _pluginAssets.Remove(pluginContext.Id);
                }

                throw;
            }
        }

        cancellationTokenSource.Cancel();
        cancellationTokenSource.Dispose();

        if (previousRegistration is not null)
        {
            await DrainGateAsync(previousRegistration.Gate, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<PluginStylesheet> stylesheets =
            ScopedCssHelper.BuildStylesheets(pluginContext.Id, assemblyName, discoveredAssets);
        _registry.Set(pluginContext.Id, stylesheets);

        Log.StaticAssetsRegistered(_logger, discoveredAssets.Count, pluginContext.Id);
    }

    /// <summary>
    /// Removes any static asset endpoints and stylesheet links registered for
    /// <paramref name="pluginContext"/>, notifies routing listeners, and drains in-flight requests.
    /// </summary>
    ///
    /// <param name="pluginContext">
    /// The <see cref="IPluginContext{TContract}"/> whose static assets should be unregistered.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token that cancels waiting for in-flight requests to drain.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="ValueTask"/> representing the asynchronous teardown operation.
    /// </returns>
    private async ValueTask UnregisterAsync(IPluginContext<TContract> pluginContext,
        CancellationToken cancellationToken)
    {
        // Remove stylesheet links first so UI stops referencing removed assets
        _registry.Remove(pluginContext.Id);

        PluginRequestGate? gate = null;
        CancellationTokenSource? cancellationTokenSource = null;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            if (_pluginAssets.Remove(pluginContext.Id, out PluginStaticAssetRegistration? entry))
            {
                gate = entry.Gate;
                cancellationTokenSource = RebuildAndSwapTokenLocked();
            }
        }

        if (cancellationTokenSource is not null)
        {
            cancellationTokenSource.Cancel();
            cancellationTokenSource.Dispose();

            Log.StaticAssetsUnregistered(_logger, pluginContext.Id);
        }

        if (gate is not null)
        {
            await DrainGateAsync(gate, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits for all in-flight asset requests tracked by <paramref name="gate"/> to complete
    /// using the configured unload drain timeout.
    /// </summary>
    ///
    /// <param name="gate">
    /// The <see cref="PluginRequestGate"/> to drain.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token used to abort waiting early.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> representing the drain operation.
    /// </returns>
    private Task DrainGateAsync(PluginRequestGate gate, CancellationToken cancellationToken)
    {
        TimeSpan unloadDrainTimeout = _optionsMonitor?.Get(PluginEndpointDataSource<TContract>.OptionsName) switch
        {
            { } options => options.UnloadDrainTimeout,
            _ => DefaultUnloadDrainTimeout,
        };

        return gate.DrainAsync(unloadDrainTimeout, cancellationToken);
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
        List<Endpoint> builtEndpoints = [];

        foreach (PluginStaticAssetRegistration entry in _pluginAssets.Values)
        {
            foreach (RouteEndpointBuilder template in entry.Builders)
            {
                builtEndpoints.Add(BuildEndpointLocked(template));
            }
        }

        _endpoints = builtEndpoints.AsReadOnly();

        // Swap the token before cancelling the old one so listeners immediately see the new token
        CancellationTokenSource changeTokenSource = _changeTokenSource;
        _changeTokenSource = new CancellationTokenSource();
        _changeToken = new CancellationChangeToken(_changeTokenSource.Token);
        return changeTokenSource;
    }

    /// <summary>
    /// Clones <paramref name="template"/> and applies all registered standard and final conventions.
    /// Must be called while holding <see cref="_lock"/>.
    /// </summary>
    ///
    /// <param name="template">
    /// The pre-convention <see cref="RouteEndpointBuilder"/> for a static asset.
    /// </param>
    ///
    /// <returns>
    /// A newly built <see cref="Endpoint"/> with conventions applied.
    /// </returns>
    private Endpoint BuildEndpointLocked(RouteEndpointBuilder template)
    {
        RouteEndpointBuilder builder = new(template.RequestDelegate, template.RoutePattern, template.Order)
        {
            DisplayName = template.DisplayName,
            ApplicationServices = template.ApplicationServices,
        };

        foreach (Object metadata in template.Metadata)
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
    /// Tracks the pre-convention static asset endpoint builders and request drain gate
    /// for a single loaded plugin.
    /// </summary>
    ///
    /// <param name="Builders">
    /// The pre-convention <see cref="RouteEndpointBuilder"/> instances contributed by the plugin.
    /// </param>
    ///
    /// <param name="Gate">
    /// The <see cref="PluginRequestGate"/> coordinating in-flight request draining on unload.
    /// </param>
    private sealed record PluginStaticAssetRegistration(IReadOnlyList<RouteEndpointBuilder> Builders,
        PluginRequestGate Gate);
}

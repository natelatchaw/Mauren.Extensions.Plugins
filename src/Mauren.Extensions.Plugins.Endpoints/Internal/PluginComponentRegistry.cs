using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Maintains the live registry of loaded plugin assemblies, their owning plugin
/// <see cref="IServiceProvider"/> containers, and the subset of assemblies exposing
/// routable Razor components.
/// </summary>
internal sealed class PluginComponentRegistry : IPluginComponentAssemblies, IDisposable
{
    /// <summary>
    /// The logger used to record errors thrown by <see cref="Changed"/> subscribers.
    /// </summary>
    private readonly ILogger<PluginComponentRegistry> _logger;

    /// <summary>
    /// Subscriptions to each contract's <see cref="IPluginComponentSource"/>, disposed on shutdown.
    /// </summary>
    private readonly IDisposable[] _subscriptions;

    /// <summary>
    /// Synchronizes access to <see cref="_plugins"/>, <see cref="_assemblyProviders"/>,
    /// <see cref="_routableAssemblies"/>, <see cref="_scopeCaches"/>, <see cref="_trackedDisposables"/>,
    /// and <see cref="_disposed"/>.
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// Active plugin registrations keyed by contract type and plugin identifier.
    /// </summary>
    private readonly Dictionary<PluginKey, PluginEntry> _plugins = [];

    /// <summary>
    /// Lookup from each loaded plugin <see cref="Assembly"/> to its owning plugin root
    /// <see cref="IServiceProvider"/>.
    /// </summary>
    private readonly Dictionary<Assembly, IServiceProvider> _assemblyProviders = [];

    /// <summary>
    /// Immutable snapshot of currently loaded plugin assemblies containing routable Razor components.
    /// </summary>
    private Assembly[] _routableAssemblies = [];

    /// <summary>
    /// Active host-scoped <see cref="PluginComponentScopeCache"/> instances notified when plugins unload.
    /// </summary>
    private readonly HashSet<PluginComponentScopeCache> _scopeCaches = [];

    /// <summary>
    /// Additional host-lifetime disposables (such as dynamically mapped Razor component endpoint data sources)
    /// cleaned up when this registry is disposed.
    /// </summary>
    private readonly List<IDisposable> _trackedDisposables = [];

    /// <summary>
    /// Indicates whether this registry has already been disposed.
    /// </summary>
    private Boolean _disposed;

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginComponentRegistry"/> class
    /// and attaches all registered <paramref name="sources"/>.
    /// </summary>
    ///
    /// <param name="logger">
    /// The logger used to record subscriber notification errors.
    /// </param>
    ///
    /// <param name="sources">
    /// The contract-specific <see cref="IPluginComponentSource"/> instances to observe.
    /// </param>
    public PluginComponentRegistry(ILogger<PluginComponentRegistry> logger, IEnumerable<IPluginComponentSource> sources)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(sources);

        _logger = logger;
        _subscriptions = sources
            .Select((IPluginComponentSource source) => source.Attach(this))
            .ToArray();
    }

    /// <inheritdoc />
    IReadOnlyCollection<Assembly> IPluginComponentAssemblies.Assemblies
    {
        get
        {
            lock (_lock)
            {
                return _routableAssemblies;
            }
        }
    }

    /// <summary>
    /// Attempts to find the root <see cref="IServiceProvider"/> for the plugin that owns
    /// <paramref name="assembly"/>.
    /// </summary>
    ///
    /// <param name="assembly">
    /// The component's <see cref="Assembly"/> to look up.
    /// </param>
    ///
    /// <param name="pluginRootProvider">
    /// When this method returns <see langword="true"/>, contains the owning plugin's root
    /// <see cref="IServiceProvider"/>; otherwise, <see langword="null"/>.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if <paramref name="assembly"/> belongs to a currently loaded plugin;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public Boolean TryGetPluginProvider(Assembly assembly, [NotNullWhen(true)] out IServiceProvider? pluginRootProvider)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        lock (_lock)
        {
            return _assemblyProviders.TryGetValue(assembly, out pluginRootProvider);
        }
    }

    /// <summary>
    /// Registers or replaces the assemblies and service provider for a loaded plugin,
    /// notifying <see cref="Changed"/> subscribers if the set of routable assemblies changed.
    /// </summary>
    ///
    /// <param name="contractType">
    /// The plugin contract <see cref="Type"/> under which the plugin was loaded.
    /// </param>
    ///
    /// <param name="pluginId">
    /// The unique identifier of the plugin context.
    /// </param>
    ///
    /// <param name="assemblies">
    /// All assemblies loaded inside the plugin's isolated load context.
    /// </param>
    ///
    /// <param name="pluginRootProvider">
    /// The plugin's root <see cref="IServiceProvider"/>.
    /// </param>
    internal void RegisterPlugin(Type contractType, String pluginId, IEnumerable<Assembly> assemblies,
        IServiceProvider pluginRootProvider)
    {
        Assembly[] allAssemblies = assemblies.ToArray();
        Assembly[] routableAssemblies = allAssemblies
            .Where((Assembly assembly) => assembly.HasRoutableComponents())
            .ToArray();

        PluginKey key = new(contractType, pluginId);
        Boolean routableChanged = false;

        lock (_lock)
        {
            // Remove any previous assemblies for this plugin (reload case)
            if (_plugins.TryGetValue(key, out PluginEntry? previous))
            {
                RemoveAssembliesLocked(previous);
                if (previous.RoutableAssemblies.Length > 0)
                {
                    routableChanged = true;
                }
            }

            PluginEntry entry = new(allAssemblies, routableAssemblies, pluginRootProvider);
            _plugins[key] = entry;

            foreach (Assembly assembly in allAssemblies)
            {
                _assemblyProviders[assembly] = pluginRootProvider;
            }

            if (routableAssemblies.Length > 0)
            {
                routableChanged = true;
            }

            if (routableChanged)
            {
                RebuildRoutableSnapshotLocked();
            }
        }

        if (routableChanged)
        {
            RaiseChanged();
        }
    }

    /// <summary>
    /// Unregisters all assemblies and service provider mappings for an unloading plugin,
    /// proactively evicting any cached scopes from active <see cref="PluginComponentScopeCache"/> instances
    /// and notifying <see cref="Changed"/> subscribers if any routable assemblies were removed.
    /// </summary>
    ///
    /// <param name="contractType">
    /// The plugin contract <see cref="Type"/> under which the plugin was loaded.
    /// </param>
    ///
    /// <param name="pluginId">
    /// The unique identifier of the unloading plugin context.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="ValueTask"/> that completes after all active scope caches have evicted the unloading plugin
    /// and any <see cref="Changed"/> notifications have been dispatched.
    /// </returns>
    internal async ValueTask UnregisterPluginAsync(Type contractType, String pluginId)
    {
        PluginKey key = new(contractType, pluginId);
        Boolean routableChanged = false;
        IServiceProvider? removedProvider = null;
        PluginComponentScopeCache[]? scopeCaches = null;

        lock (_lock)
        {
            if (!_plugins.Remove(key, out PluginEntry? removed))
            {
                return;
            }

            removedProvider = removed.Provider;
            RemoveAssembliesLocked(removed);

            if (removed.RoutableAssemblies.Length > 0)
            {
                routableChanged = true;
                RebuildRoutableSnapshotLocked();
            }

            if (_scopeCaches.Count > 0)
            {
                scopeCaches = [.. _scopeCaches];
            }
        }

        // Evict and dispose any circuit/request scopes referencing the unloading plugin
        // before PluginLoader disposes the plugin's root container and unloads its ALC
        if (scopeCaches is not null && removedProvider is not null)
        {
            foreach (PluginComponentScopeCache scopeCache in scopeCaches)
            {
                await scopeCache.EvictPluginAsync(removedProvider).ConfigureAwait(false);
            }
        }

        if (routableChanged)
        {
            RaiseChanged();
        }
    }

    /// <summary>
    /// Tracks a host-lifetime <see cref="IDisposable"/> resource so it is disposed automatically
    /// when this registry is disposed on host shutdown.
    /// </summary>
    ///
    /// <param name="disposable">
    /// The disposable resource to track.
    /// </param>
    internal void TrackDisposable(IDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);

        Boolean alreadyDisposed;
        lock (_lock)
        {
            alreadyDisposed = _disposed;
            if (!alreadyDisposed)
            {
                _trackedDisposables.Add(disposable);
            }
        }

        if (alreadyDisposed)
        {
            disposable.Dispose();
        }
    }

    /// <summary>
    /// Removes assembly-to-provider mappings owned by <paramref name="entry"/>.
    /// Must be called while holding <see cref="_lock"/>.
    /// </summary>
    ///
    /// <param name="entry">
    /// The plugin registration whose assemblies should be removed from <see cref="_assemblyProviders"/>.
    /// </param>
    private void RemoveAssembliesLocked(PluginEntry entry)
    {
        foreach (Assembly assembly in entry.AllAssemblies)
        {
            if (_assemblyProviders.TryGetValue(assembly, out IServiceProvider? current) &&
                ReferenceEquals(current, entry.Provider))
            {
                _assemblyProviders.Remove(assembly);
            }
        }
    }

    /// <summary>
    /// Registers a live <see cref="PluginComponentScopeCache"/> so cached scopes for unloading
    /// plugins can be evicted immediately.
    /// </summary>
    ///
    /// <param name="scopeCache">
    /// The active <see cref="PluginComponentScopeCache"/> instance to track.
    /// </param>
    internal void RegisterScopeCache(PluginComponentScopeCache scopeCache)
    {
        ArgumentNullException.ThrowIfNull(scopeCache);

        lock (_lock)
        {
            _scopeCaches.Add(scopeCache);
        }
    }

    /// <summary>
    /// Unregisters a disposed <see cref="PluginComponentScopeCache"/>.
    /// </summary>
    ///
    /// <param name="scopeCache">
    /// The <see cref="PluginComponentScopeCache"/> instance to stop tracking.
    /// </param>
    internal void UnregisterScopeCache(PluginComponentScopeCache scopeCache)
    {
        ArgumentNullException.ThrowIfNull(scopeCache);

        lock (_lock)
        {
            _scopeCaches.Remove(scopeCache);
        }
    }

    /// <summary>
    /// Rebuilds <see cref="_routableAssemblies"/> as a fresh immutable snapshot.
    /// Must be called while holding <see cref="_lock"/>.
    /// </summary>
    private void RebuildRoutableSnapshotLocked()
    {
        _routableAssemblies = _plugins.Values
            .SelectMany((PluginEntry entry) => entry.RoutableAssemblies)
            .Distinct()
            .ToArray();
    }

    /// <summary>
    /// Notifies all <see cref="Changed"/> subscribers individually so an exception thrown by one
    /// subscriber (for example, a disposed Blazor circuit) does not block remaining subscribers.
    /// </summary>
    private void RaiseChanged()
    {
        Action? handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                Action? action = handler as Action;
                action?.Invoke();
            }
            catch (Exception exception)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Log(LogLevel.Debug, exception,
                        "A subscriber threw an exception while handling plugin component assembly changes.");
                }
            }
        }
    }

    /// <inheritdoc />
    void IDisposable.Dispose()
    {
        IDisposable[] trackedDisposables;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            trackedDisposables = [.. _trackedDisposables];
            _trackedDisposables.Clear();
            _plugins.Clear();
            _assemblyProviders.Clear();
            _routableAssemblies = [];
            _scopeCaches.Clear();
        }

        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        foreach (IDisposable disposable in trackedDisposables)
        {
            disposable.Dispose();
        }
    }

    /// <summary>
    /// Composite key uniquely identifying a plugin registration across multiple contracts.
    /// </summary>
    ///
    /// <param name="ContractType">
    /// The plugin contract <see cref="Type"/>.
    /// </param>
    ///
    /// <param name="PluginId">
    /// The plugin context's unique identifier.
    /// </param>
    private readonly record struct PluginKey(Type ContractType, String PluginId);

    /// <summary>
    /// Tracked assembly and service provider metadata for a single loaded plugin.
    /// </summary>
    ///
    /// <param name="AllAssemblies">
    /// All assemblies loaded inside the plugin's load context.
    /// </param>
    ///
    /// <param name="RoutableAssemblies">
    /// The subset of <paramref name="AllAssemblies"/> that expose routable Razor components.
    /// </param>
    ///
    /// <param name="Provider">
    /// The plugin's root <see cref="IServiceProvider"/>.
    /// </param>
    private sealed record PluginEntry(
        Assembly[] AllAssemblies,
        Assembly[] RoutableAssemblies,
        IServiceProvider Provider);
}

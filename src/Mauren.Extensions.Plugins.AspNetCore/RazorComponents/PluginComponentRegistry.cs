using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.AspNetCore;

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
    /// <see cref="_routableAssemblies"/>, <see cref="_scopeCaches"/>, and <see cref="_disposed"/>.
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
    /// Weak-keyed lookup from active plugin <see cref="AssemblyLoadContext"/> instances to their
    /// owning plugin root <see cref="IServiceProvider"/>, enabling resolution for lazily loaded
    /// secondary assemblies.
    /// </summary>
    private readonly ConditionalWeakTable<AssemblyLoadContext, IServiceProvider> _alcProviders = new();

    /// <summary>
    /// Synchronizes Interactive Server type caches with plugin load and unload events.
    /// </summary>
    private readonly InteractiveServerTypeCacheSync _typeCacheSync;

    /// <summary>
    /// Immutable snapshot of currently loaded plugin assemblies containing routable Razor components.
    /// </summary>
    private Assembly[] _routableAssemblies = [];

    /// <summary>
    /// Active host-scoped <see cref="PluginComponentScopeCache"/> instances notified when plugins unload.
    /// </summary>
    private readonly HashSet<PluginComponentScopeCache> _scopeCaches = [];

    /// <summary>
    /// Indicates whether this registry has already been disposed.
    /// </summary>
    private Boolean _disposed;

    /// <inheritdoc/>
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
    ///
    /// <param name="serviceProvider">
    /// The host <see cref="IServiceProvider"/> used to synchronize Interactive Server type caches,
    /// or <see langword="null"/> when unavailable.
    /// </param>
    public PluginComponentRegistry(
        ILogger<PluginComponentRegistry> logger,
        IEnumerable<IPluginComponentSource> sources,
        IServiceProvider? serviceProvider = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(sources);

        _logger = logger;
        _typeCacheSync = new InteractiveServerTypeCacheSync(serviceProvider);
        _subscriptions = sources
            .Select((IPluginComponentSource source) => source.Attach(this))
            .ToArray();
    }

    /// <inheritdoc/>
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
            if (_assemblyProviders.TryGetValue(assembly, out pluginRootProvider))
            {
                return true;
            }
        }

        AssemblyLoadContext? alc = AssemblyLoadContext.GetLoadContext(assembly);
        if (alc is not null && alc != AssemblyLoadContext.Default &&
            _alcProviders.TryGetValue(alc, out pluginRootProvider))
        {
            return true;
        }

        pluginRootProvider = null;
        return false;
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
    ///
    /// <param name="loadContext">
    /// The isolated <see cref="AssemblyLoadContext"/> hosting the plugin, if available.
    /// </param>
    internal void RegisterPlugin(Type contractType, String pluginId, IEnumerable<Assembly> assemblies,
        IServiceProvider pluginRootProvider, AssemblyLoadContext? loadContext = null)
    {
        Assembly[] allAssemblies = assemblies.ToArray();
        Assembly[] routableAssemblies = allAssemblies
            .Where((Assembly assembly) => assembly.HasRoutableComponents())
            .ToArray();

        PluginKey key = new(contractType, pluginId);
        Boolean routableChanged = false;
        WeakReference<AssemblyLoadContext>? alcRef = loadContext is not null && loadContext != AssemblyLoadContext.Default
            ? new WeakReference<AssemblyLoadContext>(loadContext)
            : null;

        lock (_lock)
        {
            // Remove any previous assemblies for this plugin (reload case)
            if (_plugins.TryGetValue(key, out PluginEntry? previous))
            {
                RemoveAssembliesLocked(previous);
                if (previous.LoadContext?.TryGetTarget(out AssemblyLoadContext? previousAlc) == true &&
                    !ReferenceEquals(previousAlc, loadContext))
                {
                    _alcProviders.Remove(previousAlc);
                }

                if (previous.RoutableAssemblies.Length > 0)
                {
                    routableChanged = true;
                }
            }

            PluginEntry entry = new(allAssemblies, routableAssemblies, pluginRootProvider, alcRef);
            _plugins[key] = entry;

            foreach (Assembly assembly in allAssemblies)
            {
                _assemblyProviders[assembly] = pluginRootProvider;
            }

            if (loadContext is not null && loadContext != AssemblyLoadContext.Default)
            {
                _alcProviders.AddOrUpdate(loadContext, pluginRootProvider);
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

        _typeCacheSync.SeedAssemblies(allAssemblies);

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
    /// <param name="loadContext">
    /// The isolated <see cref="AssemblyLoadContext"/> hosting the unloading plugin, if available.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="ValueTask"/> that completes after all active scope caches have evicted the unloading plugin
    /// and any <see cref="Changed"/> notifications have been dispatched.
    /// </returns>
    internal async ValueTask UnregisterPluginAsync(Type contractType, String pluginId,
        AssemblyLoadContext? loadContext = null)
    {
        PluginKey key = new(contractType, pluginId);
        Boolean routableChanged = false;
        IServiceProvider? removedProvider = null;
        HashSet<Assembly> assembliesToEvict = [];
        PluginComponentScopeCache[]? scopeCaches = null;

        lock (_lock)
        {
            if (!_plugins.Remove(key, out PluginEntry? removed))
            {
                return;
            }

            removedProvider = removed.Provider;
            foreach (Assembly assembly in removed.AllAssemblies)
            {
                assembliesToEvict.Add(assembly);
            }

            AssemblyLoadContext? effectiveAlc = loadContext ??
                (removed.LoadContext?.TryGetTarget(out AssemblyLoadContext? target) == true ? target : null);
            if (effectiveAlc is not null)
            {
                _alcProviders.Remove(effectiveAlc);
                foreach (Assembly assembly in effectiveAlc.Assemblies)
                {
                    assembliesToEvict.Add(assembly);
                }
            }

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

        BlazorStaticCacheEvictor.EvictAssemblies(assembliesToEvict);
        _typeCacheSync.EvictAssemblies(assembliesToEvict);

        if (routableChanged)
        {
            RaiseChanged();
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
                Log.ComponentAssembliesSubscriberFailed(_logger, exception);
            }
        }
    }

    /// <inheritdoc/>
    void IDisposable.Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _plugins.Clear();
            _assemblyProviders.Clear();
            _alcProviders.Clear();
            _routableAssemblies = [];
            _scopeCaches.Clear();
        }

        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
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
    ///
    /// <param name="LoadContext">
    /// Weak reference to the plugin's <see cref="AssemblyLoadContext"/>, if non-default.
    /// </param>
    private sealed record PluginEntry(
        Assembly[] AllAssemblies,
        Assembly[] RoutableAssemblies,
        IServiceProvider Provider,
        WeakReference<AssemblyLoadContext>? LoadContext);
}

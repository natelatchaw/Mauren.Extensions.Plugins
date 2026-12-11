using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// A host-scoped cache that lazily creates and disposes per-plugin <see cref="AsyncServiceScope"/>
/// instances tied to the active host HTTP request scope or Blazor Interactive Server circuit scope.
/// </summary>
internal sealed class PluginComponentScopeCache : IAsyncDisposable, IDisposable
{
    /// <summary>
    /// The host's current scoped <see cref="IServiceProvider"/> (HTTP request or Blazor circuit scope).
    /// </summary>
    private readonly IServiceProvider _hostScopeServices;

    /// <summary>
    /// The logger used to record cleanup errors if a plugin scope fails during disposal.
    /// </summary>
    private readonly ILogger<PluginComponentScopeCache> _logger;

    /// <summary>
    /// The shared <see cref="PluginComponentRegistry"/> notified of this cache's lifetime so
    /// cached plugin scopes can be evicted immediately when a plugin unloads.
    /// </summary>
    private readonly PluginComponentRegistry _registry;

    /// <summary>
    /// Synchronizes access to <see cref="_scopes"/> and <see cref="_disposed"/>.
    /// </summary>
    private readonly Lock _lock;

    /// <summary>
    /// Cached plugin scopes and composite providers keyed by plugin root <see cref="IServiceProvider"/> identity.
    /// </summary>
    private readonly Dictionary<IServiceProvider, ScopedPluginEntry> _scopes = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Indicates whether this cache has already been disposed.
    /// </summary>
    private Boolean _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginComponentScopeCache"/> class
    /// and registers it with <paramref name="registry"/> for proactive plugin-unload eviction.
    /// </summary>
    ///
    /// <param name="hostScopeServices">
    /// The host's current scoped <see cref="IServiceProvider"/>.
    /// </param>
    ///
    /// <param name="registry">
    /// The shared <see cref="PluginComponentRegistry"/> tracking active component scope caches.
    /// </param>
    ///
    /// <param name="logger">
    /// The logger used to record scope disposal errors.
    /// </param>
    public PluginComponentScopeCache(IServiceProvider hostScopeServices, PluginComponentRegistry registry,
        ILogger<PluginComponentScopeCache> logger)
    {
        ArgumentNullException.ThrowIfNull(hostScopeServices);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(logger);

        _hostScopeServices = hostScopeServices;
        _registry = registry;
        _logger = logger;
        _lock = new Lock();

        _registry.RegisterScopeCache(this);
    }

    /// <summary>
    /// Evicts and asynchronously disposes the cached <see cref="AsyncServiceScope"/> associated with
    /// <paramref name="pluginRootProvider"/>, if present in this host scope.
    /// </summary>
    ///
    /// <param name="pluginRootProvider">
    /// The root <see cref="IServiceProvider"/> of the unloading plugin.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="ValueTask"/> that completes when the evicted scope, if any, has been disposed.
    /// </returns>
    internal async ValueTask EvictPluginAsync(IServiceProvider pluginRootProvider)
    {
        ArgumentNullException.ThrowIfNull(pluginRootProvider);

        ScopedPluginEntry entry;
        lock (_lock)
        {
            if (_disposed || !_scopes.Remove(pluginRootProvider, out entry))
            {
                return;
            }
        }

        try
        {
            await entry.Scope.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Log(LogLevel.Debug, exception,
                    "Failed to asynchronously dispose an evicted plugin component service scope.");
            }
        }
    }

    /// <summary>
    /// Gets or creates a <see cref="CompositeServiceProvider"/> combining the host's current scope
    /// with a lazily created <see cref="AsyncServiceScope"/> from <paramref name="pluginRootProvider"/>.
    /// </summary>
    ///
    /// <param name="pluginRootProvider">
    /// The root <see cref="IServiceProvider"/> of the target plugin.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="CompositeServiceProvider"/> backed by the host scope and the plugin's scope.
    /// </returns>
    public IServiceProvider GetOrCreateCompositeProvider(IServiceProvider pluginRootProvider)
    {
        ArgumentNullException.ThrowIfNull(pluginRootProvider);

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_scopes.TryGetValue(pluginRootProvider, out ScopedPluginEntry existing))
            {
                return existing.CompositeProvider;
            }

            AsyncServiceScope pluginScope = pluginRootProvider.CreateAsyncScope();
            CompositeServiceProvider compositeProvider = new(_hostScopeServices, pluginScope.ServiceProvider);
            _scopes[pluginRootProvider] = new ScopedPluginEntry(pluginScope, compositeProvider);
            return compositeProvider;
        }
    }

    /// <inheritdoc />
    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        List<ScopedPluginEntry>? entriesToDispose = DetachScopes();
        if (entriesToDispose is null)
        {
            return;
        }

        foreach (ScopedPluginEntry entry in entriesToDispose)
        {
            try
            {
                await entry.Scope.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // A plugin may have already been unloaded while a circuit was still open;
                // ensure remaining scopes still dispose cleanly
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Log(LogLevel.Debug, exception,
                        "Failed to asynchronously dispose a cached plugin component service scope.");
                }
            }
        }
    }

    /// <inheritdoc />
    void IDisposable.Dispose()
    {
        List<ScopedPluginEntry>? entriesToDispose = DetachScopes();
        if (entriesToDispose is null)
        {
            return;
        }

        foreach (ScopedPluginEntry entry in entriesToDispose)
        {
            try
            {
                entry.Scope.Dispose();
            }
            catch (Exception exception)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Log(LogLevel.Debug, exception, "Failed to dispose a cached plugin component service scope.");
                }
            }
        }
    }

    /// <summary>
    /// Marks this cache as disposed and detaches all tracked plugin scopes for disposal outside <see cref="_lock"/>.
    /// </summary>
    ///
    /// <returns>
    /// The list of detached <see cref="ScopedPluginEntry"/> items to dispose, or <see langword="null"/>
    /// if the cache was already disposed or empty.
    /// </returns>
    private List<ScopedPluginEntry>? DetachScopes()
    {
        List<ScopedPluginEntry>? entries = null;

        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

            _disposed = true;

            if (_scopes.Count > 0)
            {
                entries = [.. _scopes.Values];
                _scopes.Clear();
            }
        }

        // Unregister outside _lock to avoid lock-ordering cycles with PluginComponentRegistry
        _registry.UnregisterScopeCache(this);
        return entries;
    }

    /// <summary>
    /// Pairs a plugin's per-scope <see cref="AsyncServiceScope"/> with its <see cref="CompositeServiceProvider"/>.
    /// </summary>
    ///
    /// <param name="Scope">
    /// The plugin's <see cref="AsyncServiceScope"/> bound to the host's current scope lifetime.
    /// </param>
    ///
    /// <param name="CompositeProvider">
    /// The <see cref="CompositeServiceProvider"/> combining the host scope and <paramref name="Scope"/>.
    /// </param>
    private readonly record struct ScopedPluginEntry(
        AsyncServiceScope Scope,
        CompositeServiceProvider CompositeProvider);
}

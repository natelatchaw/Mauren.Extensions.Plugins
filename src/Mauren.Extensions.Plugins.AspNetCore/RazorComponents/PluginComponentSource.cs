using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Adapts an <see cref="IPluginLoader{TContract}"/> to <see cref="IPluginComponentSource"/>
/// so loaded plugin assemblies and service providers are tracked by <see cref="PluginComponentRegistry"/>.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginComponentSource<TContract> : IPluginComponentSource
{
    /// <summary>
    /// The contract-specific plugin loader to observe.
    /// </summary>
    private readonly IPluginLoader<TContract> _pluginLoader;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginComponentSource{TContract}"/> class.
    /// </summary>
    ///
    /// <param name="pluginLoader">
    /// The <see cref="IPluginLoader{TContract}"/> whose loaded plugins should be tracked.
    /// </param>
    public PluginComponentSource(IPluginLoader<TContract> pluginLoader)
    {
        ArgumentNullException.ThrowIfNull(pluginLoader);
        _pluginLoader = pluginLoader;
    }

    /// <inheritdoc/>
    IDisposable IPluginComponentSource.Attach(PluginComponentRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        Handler handler = new(registry);
        IDisposable subscription = _pluginLoader.Subscribe(handler);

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

            registry.RegisterPlugin(typeof(TContract), pluginContext.Id, pluginContext.Context.Assemblies,
                pluginContext.Provider, pluginContext.Context);
        }

        return subscription;
    }

    /// <summary>
    /// Lifecycle handler forwarding <typeparamref name="TContract"/> load and unload events
    /// to <see cref="PluginComponentRegistry"/>.
    /// </summary>
    private sealed class Handler : IPluginLifecycleHandler<TContract>
    {
        /// <summary>
        /// The shared <see cref="PluginComponentRegistry"/> notified on plugin load and unload.
        /// </summary>
        private readonly PluginComponentRegistry _registry;

        /// <summary>
        /// Initializes a new instance of the <see cref="Handler"/> class.
        /// </summary>
        ///
        /// <param name="registry">
        /// The shared <see cref="PluginComponentRegistry"/> to notify.
        /// </param>
        public Handler(PluginComponentRegistry registry)
        {
            ArgumentNullException.ThrowIfNull(registry);
            _registry = registry;
        }

        /// <inheritdoc/>
        ValueTask IPluginLifecycleHandler<TContract>.OnLoadedAsync(IPluginContext<TContract> pluginContext,
            CancellationToken cancellationToken)
        {
            _registry.RegisterPlugin(typeof(TContract), pluginContext.Id, pluginContext.Context.Assemblies,
                pluginContext.Provider, pluginContext.Context);
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc/>
        ValueTask IPluginLifecycleHandler<TContract>.OnUnloadingAsync(IPluginContext<TContract> pluginContext,
            CancellationToken cancellationToken)
        {
            return _registry.UnregisterPluginAsync(typeof(TContract), pluginContext.Id, pluginContext.Context);
        }
    }
}

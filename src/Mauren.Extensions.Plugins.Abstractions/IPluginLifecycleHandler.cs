using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins.Abstractions
{
    /// <summary>
    /// Defines a handler that is notified, asynchronously, as plugins of
    /// <typeparamref name="TContract"/> are loaded and unloaded.
    /// </summary>
    /// 
    /// <remarks>
    /// Register a handler with <see cref="IPluginLoader{TContract}.Subscribe"/>. The loader awaits
    /// each handler, and serializes all load and unload operations, so a handler never observes
    /// overlapping notifications. Because of that, a handler must not call back into
    /// <see cref="IPluginLoader.LoadAsync"/> or <see cref="IPluginLoader.UnloadAsync"/> on the same
    /// loader while handling a notification and wait for the result; doing so will deadlock.
    /// An exception thrown by a handler is logged and does not fail the operation or prevent other
    /// handlers from running.
    /// </remarks>
    /// 
    /// <typeparam name="TContract">
    /// The plugin <see langword="interface"/> or base <see langword="class"/> <see langword="type"/>.
    /// </typeparam>
    public interface IPluginLifecycleHandler<TContract>
    {
        /// <summary>
        /// Called after a plugin has been loaded and registered, and before the load operation completes.
        /// Handlers are called in the order they subscribed.
        /// </summary>
        /// 
        /// <param name="plugin">
        /// The plugin that was loaded.
        /// </param>
        /// 
        /// <param name="cancellationToken">
        /// A token to monitor for cancellation requests.
        /// </param>
        /// 
        /// <returns>
        /// A <see cref="ValueTask"/> that represents the asynchronous operation.
        /// </returns>
        ValueTask OnLoadedAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken);

        /// <summary>
        /// Called when a plugin is about to be unloaded, before its service provider is disposed and its
        /// load context is unloaded, so the plugin's services can still be used. Handlers are called in
        /// the reverse of the order they subscribed. The plugin is unloaded even if the operation was cancelled.
        /// </summary>
        /// 
        /// <param name="plugin">
        /// The plugin that is being unloaded.
        /// </param>
        /// 
        /// <param name="cancellationToken">
        /// A token to monitor for cancellation requests.
        /// </param>
        /// 
        /// <returns>
        /// A <see cref="ValueTask"/> that represents the asynchronous operation.
        /// </returns>
        ValueTask OnUnloadingAsync(IPluginContext<TContract> plugin, CancellationToken cancellationToken);
    }
}


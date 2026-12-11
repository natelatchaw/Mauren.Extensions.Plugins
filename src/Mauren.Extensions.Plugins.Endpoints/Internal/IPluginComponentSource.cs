using System;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Connects a contract-specific plugin loader to the shared <see cref="PluginComponentRegistry"/>.
/// </summary>
internal interface IPluginComponentSource
{
    /// <summary>
    /// Subscribes the underlying plugin loader to <paramref name="registry"/> and registers
    /// any plugins that are already loaded.
    /// </summary>
    ///
    /// <param name="registry">
    /// The shared <see cref="PluginComponentRegistry"/> to notify on plugin load and unload.
    /// </param>
    ///
    /// <returns>
    /// An <see cref="IDisposable"/> handle that unsubscribes from the plugin loader when disposed.
    /// </returns>
    IDisposable Attach(PluginComponentRegistry registry);
}
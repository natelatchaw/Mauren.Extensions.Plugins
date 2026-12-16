using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Discovers static web assets shipped by a loaded plugin context.
/// </summary>
/// <typeparam name="TContract">The plugin contract type.</typeparam>
public interface IPluginStaticAssetProvider<TContract>
{
    /// <summary>
    /// Discovers static assets available for <paramref name="pluginContext"/>.
    /// </summary>
    /// <param name="pluginContext">The loaded plugin context being inspected.</param>
    /// <param name="cancellationToken">A token that cancels asset discovery.</param>
    /// <returns>The discovered assets for the plugin.</returns>
    ValueTask<IReadOnlyList<PluginStaticAsset>> DiscoverAsync(IPluginContext<TContract> pluginContext,
        CancellationToken cancellationToken);
}
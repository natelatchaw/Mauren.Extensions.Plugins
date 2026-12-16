using System.Collections.Generic;
using System.Linq;
using System;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Helpers for identifying Razor CSS isolation bundles and building stylesheet links.
/// </summary>
internal static class ScopedCssHelper
{
    /// <summary>
    /// Determines whether a normalized asset request path represents a Razor scoped CSS bundle
    /// for <paramref name="assemblyName"/>.
    /// </summary>
    /// <param name="assemblyName">The simple name of the plugin entry assembly.</param>
    /// <param name="normalizedRequestPath">
    /// The normalized asset path relative to <c>/_content/{assemblyName}/</c>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the path is <c>{assemblyName}.bundle.scp.css</c> or
    /// <c>{assemblyName}.styles.css</c>; otherwise <see langword="false"/>.
    /// </returns>
    internal static Boolean IsScopedCssBundle(String assemblyName, String normalizedRequestPath)
    {
        String[] candidates =
        [
            $"{assemblyName}.bundle.scp.css",
            $"{assemblyName}.styles.css"
        ];

        return candidates.Any(candidate =>
            String.Equals(normalizedRequestPath, candidate, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Extracts <see cref="PluginStylesheet"/> entries from discovered assets for a plugin.
    /// </summary>
    /// <param name="pluginId">The owning plugin context identifier.</param>
    /// <param name="assemblyName">The simple name of the plugin entry assembly.</param>
    /// <param name="assets">The assets discovered for the plugin.</param>
    /// <returns>The stylesheet descriptors with cache-busting <c>?v=</c> query strings.</returns>
    internal static IReadOnlyList<PluginStylesheet> BuildStylesheets(String pluginId, String assemblyName,
        IReadOnlyList<PluginStaticAsset> assets)
    {
        List<PluginStylesheet> stylesheets = [];

        foreach (PluginStaticAsset asset in assets)
        {
            if (!asset.IsScopedCssBundle)
            {
                continue;
            }

            String versionToken = PluginStaticAssetEndpointFactory.ToVersionToken(asset.ETag);
            String href = $"/_content/{assemblyName}/{asset.RequestPath}?v={versionToken}";
            
            stylesheets.Add(new PluginStylesheet(pluginId, assemblyName, href, asset.ETag));
        }

        return stylesheets;
    }
    
}
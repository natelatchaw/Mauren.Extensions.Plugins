using System;

namespace Mauren.Extensions.Plugins.Debugging;

/// <summary>
/// Holds the resolved file path of the plugin assembly targeted by the debug site.
/// </summary>
public sealed class PluginDebugSiteTarget
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PluginDebugSiteTarget"/> class.
    /// </summary>
    /// <param name="pluginAssemblyPath">The full or relative path to the plugin assembly.</param>
    public PluginDebugSiteTarget(String pluginAssemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginAssemblyPath);
        PluginAssemblyPath = pluginAssemblyPath;
    }

    /// <summary>
    /// Gets the path to the plugin assembly to load.
    /// </summary>
    public String PluginAssemblyPath { get; }
}

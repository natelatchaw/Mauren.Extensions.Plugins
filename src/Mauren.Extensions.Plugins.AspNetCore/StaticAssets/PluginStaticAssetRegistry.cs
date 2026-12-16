using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Thread-safe registry implementing <see cref="IPluginStaticAssets"/> by tracking
/// active stylesheets per plugin identifier.
/// </summary>
internal sealed class PluginStaticAssetRegistry : IPluginStaticAssets
{
    /// <summary>
    /// Guards mutations to <see cref="_stylesheetsByPlugin"/> and <see cref="_snapshot"/>.
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// Active stylesheets keyed by plugin context identifier.
    /// </summary>
    private readonly Dictionary<String, IReadOnlyList<PluginStylesheet>> _stylesheetsByPlugin =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Cached immutable snapshot returned by <see cref="Stylesheets"/>.
    /// </summary>
    private IReadOnlyCollection<PluginStylesheet> _snapshot = [];

    /// <inheritdoc/>
    public IReadOnlyCollection<PluginStylesheet> Stylesheets => Volatile.Read(ref _snapshot);

    /// <inheritdoc/>
    public event Action? Changed;

    /// <summary>
    /// Replaces the stylesheets registered for <paramref name="pluginId"/>.
    /// </summary>
    /// <param name="pluginId">The plugin context identifier.</param>
    /// <param name="stylesheets">The newly discovered stylesheets for the plugin.</param>
    internal void Set(String pluginId, IReadOnlyList<PluginStylesheet> stylesheets)
    {
        Boolean changed;
        lock (_lock)
        {
            if (stylesheets.Count == 0)
            {
                changed = _stylesheetsByPlugin.Remove(pluginId);
            }
            else
            {
                _stylesheetsByPlugin[pluginId] = stylesheets;
                changed = true;
            }

            if (changed)
            {
                RebuildSnapshotLocked();
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Removes all stylesheets registered for <paramref name="pluginId"/>.
    /// </summary>
    /// <param name="pluginId">The plugin context identifier.</param>
    internal void Remove(String pluginId)
    {
        Boolean removed;
        lock (_lock)
        {
            removed = _stylesheetsByPlugin.Remove(pluginId);
            if (removed)
            {
                RebuildSnapshotLocked();
            }
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Rebuilds the cached sorted stylesheet snapshot. Caller must hold <see cref="_lock"/>.
    /// </summary>
    private void RebuildSnapshotLocked()
    {
        IOrderedEnumerable<PluginStylesheet> pluginStylesheets = _stylesheetsByPlugin.Values
            .SelectMany(stylesheets => stylesheets)
            .OrderBy(stylesheet => stylesheet.AssemblyName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(stylesheet => stylesheet.Href, StringComparer.OrdinalIgnoreCase);
        PluginStylesheet[] rebuiltSnapshot = [.. pluginStylesheets];
        
        Volatile.Write(ref _snapshot, rebuiltSnapshot);
    }
}
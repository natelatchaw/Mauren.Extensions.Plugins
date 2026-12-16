using System;
using System.Collections.Generic;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Provides the currently active plugin stylesheets along with change notifications
/// when plugins are loaded, reloaded, or unloaded.
/// </summary>
/// <remarks>
/// Inject this service into the host application's <c>App.razor</c> or layout component
/// to render <c>&lt;link rel="stylesheet" href="..." /&gt;</c> tags dynamically.
/// </remarks>
public interface IPluginStaticAssets
{
    /// <summary>
    /// Gets an immutable snapshot of stylesheets exposed by currently loaded plugins.
    /// </summary>
    IReadOnlyCollection<PluginStylesheet> Stylesheets { get; }

    /// <summary>
    /// Occurs when <see cref="Stylesheets"/> changes due to a plugin load, reload, or unload.
    /// </summary>
    event Action? Changed;
}
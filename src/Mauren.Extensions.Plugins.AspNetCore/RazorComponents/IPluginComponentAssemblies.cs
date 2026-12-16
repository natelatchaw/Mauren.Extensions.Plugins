using System.Collections.Generic;
using System.Reflection;
using System;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Provides the set of currently loaded plugin <see cref="Assembly"/> instances that contain
/// routable Razor components, along with change notifications for Blazor routing.
/// </summary>
///
/// <remarks>
/// Inject this service into the host application's <c>Routes.razor</c> component and pass
/// <see cref="Assemblies"/> to <c>&lt;Router AdditionalAssemblies="..."&gt;</c> so in-circuit
/// interactive navigation discovers dynamically loaded plugin pages.
/// </remarks>
public interface IPluginComponentAssemblies
{
    /// <summary>
    /// Gets an immutable snapshot of the currently loaded plugin assemblies containing
    /// routable Razor components.
    /// </summary>
    IReadOnlyCollection<Assembly> Assemblies { get; }

    /// <summary>
    /// Occurs when <see cref="Assemblies"/> changes because a plugin containing routable
    /// Razor components was loaded, reloaded, or unloaded.
    /// </summary>
    event Action? Changed;
}
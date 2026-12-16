using System;
using Mauren.Extensions.Plugins.AspNetCore;

// ReSharper disable once CheckNamespace - IEndpointConventionBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Extension methods for configuring Razor component conventions on a
/// <see cref="PluginRazorComponentsEndpointConventionBuilder"/>.
/// </summary>
public static class PluginRazorComponentsEndpointConventionBuilderExtensions
{
    /// <summary>
    /// Configures interactive server rendering for routable Razor components discovered in plugins.
    /// </summary>
    ///
    /// <param name="builder">
    /// The <see cref="PluginRazorComponentsEndpointConventionBuilder"/> to configure.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="PluginRazorComponentsEndpointConventionBuilder"/> for chaining.
    /// </returns>
    ///
    /// <remarks>
    /// Ensure interactive server components are also enabled on the host via
    /// <c>builder.Services.AddRazorComponents().AddInteractiveServerComponents()</c> and
    /// <c>app.MapRazorComponents&lt;App&gt;().AddInteractiveServerRenderMode()</c>.
    /// </remarks>
    public static PluginRazorComponentsEndpointConventionBuilder AddInteractiveServerRenderMode(
        this PluginRazorComponentsEndpointConventionBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddRazorConfiguration((RazorComponentsEndpointConventionBuilder components) =>
        {
            components.AddInteractiveServerRenderMode();
        });

        return builder;
    }
}

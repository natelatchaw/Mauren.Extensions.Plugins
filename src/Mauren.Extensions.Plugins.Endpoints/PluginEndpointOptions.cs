using Mauren.Extensions.Plugins.Endpoints.Internal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using System;
using System.Collections.Generic;

namespace Mauren.Extensions.Plugins.Endpoints;

/// <summary>
/// Options for configuring a contract-specific <see cref="PluginEndpointDataSource{TContract}"/>.
/// </summary>
public sealed class PluginEndpointOptions
{
    /// <summary>
    /// Gets or sets the strategy used to discover and map endpoints from plugin types.
    /// When <see langword="null"/>, <see cref="StartupEndpointRegistrationStrategy"/> is used.
    /// </summary>
    public IEndpointRegistrationStrategy? EndpointRegistrationStrategy { get; set; }

    /// <summary>
    /// Gets the collection of additional plugin endpoint mappers registered via option helpers.
    /// </summary>
    internal List<IPluginEndpointMapper> AdditionalMappers { get; } = [];

    /// <summary>
    /// Gets a value indicating whether Razor component endpoint mapping was enabled via
    /// <see cref="AddRazorComponents{TRootComponent}"/>.
    /// </summary>
    internal Boolean HasRazorComponents { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginEndpointOptions"/> class.
    /// </summary>
    internal PluginEndpointOptions() { }

    /// <summary>
    /// Enables dynamic endpoint registration for routable Razor components discovered in loaded plugins,
    /// rendered inside the host's <typeparamref name="TRootComponent"/> shell.
    /// </summary>
    ///
    /// <typeparam name="TRootComponent">
    /// The host application's root Razor component type (for example, <c>App</c>).
    /// </typeparam>
    ///
    /// <param name="configure">
    /// An optional delegate to apply conventions to the plugin Razor component endpoints.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="PluginEndpointOptions"/> instance for chaining.
    /// </returns>
    public PluginEndpointOptions AddRazorComponents<TRootComponent>(
        Action<RazorComponentsEndpointConventionBuilder>? configure = null)
        where TRootComponent : IComponent
    {
        RazorComponentEndpointMapper<TRootComponent> componentEndpointMapper = new(configure);
        AdditionalMappers.Add(componentEndpointMapper);
        HasRazorComponents = true;
        return this;
    }
}

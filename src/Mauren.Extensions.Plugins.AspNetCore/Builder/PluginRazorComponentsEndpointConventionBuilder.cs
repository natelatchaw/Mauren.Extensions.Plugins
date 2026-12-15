using System;
using Microsoft.AspNetCore.Builder;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Builds conventions that will be used for customization of Razor component endpoints mapped by
/// <see cref="PluginRazorComponentsEndpointRouteBuilderExtensions.MapPluginRazorComponents{TContract, TRootComponent}"/>.
/// </summary>
public sealed class PluginRazorComponentsEndpointConventionBuilder : IEndpointConventionBuilder
{
    /// <summary>
    /// Delegate that registers a standard convention with the backing plugin endpoint data source.
    /// </summary>
    private readonly Action<Action<EndpointBuilder>> _addConvention;

    /// <summary>
    /// Delegate that registers a final convention with the backing plugin endpoint data source.
    /// </summary>
    private readonly Action<Action<EndpointBuilder>> _addFinallyConvention;

    /// <summary>
    /// Delegate that registers a <see cref="RazorComponentsEndpointConventionBuilder"/> configuration
    /// callback with the backing Razor component endpoint mapper.
    /// </summary>
    private readonly Action<Action<RazorComponentsEndpointConventionBuilder>> _addRazorConfiguration;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginRazorComponentsEndpointConventionBuilder"/> class.
    /// </summary>
    ///
    /// <param name="addConvention">
    /// The callback used to add standard endpoint conventions.
    /// </param>
    ///
    /// <param name="addFinallyConvention">
    /// The callback used to add final endpoint conventions.
    /// </param>
    ///
    /// <param name="addRazorConfiguration">
    /// The callback used to register Razor-component-specific configuration delegates
    /// (such as interactive render modes) applied during plugin component endpoint mapping.
    /// </param>
    internal PluginRazorComponentsEndpointConventionBuilder(
        Action<Action<EndpointBuilder>> addConvention,
        Action<Action<EndpointBuilder>> addFinallyConvention,
        Action<Action<RazorComponentsEndpointConventionBuilder>> addRazorConfiguration)
    {
        ArgumentNullException.ThrowIfNull(addConvention);
        ArgumentNullException.ThrowIfNull(addFinallyConvention);
        ArgumentNullException.ThrowIfNull(addRazorConfiguration);

        _addConvention = addConvention;
        _addFinallyConvention = addFinallyConvention;
        _addRazorConfiguration = addRazorConfiguration;
    }

    /// <inheritdoc />
    public void Add(Action<EndpointBuilder> convention)
    {
        ArgumentNullException.ThrowIfNull(convention);
        _addConvention.Invoke(convention);
    }

    /// <inheritdoc />
    public void Finally(Action<EndpointBuilder> finallyConvention)
    {
        ArgumentNullException.ThrowIfNull(finallyConvention);
        _addFinallyConvention.Invoke(finallyConvention);
    }

    /// <summary>
    /// Registers a <see cref="RazorComponentsEndpointConventionBuilder"/> configuration callback
    /// to apply when mapping routable Razor components from plugins.
    /// </summary>
    ///
    /// <param name="configure">
    /// The configuration callback to apply to each generated <see cref="RazorComponentsEndpointConventionBuilder"/>.
    /// </param>
    internal void AddRazorConfiguration(Action<RazorComponentsEndpointConventionBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _addRazorConfiguration.Invoke(configure);
    }
}

using System;
using Microsoft.AspNetCore.Builder;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Builds conventions that will be used for customization of endpoints mapped by
/// <see cref="PluginEndpointRouteBuilderExtensions.MapPluginEndpoints{TContract}"/>.
/// </summary>
public sealed class PluginEndpointConventionBuilder : IEndpointConventionBuilder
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
    /// Initializes a new instance of the <see cref="PluginEndpointConventionBuilder"/> class.
    /// </summary>
    ///
    /// <param name="addConvention">
    /// The callback used to add standard conventions.
    /// </param>
    ///
    /// <param name="addFinallyConvention">
    /// The callback used to add final conventions.
    /// </param>
    internal PluginEndpointConventionBuilder(Action<Action<EndpointBuilder>> addConvention,
        Action<Action<EndpointBuilder>> addFinallyConvention)
    {
        ArgumentNullException.ThrowIfNull(addConvention);
        ArgumentNullException.ThrowIfNull(addFinallyConvention);
        
        _addConvention = addConvention;
        _addFinallyConvention = addFinallyConvention;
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
}
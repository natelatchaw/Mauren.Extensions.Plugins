using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.AspNetCore.Routing;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Adapts a per-type <see cref="IEndpointRegistrationStrategy"/> to the
/// <see cref="IPluginEndpointMapper"/> interface.
/// </summary>
internal sealed class TypeEndpointRegistrationMapper : IPluginEndpointMapper
{
    /// <summary>
    /// The per-type strategy used to discover and map plugin endpoints.
    /// </summary>
    private readonly IEndpointRegistrationStrategy _strategy;

    /// <summary>
    /// Initializes a new instance of the <see cref="TypeEndpointRegistrationMapper"/> class.
    /// </summary>
    ///
    /// <param name="strategy">
    /// The per-type <see cref="IEndpointRegistrationStrategy"/> to delegate to.
    /// </param>
    public TypeEndpointRegistrationMapper(IEndpointRegistrationStrategy strategy)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        _strategy = strategy;
    }

    /// <inheritdoc/>
    void IPluginEndpointMapper.MapEndpoints(IReadOnlyCollection<Assembly> assemblies, IEndpointRouteBuilder endpoints,
        IServiceProvider hostServices)
    {
        foreach (Assembly assembly in assemblies)
        {
            foreach (Type type in assembly.GetLoadableTypes())
            {
                if (_strategy.ProvidesEndpoints.Invoke(type) is false)
                    continue;

                _strategy.Apply(type, endpoints);
            }
        }
    }
}

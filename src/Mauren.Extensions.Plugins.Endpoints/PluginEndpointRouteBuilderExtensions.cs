using System;
using Mauren.Extensions.Plugins.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

// ReSharper disable once CheckNamespace - IEndpointConventionBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Extension methods for mapping plugin endpoints onto an <see cref="IEndpointRouteBuilder"/>.
/// </summary>
public static class PluginEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Adds the <see cref="PluginEndpointDataSource{TContract}"/> to <paramref name="endpoints"/>
    /// so endpoints exposed by loaded <typeparamref name="TContract"/> plugins participate in routing.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract type.
    /// </typeparam>
    ///
    /// <param name="endpoints">
    /// The <see cref="IEndpointRouteBuilder"/> to attach the plugin endpoint data source to.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="PluginEndpointConventionBuilder"/> that can be used to further customize
    /// the plugin endpoints.
    /// </returns>
    public static PluginEndpointConventionBuilder MapPluginEndpoints<TContract>(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        
        PluginEndpointDataSource<TContract> dataSource = endpoints.ServiceProvider
            .GetRequiredService<PluginEndpointDataSource<TContract>>();

        endpoints.DataSources.Add(dataSource);

        return new PluginEndpointConventionBuilder(dataSource.AddConvention, dataSource.AddFinallyConvention);
    }
}

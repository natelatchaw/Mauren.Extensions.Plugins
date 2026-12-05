using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mauren.Extensions.Plugins.Endpoints
{
    internal class PluginEndpointRouteBuilder : IEndpointRouteBuilder
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly List<EndpointDataSource> _dataSources;

        public PluginEndpointRouteBuilder(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
            _dataSources = [];
        }

        /// <inheritdoc/>
        IServiceProvider IEndpointRouteBuilder.ServiceProvider => _serviceProvider;

        /// <inheritdoc/>
        ICollection<EndpointDataSource> IEndpointRouteBuilder.DataSources => _dataSources;

        /// <inheritdoc/>
        IApplicationBuilder IEndpointRouteBuilder.CreateApplicationBuilder() => new ApplicationBuilder(_serviceProvider);

        public IReadOnlyList<Endpoint> BuildEndpoints() => _dataSources
            .SelectMany((EndpointDataSource endpointDataSource) => endpointDataSource.Endpoints)
            .Select(WrapEndpoint)
            .ToList()
            .AsReadOnly();

        public Endpoint WrapEndpoint(Endpoint endpoint)
        {
            // If the endpoint does not have an executable delegate
            if (endpoint.RequestDelegate is not RequestDelegate originalDelgate)
                return endpoint;

            RequestDelegate wrappedDelegate = async (HttpContext httpContext) =>
            {
                IServiceProvider originalServices = httpContext.RequestServices;
                await using AsyncServiceScope pluginServiceScope = _serviceProvider.CreateAsyncScope();

                try
                {
                    // Set the HTTP context's service provider to the plugin's service provider
                    httpContext.RequestServices = pluginServiceScope.ServiceProvider;
                    // Invoke the original request delegate
                    await originalDelgate.Invoke(httpContext).ConfigureAwait(false);
                }
                finally
                {
                    // Restore the host's service provider
                    httpContext.RequestServices = originalServices;
                }
            };

            // If the endpoint is a RouteEndpoint (minimal API)
            if (endpoint is RouteEndpoint routeEndpoint)
            {
                // Initialize a route endpoint builder from the route endpoint's pattern and order (plus the wrapped delegate)
                RouteEndpointBuilder builder = new(wrappedDelegate, routeEndpoint.RoutePattern, routeEndpoint.Order)
                {
                    DisplayName = routeEndpoint.DisplayName
                };

                foreach (Object metadata in routeEndpoint.Metadata)
                {
                    builder.Metadata.Add(metadata);
                }

                return builder.Build();
            }
            // Otherwise
            else
            {
                return new Endpoint(wrappedDelegate, endpoint.Metadata, endpoint.DisplayName);
            }
        }
    }
}

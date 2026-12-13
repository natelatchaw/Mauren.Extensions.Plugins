using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// An <see cref="IEndpointRouteBuilder"/> scoped to a single plugin that collects mapped endpoints
/// and wraps each endpoint's request delegate with a <see cref="CompositeServiceProvider"/>.
/// </summary>
internal sealed class PluginEndpointRouteBuilder : IEndpointRouteBuilder
{
    /// <summary>
    /// The plugin's <see cref="IServiceProvider"/> used to create per-request plugin scopes.
    /// </summary>
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// The collected <see cref="EndpointDataSource"/> instances populated during plugin endpoint mapping.
    /// </summary>
    private readonly List<EndpointDataSource> _dataSources;

    /// <summary>
    /// Tracks active requests and coordinates draining on plugin unload.
    /// </summary>
    private readonly PluginRequestGate _requestGate;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginEndpointRouteBuilder"/> class.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The plugin's <see cref="IServiceProvider"/> used to create per-request plugin scopes.
    /// </param>
    ///
    /// <param name="requestGate">
    /// The <see cref="PluginRequestGate"/> guarding execution of the plugin's endpoints.
    /// </param>
    public PluginEndpointRouteBuilder(IServiceProvider serviceProvider, PluginRequestGate requestGate)
    {
        _serviceProvider = serviceProvider;
        _requestGate = requestGate;
        _dataSources = [];
    }

    /// <inheritdoc/>
    IServiceProvider IEndpointRouteBuilder.ServiceProvider => _serviceProvider;

    /// <inheritdoc/>
    ICollection<EndpointDataSource> IEndpointRouteBuilder.DataSources => _dataSources;

    /// <inheritdoc/>
    IApplicationBuilder IEndpointRouteBuilder.CreateApplicationBuilder() => new ApplicationBuilder(_serviceProvider);

    /// <summary>
    /// Materializes all endpoints from the collected <see cref="EndpointDataSource"/> instances
    /// and wraps each endpoint to run within a composite host/plugin service scope.
    /// </summary>
    ///
    /// <returns>
    /// A read-only list of wrapped <see cref="Endpoint"/> instances ready for host routing.
    /// </returns>
    public IReadOnlyList<Endpoint> BuildEndpoints() => _dataSources
        .SelectMany(endpointDataSource => endpointDataSource.Endpoints)
        .Select(WrapEndpoint)
        .ToList()
        .AsReadOnly();

    /// <summary>
    /// Wraps the provided <paramref name="endpoint"/> so that its request delegate executes with
    /// <see cref="HttpContext.RequestServices"/> set to a <see cref="CompositeServiceProvider"/>
    /// backed by the host's request scope and a per-request scope from the plugin's container.
    /// </summary>
    ///
    /// <param name="endpoint">
    /// The <see cref="Endpoint"/> to wrap.
    /// </param>
    ///
    /// <returns>
    /// A new <see cref="Endpoint"/> with the wrapped delegate and preserved metadata, or the
    /// original <paramref name="endpoint"/> if it has no executable <see cref="RequestDelegate"/>.
    /// </returns>
    private Endpoint WrapEndpoint(Endpoint endpoint)
    {
        // If the endpoint does not have an executable delegate
        if (endpoint.RequestDelegate is not { } originalDelegate)
            return endpoint;

        RequestDelegate wrappedDelegate = async httpContext =>
        {
            if (!_requestGate.TryEnter())
            {
                httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            try
            {
                IServiceProvider originalServices = httpContext.RequestServices;
                PluginRequestServicesScope? previousContextServiceScope = PluginRequestServicesContext.Current;
                await using AsyncServiceScope pluginServiceScope = _serviceProvider.CreateAsyncScope();

                try
                {
                    CompositeServiceProvider compositeServices =
                        new(originalServices, pluginServiceScope.ServiceProvider);

                    // Set both HttpContext.RequestServices and the ambient async context so framework
                    // renderers constructed from the host scope (such as Blazor SSR) also resolve plugin services
                    httpContext.RequestServices = compositeServices;
                    PluginRequestServicesContext.Current =
                        new PluginRequestServicesScope(compositeServices, _serviceProvider);

                    // Invoke the original request delegate
                    await originalDelegate.Invoke(httpContext).ConfigureAwait(false);
                }
                finally
                {
                    // Restore the ambient context and the host's service provider
                    PluginRequestServicesContext.Current = previousContextServiceScope;
                    httpContext.RequestServices = originalServices;
                }
            }
            finally
            {
                _requestGate.Exit();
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

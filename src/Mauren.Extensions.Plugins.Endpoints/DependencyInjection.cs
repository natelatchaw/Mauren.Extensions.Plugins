using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Endpoints.Configuration;
using Mauren.Extensions.Plugins.Abstractions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using System;

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>
    /// Extension methods for registering plugin endpoint services in an <see cref="IServiceCollection"/>.
    /// </summary>
    public static class PluginEndpointServiceCollectionExtensions
    {
        /// <summary>
        /// Registers a <see cref="PluginEndpointDataSource{TContract}"/> for the given plugin contract.
        /// </summary>
        ///
        /// <typeparam name="TContract">
        /// The plugin contract type.
        /// </typeparam>
        ///
        /// <param name="services">
        /// The <see cref="IServiceCollection"/> to add services to.
        /// </param>
        ///
        /// <param name="configureOptions">
        /// An optional delegate to configure custom endpoint options or registration strategies.
        /// </param>
        ///
        /// <returns>
        /// The <see cref="IServiceCollection"/> for chaining.
        /// </returns>
        public static IServiceCollection AddPluginEndpoints<TContract>(this IServiceCollection services, Action<PluginEndpointOptions>? configureOptions = null)
        {
            ArgumentNullException.ThrowIfNull(services);

            // Construct a plugin endpoint options instance
            PluginEndpointOptions options = new();
            // Apply the caller's action to the plugin endpoint options instance
            configureOptions?.Invoke(options);

            // Try to add the plugin endpoint data source as a singleton service
            services.TryAddSingleton<PluginEndpointDataSource<TContract>>((IServiceProvider serviceProvider) =>
            {
                ILogger<PluginEndpointDataSource<TContract>> logger = serviceProvider.GetRequiredService<ILogger<PluginEndpointDataSource<TContract>>>();
                IPluginLoader<TContract> pluginLoader = serviceProvider.GetRequiredService<IPluginLoader<TContract>>();

                // Get the endpoint registration strategy if provided via options (or the default strategy)
                IEndpointRegistrationStrategy endpointRegistrationStrategy = options.EndpointRegistrationStrategy ?? new StartupEndpointRegistrationStrategy();

                return new PluginEndpointDataSource<TContract>(logger, pluginLoader, endpointRegistrationStrategy);
            });

            // Return the service collection for chaining
            return services;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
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
        /// The <see cref="IEndpointRouteBuilder"/> for chaining.
        /// </returns>
        public static IEndpointRouteBuilder MapPluginEndpoints<TContract>(this IEndpointRouteBuilder endpoints)
        {
            PluginEndpointDataSource<TContract> dataSource = endpoints.ServiceProvider
                .GetRequiredService<PluginEndpointDataSource<TContract>>();

            endpoints.DataSources.Add(dataSource);
            return endpoints;
        }
    }
}

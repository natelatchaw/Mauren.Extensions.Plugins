using Mauren.Extensions.Plugins;
using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Endpoints.Internal;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;

// ReSharper disable once CheckNamespace - Dependency Injection extensions
namespace Microsoft.Extensions.DependencyInjection;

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
    public static IServiceCollection AddPluginEndpoints<TContract>(this IServiceCollection services,
        Action<PluginEndpointOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Construct a plugin endpoint options instance
        PluginEndpointOptions options = new();
        // Apply the caller's action to the plugin endpoint options instance
        configureOptions?.Invoke(options);

        // Enable composite host/plugin service resolution for @inject properties in plugin Razor components
        if (options.HasRazorComponents)
        {
            services.TryAddSingleton<PluginComponentRegistry>();
            services.TryAddSingleton<IPluginComponentAssemblies>(serviceProvider =>
                serviceProvider.GetRequiredService<PluginComponentRegistry>());
            services.TryAddScoped<PluginComponentScopeCache>();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPluginComponentSource, PluginComponentSource<TContract>>());
            PluginComponentPropertyActivator.Register(services);
        }

        // Try to add the plugin endpoint data source as a singleton service
        services.TryAddSingleton<PluginEndpointDataSource<TContract>>((IServiceProvider serviceProvider) =>
        {
            ILogger<PluginEndpointDataSource<TContract>> logger =
                serviceProvider.GetRequiredService<ILogger<PluginEndpointDataSource<TContract>>>();
            IPluginLoader<TContract> pluginLoader = serviceProvider.GetRequiredService<IPluginLoader<TContract>>();

            // Get the endpoint registration strategy if provided via options (or the default strategy)
            IEndpointRegistrationStrategy endpointRegistrationStrategy =
                options.EndpointRegistrationStrategy ?? new StartupEndpointRegistrationStrategy();

            List<IPluginEndpointMapper> mappers =
            [
                new TypeEndpointRegistrationMapper(endpointRegistrationStrategy),
                .. options.AdditionalMappers,
            ];

            return new PluginEndpointDataSource<TContract>(logger, pluginLoader, serviceProvider, mappers);
        });

        // Return the service collection for chaining
        return services;
    }
}

using System;
using Mauren.Extensions.Plugins.AspNetCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

// ReSharper disable once CheckNamespace - Dependency Injection extensions
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering plugin endpoint services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class PluginEndpointServiceCollectionExtensions
{
    /// <summary>
    /// Registers the services and named options required to dynamically discover and map
    /// endpoints exposed by <typeparamref name="TContract"/> plugins.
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
    /// An optional delegate to configure <see cref="PluginEndpointOptions"/> (such as custom
    /// registration strategies or unload drain timeouts) for <typeparamref name="TContract"/>.
    /// Multiple calls compose cleanly via <c>Microsoft.Extensions.Options</c>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection AddPluginEndpoints<TContract>(this IServiceCollection services,
        Action<PluginEndpointOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        PluginServiceRegistration.AddSharedServices<TContract>(services, configureOptions);

        // Register the PluginEndpointsMarker to signify that AddPluginEndpoints has been registered with DI
        services.TryAddSingleton<PluginEndpointsMarker<TContract>>();

        return services;
    }
}

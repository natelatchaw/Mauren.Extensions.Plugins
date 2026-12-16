using System;
using Mauren.Extensions.Plugins.AspNetCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

// ReSharper disable once CheckNamespace - Dependency Injection extensions
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering plugin static web asset services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class PluginStaticAssetsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the services required to dynamically discover and serve static web assets
    /// and scoped CSS bundles shipped by <typeparamref name="TContract"/> plugins.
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
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection AddPluginStaticAssets<TContract>(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PluginEndpointLifetimeTracker>();
        services.TryAddSingleton<PluginStaticAssetRegistry>();
        services.TryAddSingleton<IPluginStaticAssets>(serviceProvider =>
            serviceProvider.GetRequiredService<PluginStaticAssetRegistry>());

        // Register default discovery providers (physical files take precedence over embedded resources)
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPluginStaticAssetProvider<TContract>,
            PhysicalPluginStaticAssetProvider<TContract>>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPluginStaticAssetProvider<TContract>,
            EmbeddedPluginStaticAssetProvider<TContract>>());

        services.TryAddSingleton<PluginStaticAssetsMarker<TContract>>();

        return services;
    }
}
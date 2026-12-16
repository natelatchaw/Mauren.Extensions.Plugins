using System;
using System.Collections.Generic;
using Mauren.Extensions.Plugins;
using Mauren.Extensions.Plugins.AspNetCore;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

// ReSharper disable once CheckNamespace - IEndpointConventionBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Extension methods for mapping plugin static web asset endpoints onto an <see cref="IEndpointRouteBuilder"/>.
/// </summary>
public static class PluginStaticAssetsEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Attaches a dedicated dynamic static asset endpoint data source for <typeparamref name="TContract"/>
    /// plugins to <paramref name="endpoints"/> so assets are served under
    /// <c>/_content/{AssemblyName}/...</c> with isolated conventions.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract type.
    /// </typeparam>
    ///
    /// <param name="endpoints">
    /// The <see cref="IEndpointRouteBuilder"/> to attach the static asset endpoint data source to.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="PluginEndpointConventionBuilder"/> that can be used to further customize
    /// the static asset endpoints added by this call.
    /// </returns>
    ///
    /// <exception cref="InvalidOperationException">
    /// Thrown when <c>IServiceCollection.AddPluginStaticAssets&lt;TContract&gt;()</c> has not been called
    /// during service registration.
    /// </exception>
    public static PluginEndpointConventionBuilder MapPluginStaticAssets<TContract>(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        IServiceProvider serviceProvider = endpoints.ServiceProvider;
        if (serviceProvider.GetService<PluginStaticAssetsMarker<TContract>>() is null)
        {
            throw new InvalidOperationException(
                $"Unable to find the required services for plugin static assets of contract '{typeof(TContract).Name}'. " +
                $"Please add all the required services by calling 'IServiceCollection.AddPluginStaticAssets<{typeof(TContract).Name}>()' " +
                "in the application startup code.");
        }

        PluginEndpointLifetimeTracker lifetimeTracker =
            serviceProvider.GetRequiredService<PluginEndpointLifetimeTracker>();
        ILogger<PluginStaticAssetEndpointDataSource<TContract>> logger =
            serviceProvider.GetService<ILogger<PluginStaticAssetEndpointDataSource<TContract>>>()
            ?? NullLogger<PluginStaticAssetEndpointDataSource<TContract>>.Instance;
        IPluginLoader<TContract> pluginLoader =
            serviceProvider.GetRequiredService<IPluginLoader<TContract>>();
        IEnumerable<IPluginStaticAssetProvider<TContract>> providers =
            serviceProvider.GetServices<IPluginStaticAssetProvider<TContract>>();
        PluginStaticAssetRegistry registry =
            serviceProvider.GetRequiredService<PluginStaticAssetRegistry>();
        IOptionsMonitor<PluginEndpointOptions>? optionsMonitor =
            serviceProvider.GetService<IOptionsMonitor<PluginEndpointOptions>>();

        PluginStaticAssetEndpointDataSource<TContract> dataSource = new(
            logger, pluginLoader, providers, registry, optionsMonitor);

        lifetimeTracker.Track(dataSource);
        endpoints.DataSources.Add(dataSource);

        return new PluginEndpointConventionBuilder(dataSource.AddConvention, dataSource.AddFinallyConvention);
    }
}
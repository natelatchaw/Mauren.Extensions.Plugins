using System.Collections.Generic;
using System;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// ReSharper disable once CheckNamespace - IEndpointConventionBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Extension methods for mapping plugin endpoints onto an <see cref="IEndpointRouteBuilder"/>.
/// </summary>
public static class PluginEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Attaches a dedicated dynamic plugin endpoint data source for <typeparamref name="TContract"/>
    /// plugins to <paramref name="endpoints"/> so their mapped endpoints participate in routing
    /// with isolated conventions.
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
    /// the plugin endpoints added by this call.
    /// </returns>
    ///
    /// <exception cref="InvalidOperationException">
    /// Thrown when <c>IServiceCollection.AddPluginEndpoints&lt;TContract&gt;()</c> has not been called
    /// during service registration, or when
    /// <see cref="Microsoft.AspNetCore.Components.IComponentPropertyActivator"/> was overwritten or removed
    /// after plugin services were registered.
    /// </exception>
    public static PluginEndpointConventionBuilder MapPluginEndpoints<TContract>(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        
        IServiceProvider serviceProvider = endpoints.ServiceProvider;
        // Validate that the PluginEndpointsMarker has been registered with DI
        if (serviceProvider.GetService<PluginEndpointsMarker<TContract>>() is null)
        {
            throw new InvalidOperationException(
                $"Unable to find the required services for plugin endpoints of contract '{typeof(TContract).Name}'. " +
                $"Please add all the required services by calling 'IServiceCollection.AddPluginEndpoints<{typeof(TContract).Name}>()' " +
                "in the application startup code.");
        }
        // Validate that PluginComponentPropertyActivator is active
        PluginComponentPropertyActivator.EnsureActive(serviceProvider);
        // Get the singleton PluginEndpointLifetimeTracker
        PluginEndpointLifetimeTracker lifetimeTracker =
            serviceProvider.GetRequiredService<PluginEndpointLifetimeTracker>();
        
        // Get the ILogger service for the PluginEndpointDataSource
        ILogger<PluginEndpointDataSource<TContract>> logger =
            serviceProvider.GetService<ILogger<PluginEndpointDataSource<TContract>>>()
            ?? NullLogger<PluginEndpointDataSource<TContract>>.Instance;
        // Get the IPluginLoader service
        IPluginLoader<TContract> pluginLoader =
            serviceProvider.GetRequiredService<IPluginLoader<TContract>>();
        // Get the IOptionsMonitor service for PluginEndpointOptions
        IOptionsMonitor<PluginEndpointOptions> optionsMonitor =
            serviceProvider.GetRequiredService<IOptionsMonitor<PluginEndpointOptions>>();
        
        // Get the named PluginEndpointOptions instance from the IOptionsMonitor service
        PluginEndpointOptions options = optionsMonitor.Get(PluginEndpointDataSource<TContract>.OptionsName);
        // Get the IEndpointRegistrationStrategy from PluginEndpointOptions
        IEndpointRegistrationStrategy endpointRegistrationStrategy =
            options.EndpointRegistrationStrategy ?? new StartupEndpointRegistrationStrategy();

        // Initialize a list of IPluginEndpointMapper implementations
        List<IPluginEndpointMapper> pluginEndpointMappers =
        [
            new TypeEndpointRegistrationMapper(endpointRegistrationStrategy),
        ];

        // Initialize a PluginEndpointDataSource
        PluginEndpointDataSource<TContract> dataSource = new(logger, pluginLoader, serviceProvider,
            pluginEndpointMappers, optionsMonitor);
        
        // Track the lifetime of the PluginEndpointDataSource as IDisposable
        lifetimeTracker.Track(dataSource);
        // Add the initialized PluginEndpointDataSource to the endpoint's list of DataSources
        endpoints.DataSources.Add(dataSource);

        return new PluginEndpointConventionBuilder(dataSource.AddConvention, dataSource.AddFinallyConvention);
    }
}

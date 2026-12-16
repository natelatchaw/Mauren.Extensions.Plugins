using System.Collections.Generic;
using System;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// ReSharper disable once CheckNamespace - IEndpointRouteBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Extension methods for mapping dynamic plugin Razor component endpoints onto an <see cref="IEndpointRouteBuilder"/>.
/// </summary>
public static class PluginRazorComponentsEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps routable Razor components (<c>@page</c>) discovered in loaded <typeparamref name="TContract"/>
    /// plugins onto <paramref name="endpoints"/>, rendered inside the host's
    /// <typeparamref name="TRootComponent"/> shell.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract interface or base class type.
    /// </typeparam>
    ///
    /// <typeparam name="TRootComponent">
    /// The host application's root Razor component type (for example, <c>App</c>).
    /// </typeparam>
    ///
    /// <param name="endpoints">
    /// The <see cref="IEndpointRouteBuilder"/> to attach the plugin Razor component endpoint data source to.
    /// </param>
    ///
    /// <param name="configure">
    /// An optional delegate to configure the underlying <see cref="RazorComponentsEndpointConventionBuilder"/>
    /// (for example, to attach additional render modes such as WebAssembly).
    /// </param>
    ///
    /// <returns>
    /// A <see cref="PluginRazorComponentsEndpointConventionBuilder"/> that can be used to further customize
    /// the plugin Razor component endpoints (such as chaining <c>.AddInteractiveServerRenderMode()</c> or
    /// <c>.RequireAuthorization()</c>).
    /// </returns>
    ///
    /// <exception cref="InvalidOperationException">
    /// Thrown when <c>IServiceCollection.AddPluginRazorComponents&lt;TContract&gt;()</c> has not been called
    /// during service registration, or when
    /// <see cref="IComponentPropertyActivator"/> was overwritten or removed after plugin services were
    /// registered.
    /// </exception>
    public static PluginRazorComponentsEndpointConventionBuilder MapPluginRazorComponents<TContract, TRootComponent>(
        this IEndpointRouteBuilder endpoints,
        Action<RazorComponentsEndpointConventionBuilder>? configure = null)
        where TRootComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        IServiceProvider serviceProvider = endpoints.ServiceProvider;
        // Validate that the PluginRazorComponentsMarker has been registered with DI
        if (serviceProvider.GetService<PluginRazorComponentsMarker<TContract>>() is null)
        {
            throw new InvalidOperationException(
                $"Unable to find the required services for plugin Razor components of contract '{typeof(TContract).Name}'. " +
                $"Please add all the required services by calling 'IServiceCollection.AddPluginRazorComponents<{typeof(TContract).Name}>()' " +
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

        // Initialize a new RazorComponentEndpointMapper
        RazorComponentEndpointMapper<TRootComponent> razorComponentEndpointMapper = new(configure);
        // Initialize a list of IPluginEndpointMapper implementations
        List<IPluginEndpointMapper> pluginEndpointMappers =
        [
            razorComponentEndpointMapper,
        ];

        // Initialize a PluginEndpointDataSource
        PluginEndpointDataSource<TContract> dataSource = new(logger, pluginLoader, serviceProvider,
            pluginEndpointMappers, optionsMonitor);
        
        // Track the lifetime of the PluginEndpointDataSource as IDisposable
        lifetimeTracker.Track(dataSource);
        // Add the initialized PluginEndpointDataSource to the endpoint's list of DataSources
        endpoints.DataSources.Add(dataSource);

        return new PluginRazorComponentsEndpointConventionBuilder(dataSource.AddConvention,
            dataSource.AddFinallyConvention, razorConfigure =>
            {
                razorComponentEndpointMapper.AddConfiguration(razorConfigure);
                dataSource.RemapLoadedPlugins();
            });
    }
}

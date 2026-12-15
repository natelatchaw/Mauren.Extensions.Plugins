using System;
using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Endpoints.Internal;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

// ReSharper disable once CheckNamespace - Dependency Injection extensions
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering plugin Razor component services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class PluginRazorComponentsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the services required to discover, route, and activate Razor components bundled
    /// inside <typeparamref name="TContract"/> plugins, including <see cref="IPluginComponentAssemblies"/>
    /// for Blazor <c>&lt;Router AdditionalAssemblies="..."&gt;</c> integration and composite
    /// host/plugin DI scoping for <c>@inject</c> properties across SSR, Interactive Server circuits,
    /// and host-rendered plugin child components.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract interface or base class type.
    /// </typeparam>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to add services to.
    /// </param>
    ///
    /// <param name="configureOptions">
    /// An optional delegate to configure <see cref="PluginEndpointOptions"/> (such as
    /// <see cref="PluginEndpointOptions.UnloadDrainTimeout"/>) for <typeparamref name="TContract"/>.
    /// Multiple calls compose cleanly via <c>Microsoft.Extensions.Options</c>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    ///
    /// <remarks>
    /// Pair this call with
    /// <c>app.MapPluginRazorComponents&lt;TContract, TRootComponent&gt;()</c>
    /// to dynamically expose routable (<c>@page</c>) plugin components in ASP.NET Core routing.
    /// When plugins only provide non-routable child components (widgets) rendered inside host pages,
    /// calling <see cref="AddPluginRazorComponents{TContract}"/> alone is sufficient to enable
    /// composite DI scoping.
    /// </remarks>
    public static IServiceCollection AddPluginRazorComponents<TContract>(this IServiceCollection services,
        Action<PluginEndpointOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        String optionsName = PluginEndpointDataSource<TContract>.OptionsName;
        OptionsBuilder<PluginEndpointOptions> optionsBuilder = services.AddOptions<PluginEndpointOptions>(optionsName);
        if (configureOptions is not null)
        {
            // Apply the caller's action to the plugin endpoint options instance
            optionsBuilder.Configure(configureOptions);
        }

        // Register the PluginComponentRegistry service
        services.TryAddSingleton<PluginComponentRegistry>();
        // Register IPluginComponentAssemblies to return the singleton PluginComponentRegistry service
        services.TryAddSingleton<IPluginComponentAssemblies>(serviceProvider =>
            serviceProvider.GetRequiredService<PluginComponentRegistry>());
        // Register the PluginComponentScopeCache
        services.TryAddScoped<PluginComponentScopeCache>();
        // Register a new PluginComponentSource service for the provided TContract
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPluginComponentSource, PluginComponentSource<TContract>>());
        
        // Register the PluginRazorComponentsMarker to signify that AddPluginRazorComponents has been registered with DI
        services.TryAddSingleton<PluginRazorComponentsMarker<TContract>>();
        // Register the PluginEndpointLifetimeTracker to handle disposal of created data sources on shutdown
        services.TryAddSingleton<PluginEndpointLifetimeTracker>();
        
        PluginComponentPropertyActivator.Register(services);

        return services;
    }
    
    /// <summary>
    /// Re-applies plugin component property activation so it decorates the last registered
    /// non-keyed <see cref="Microsoft.AspNetCore.Components.IComponentPropertyActivator"/>
    /// in <paramref name="services"/>.
    /// </summary>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to update.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    ///
    /// <remarks>
    /// Call this after any third-party or custom registration of
    /// <see cref="Microsoft.AspNetCore.Components.IComponentPropertyActivator"/> that runs after
    /// <see cref="AddPluginRazorComponents{TContract}"/> or <c>AddPluginEndpoints&lt;TContract&gt;</c>.
    /// Calling this method is idempotent when plugin property activation is already the last
    /// non-keyed registration.
    /// </remarks>
    public static IServiceCollection EnsurePluginComponentPropertyActivator(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        PluginComponentPropertyActivator.Register(services);
        
        return services;
    }
}

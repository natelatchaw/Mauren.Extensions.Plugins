using System;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Registers the shared ASP.NET Core plugin infrastructure required by both Minimal API endpoints
/// and Blazor Razor components.
/// </summary>
internal static class PluginServiceRegistration
{
    /// <summary>
    /// Registers named <see cref="PluginEndpointOptions"/>, component assembly tracking, scoped
    /// circuit caches, lifetime tracking, and plugin property activation for <typeparamref name="TContract"/>.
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
    /// An optional delegate to configure <see cref="PluginEndpointOptions"/> for <typeparamref name="TContract"/>.
    /// </param>
    public static void AddSharedServices<TContract>(IServiceCollection services,
        Action<PluginEndpointOptions>? configureOptions)
    {
        String optionsName = PluginEndpointDataSource<TContract>.OptionsName;
        OptionsBuilder<PluginEndpointOptions> optionsBuilder = services.AddOptions<PluginEndpointOptions>(optionsName);
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton<PluginComponentRegistry>();
        services.TryAddSingleton<IPluginComponentAssemblies>(serviceProvider =>
            serviceProvider.GetRequiredService<PluginComponentRegistry>());
        services.TryAddScoped<PluginComponentScopeCache>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPluginComponentSource, PluginComponentSource<TContract>>());
        services.TryAddSingleton<PluginEndpointLifetimeTracker>();

        PluginComponentPropertyActivator.Register(services);
    }
}

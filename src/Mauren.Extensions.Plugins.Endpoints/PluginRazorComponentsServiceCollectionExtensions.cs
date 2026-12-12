using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Endpoints.Internal;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System;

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
    public static IServiceCollection AddPluginRazorComponents<TContract>(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PluginComponentRegistry>();
        services.TryAddSingleton<IPluginComponentAssemblies>((IServiceProvider serviceProvider) =>
            serviceProvider.GetRequiredService<PluginComponentRegistry>());
        services.TryAddScoped<PluginComponentScopeCache>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPluginComponentSource, PluginComponentSource<TContract>>());
        services.TryAddSingleton<PluginRazorComponentsMarker<TContract>>();
        PluginComponentPropertyActivator.Register(services);

        return services;
    }
}

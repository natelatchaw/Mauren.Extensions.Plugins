using Mauren.Extensions.Plugins;
using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Endpoints.Internal;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;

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
    /// during service registration.
    /// </exception>
    public static PluginRazorComponentsEndpointConventionBuilder MapPluginRazorComponents<TContract, TRootComponent>(
        this IEndpointRouteBuilder endpoints,
        Action<RazorComponentsEndpointConventionBuilder>? configure = null)
        where TRootComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        IServiceProvider serviceProvider = endpoints.ServiceProvider;
        if (serviceProvider.GetService<PluginRazorComponentsMarker<TContract>>() is null)
        {
            throw new InvalidOperationException(
                $"Unable to find the required services for plugin Razor components of contract '{typeof(TContract).Name}'. " +
                $"Please add all the required services by calling 'IServiceCollection.AddPluginRazorComponents<{typeof(TContract).Name}>()' " +
                "in the application startup code.");
        }

        ILogger<PluginEndpointDataSource<TContract>> logger =
            serviceProvider.GetRequiredService<ILogger<PluginEndpointDataSource<TContract>>>();
        IPluginLoader<TContract> pluginLoader =
            serviceProvider.GetRequiredService<IPluginLoader<TContract>>();
        PluginComponentRegistry componentRegistry =
            serviceProvider.GetRequiredService<PluginComponentRegistry>();

        RazorComponentEndpointMapper<TRootComponent> mapper = new(configure);
        PluginEndpointDataSource<TContract> dataSource = new(logger, pluginLoader, serviceProvider, [mapper]);
        componentRegistry.TrackDisposable(dataSource);

        endpoints.DataSources.Add(dataSource);

        return new PluginRazorComponentsEndpointConventionBuilder(
            dataSource.AddConvention,
            dataSource.AddFinallyConvention,
            (Action<RazorComponentsEndpointConventionBuilder> razorConfigure) =>
            {
                mapper.AddConfiguration(razorConfigure);
                dataSource.RemapLoadedPlugins();
            });
    }
}

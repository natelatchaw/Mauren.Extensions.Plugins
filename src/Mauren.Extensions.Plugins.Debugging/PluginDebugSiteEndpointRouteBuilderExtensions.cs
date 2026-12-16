using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Mauren.Extensions.Plugins;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins.Debugging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

// ReSharper disable once CheckNamespace - IEndpointRouteBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Extension methods for mapping plugin debug site endpoints onto an <see cref="IEndpointRouteBuilder"/>.
/// </summary>
public static class PluginDebugSiteEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the debug shell, plugin endpoints, plugin Razor components, and diagnostic API endpoints
    /// (<c>/_debug/info</c>, <c>/_debug/reload</c>, <c>/_debug/gc-check</c>) onto <paramref name="endpoints"/>.
    /// </summary>
    /// <typeparam name="TContract">The plugin contract implemented by the plugin under development.</typeparam>
    /// <param name="endpoints">The <see cref="IEndpointRouteBuilder"/> to map routes onto.</param>
    /// <returns>The <paramref name="endpoints"/> instance for chaining.</returns>
    public static IEndpointRouteBuilder MapPluginDebugSite<TContract>(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        String? entryAssemblyName = Assembly.GetEntryAssembly()?.GetName().Name;
        if (!String.IsNullOrEmpty(entryAssemblyName) &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, $"{entryAssemblyName}.staticwebassets.endpoints.json")))
        {
            endpoints.MapStaticAssets();
        }
        endpoints.MapRazorComponents<Mauren.Extensions.Plugins.Debugging.Components.DebugShellApp>()
            .AddInteractiveServerRenderMode();
        endpoints.MapPluginEndpoints<TContract>();
        endpoints.MapPluginRazorComponents<TContract, Mauren.Extensions.Plugins.Debugging.Components.DebugShellApp>()
            .AddInteractiveServerRenderMode();
        endpoints.MapPluginDebugSiteApi<TContract>();

        return endpoints;
    }

    /// <summary>
    /// Maps the diagnostic HTTP endpoints for the plugin debug site:
    /// <c>GET /_debug/info</c>, <c>POST /_debug/reload</c>, and <c>POST /_debug/gc-check</c>.
    /// </summary>
    /// <typeparam name="TContract">The plugin contract implemented by the plugin under development.</typeparam>
    /// <param name="endpoints">The <see cref="IEndpointRouteBuilder"/> to map API routes onto.</param>
    /// <returns>The <paramref name="endpoints"/> instance for chaining.</returns>
    public static IEndpointRouteBuilder MapPluginDebugSiteApi<TContract>(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder group = endpoints.MapGroup("/_debug");

        group.MapGet("/info", (
            PluginDebugSiteState state,
            IPluginLoader<TContract> loader,
            IPluginComponentAssemblies componentAssemblies,
            EndpointDataSource endpointDataSource) =>
        {
            PluginDebugSiteInfo snapshot = state.GetSnapshot();
            List<String> routes = endpointDataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Select(endpoint => endpoint.RoutePattern.RawText ?? endpoint.DisplayName ?? String.Empty)
                .Where(route => !String.IsNullOrEmpty(route))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(route => route, StringComparer.Ordinal)
                .ToList();

            return Results.Ok(new
            {
                snapshot.ContractName,
                snapshot.PluginAssemblyPath,
                snapshot.PluginId,
                snapshot.LoadContextName,
                snapshot.DiscoveredTypes,
                snapshot.LastError,
                snapshot.LastLoadedAt,
                snapshot.TrackedUnloadedContexts,
                snapshot.AliveUnloadedContexts,
                LoadedPluginCount = loader.Plugins.Count,
                ComponentAssemblies = componentAssemblies.Assemblies
                    .Select(assembly => assembly.GetName().Name ?? assembly.FullName ?? String.Empty)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToList(),
                Routes = routes
            });
        });

        group.MapPost("/reload", async (PluginDebugSiteState state, CancellationToken cancellationToken) =>
        {
            PluginDebugSiteInfo info = await state.ReloadAsync(cancellationToken).ConfigureAwait(false);
            return Results.Ok(info);
        });

        group.MapPost("/gc-check", (PluginDebugSiteState state) =>
        {
            PluginDebugGcCheckResult result = state.CheckGarbageCollection();
            return Results.Ok(result);
        });

        return endpoints;
    }
}

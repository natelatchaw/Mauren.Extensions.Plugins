using System;
using System.Runtime.Loader;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Spike.DebugSitePlugin;

/// <summary>
/// Default-convention plugin startup: registers plugin services and maps plugin Minimal API endpoints.
/// </summary>
public sealed class Startup
{
    /// <summary>
    /// Registers plugin-scoped services.
    /// </summary>
    /// <param name="services">The plugin's service collection.</param>
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<GreetingService>();
        services.AddHostedService<SpikeWorker>();
    }

    /// <summary>
    /// Maps plugin Minimal API endpoints.
    /// </summary>
    /// <param name="endpoints">The plugin endpoint route builder.</param>
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // Returns plain text on purpose: serializing plugin-defined (e.g. anonymous) types through System.Text.Json
        // populates serializer metadata caches, which is a separate unload concern from what this spike measures.
        endpoints.MapGet("/spike/api/hello", (GreetingService greeting) =>
            Results.Text($"{greeting.Greet("minimal API")} (load context: {AssemblyLoadContext.GetLoadContext(typeof(Startup).Assembly)?.Name})"));
    }
}

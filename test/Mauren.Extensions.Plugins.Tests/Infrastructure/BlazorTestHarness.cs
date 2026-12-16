using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using Mauren.Extensions.Plugins.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins.Tests.Infrastructure;

/// <summary>
/// Shared Blazor test fixtures, web-app builders, and endpoint rendering helpers used across
/// Razor component test suites.
/// </summary>
internal static class BlazorTestHarness
{
    internal const String RazorComponentPluginSource = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Components;
        using Microsoft.AspNetCore.Components.Rendering;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class BlazorPlugin : ITestPlugin
        {
            public string Name => "BlazorPlugin";
        }

        public sealed class PluginPageModel
        {
            public string Headline => "PluginRazorHeadline";
        }

        public sealed class Startup
        {
            public void ConfigureServices(IServiceCollection services)
            {
                services.AddScoped<PluginPageModel>();
                services.AddKeyedSingleton<string>("banner", "PluginKeyedBanner");
            }

            public void MapEndpoints(IEndpointRouteBuilder endpoints)
            {
                endpoints.MapGet("/plugin/api/ping", () => "pong");
            }
        }

        [Route("/plugin/page")]
        public sealed class PluginRoutablePage : ComponentBase
        {
            [Inject]
            private PluginPageModel Model { get; set; } = default!;

            [Inject(Key = "banner")]
            private string Banner { get; set; } = default!;

            [Inject]
            private HostOnlyService HostService { get; set; } = default!;

            protected override void BuildRenderTree(RenderTreeBuilder builder)
            {
                builder.OpenElement(0, "h1");
                builder.AddContent(1, $"{Model.Headline}|{Banner}|{HostService.Value}");
                builder.CloseElement();
            }
        }

        // Non-public routable component must NOT be discovered
        [Route("/plugin/internal-page")]
        internal sealed class InternalRoutablePage : ComponentBase
        {
        }

        // Abstract routable component must NOT be discovered
        [Route("/plugin/abstract-page")]
        public abstract class AbstractRoutablePage : ComponentBase
        {
        }

        // Public component without [Route] must NOT be mapped
        public sealed class NonRoutableWidget : ComponentBase
        {
        }
        """;

    internal static (WebApplication App, EndpointDataSource RazorDataSource) CreateBlazorWebApp(
        Action<RazorComponentsEndpointConventionBuilder>? configureRazor = null,
        Action<IServiceCollection>? configureServices = null,
        Action<PluginRazorComponentsEndpointConventionBuilder>? configureConventions = null,
        Action<PluginLoaderOptions>? configureLoader = null,
        Boolean enableInteractiveServer = false)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        IRazorComponentsBuilder razorBuilder = builder.Services.AddRazorComponents();
        if (enableInteractiveServer)
        {
            razorBuilder.AddInteractiveServerComponents();
        }

        builder.Services.AddScoped((IServiceProvider _) => new HostOnlyService("host-blazor-svc"));
        configureServices?.Invoke(builder.Services);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration, configureLoader);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        WebApplication app = builder.Build();
        RazorComponentsEndpointConventionBuilder hostRazor = app.MapRazorComponents<TestRouterApp>();
        if (enableInteractiveServer)
        {
            hostRazor.AddInteractiveServerRenderMode();
        }

        Int32 beforeCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        PluginRazorComponentsEndpointConventionBuilder conventionBuilder =
            app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>(configureRazor);
        configureConventions?.Invoke(conventionBuilder);
        EndpointDataSource razorDataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeCount).Single();

        return (app, razorDataSource);
    }

    internal static async Task<(Int32 StatusCode, String Html)> RenderEndpointAsync(
        IServiceProvider hostRootServices,
        RouteEndpoint endpoint,
        String path)
    {
        await using AsyncServiceScope hostRequestScope = hostRootServices.CreateAsyncScope();
        DefaultHttpContext httpContext = new()
        {
            RequestServices = hostRequestScope.ServiceProvider,
        };
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Scheme = "http";
        httpContext.Request.Host = new HostString("localhost");
        httpContext.Request.Path = path;
        httpContext.Response.Body = new MemoryStream();
        httpContext.SetEndpoint(endpoint);

        await endpoint.RequestDelegate!(httpContext);

        httpContext.Response.Body.Position = 0;
        using StreamReader reader = new(httpContext.Response.Body, Encoding.UTF8);
        String html = await reader.ReadToEndAsync();
        return (httpContext.Response.StatusCode, html);
    }

    internal sealed class RecordingComponentPropertyActivator : IComponentPropertyActivator
    {
        public Int32 InvocationCount { get; private set; }
        public Boolean SawPluginService { get; private set; }

        public Action<IServiceProvider, IComponent> GetActivator(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type componentType)
        {
            return (IServiceProvider sp, IComponent component) =>
            {
                InvocationCount++;

                if (componentType.Name == "PluginRoutablePage")
                {
                    Type? modelType = componentType.Assembly.GetType("PluginPageModel");
                    if (modelType is not null && sp.GetService(modelType) is not null)
                    {
                        SawPluginService = true;
                    }
                }

                for (Type? current = componentType; current is not null && current != typeof(Object); current = current.BaseType)
                {
                    foreach (PropertyInfo property in current.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        InjectAttribute? inject = property.GetCustomAttribute<InjectAttribute>(inherit: false);
                        if (inject is null || property.SetMethod is null) continue;

                        Object? value = inject.Key is null
                            ? sp.GetService(property.PropertyType)
                            : ((IKeyedServiceProvider)sp).GetKeyedService(property.PropertyType, inject.Key);

                        if (value is not null)
                        {
                            property.SetValue(component, value);
                        }
                    }
                }
            };
        }
    }
}

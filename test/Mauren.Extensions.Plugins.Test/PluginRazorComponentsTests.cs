using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Test.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;

namespace Mauren.Extensions.Plugins.Test;

[TestClass]
public sealed class PluginRazorComponentsTests
{
    private const String RazorComponentPluginSource = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Components;
        using Microsoft.AspNetCore.Components.Rendering;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Test.Infrastructure;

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

    private static (WebApplication App, EndpointDataSource PluginDataSource) CreateBlazorWebApp(
        Action<RazorComponentsEndpointConventionBuilder>? configureRazor = null,
        Action<IServiceCollection>? configureServices = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddScoped(_ => new HostOnlyService("host-blazor-svc"));
        configureServices?.Invoke(builder.Services);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>(options =>
        {
            options.AddRazorComponents<TestRouterApp>(configureRazor);
        });

        WebApplication app = builder.Build();
        app.MapRazorComponents<TestRouterApp>();

        Int32 beforeCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        app.MapPluginEndpoints<ITestPlugin>();
        EndpointDataSource pluginDataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeCount).Single();

        return (app, pluginDataSource);
    }

    [TestMethod]
    public async Task AddRazorComponents_DiscoversOnlyPublicConcreteRoutableComponentsDoesNotDuplicateHostPagesAndCoexistsWithMinimalApis()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp(
            convention => convention.WithMetadata("PluginRazorConventionApplied"));

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            List<RouteEndpoint> endpoints = dataSource.Endpoints.OfType<RouteEndpoint>().ToList();
            List<String?> routePatterns = endpoints.Select(e => e.RoutePattern.RawText).ToList();

            // Plugin Minimal API endpoint + plugin routable Razor component both exist
            CollectionAssert.Contains(routePatterns, "/plugin/api/ping");
            CollectionAssert.Contains(routePatterns, "/plugin/page");

            // Host-owned page must NOT be duplicated in plugin data source
            CollectionAssert.DoesNotContain(routePatterns, "/host-only-page");

            // Internal, abstract, and non-routable components must NOT be mapped
            CollectionAssert.DoesNotContain(routePatterns, "/plugin/internal-page");
            CollectionAssert.DoesNotContain(routePatterns, "/plugin/abstract-page");

            // Convention callback was applied to plugin Razor component endpoint
            RouteEndpoint pageEndpoint = endpoints.Single(e => e.RoutePattern.RawText == "/plugin/page");
            Assert.AreEqual("PluginRazorConventionApplied", pageEndpoint.Metadata.GetMetadata<String>());
            Assert.IsNotNull(pageEndpoint.Metadata.GetMetadata<ComponentTypeMetadata>());
            Assert.AreEqual("PluginRoutablePage", pageEndpoint.Metadata.GetMetadata<ComponentTypeMetadata>()!.Type.Name);

            // Unloading removes both Razor component and Minimal API endpoints
            await loader.UnloadAsync(id);
            Assert.AreEqual(0, dataSource.Endpoints.Count);
        }
    }

    [TestMethod]
    public async Task AddRazorComponents_PluginComponentEndpoint_ExecutesWithCompositeHostAndPluginServices()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp();

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint pageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/plugin/page");

            await using AsyncServiceScope hostRequestScope = app.Services.CreateAsyncScope();
            DefaultHttpContext httpContext = new()
            {
                RequestServices = hostRequestScope.ServiceProvider,
            };
            httpContext.Request.Method = HttpMethods.Get;
            httpContext.Request.Scheme = "http";
            httpContext.Request.Host = new HostString("localhost");
            httpContext.Request.Path = "/plugin/page";
            httpContext.Response.Body = new MemoryStream();
            httpContext.SetEndpoint(pageEndpoint);

            await pageEndpoint.RequestDelegate!(httpContext);

            httpContext.Response.Body.Position = 0;
            using StreamReader reader = new(httpContext.Response.Body, Encoding.UTF8);
            String html = await reader.ReadToEndAsync();

            Assert.AreEqual(200, httpContext.Response.StatusCode);
            StringAssert.Contains(html, "host-shell");
            StringAssert.Contains(html, "PluginRazorHeadline|PluginKeyedBanner|host-blazor-svc");
        }
    }

    [TestMethod]
    public async Task AddRazorComponents_DecoratesExistingHostComponentPropertyActivatorWithoutDoubleWrapping()
    {
        RecordingComponentPropertyActivator customActivator = new();

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp(
            configureServices: services =>
            {
                services.AddSingleton<IComponentPropertyActivator>(customActivator);
                // Registering a second contract with AddRazorComponents must not double-wrap
                services.AddPluginLoader<ISecondaryTestPlugin>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
                services.AddPluginEndpoints<ISecondaryTestPlugin>(o => o.AddRazorComponents<TestRouterApp>());
            });

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint pageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/plugin/page");

            await using AsyncServiceScope hostRequestScope = app.Services.CreateAsyncScope();
            DefaultHttpContext httpContext = new()
            {
                RequestServices = hostRequestScope.ServiceProvider,
            };
            httpContext.Request.Method = HttpMethods.Get;
            httpContext.Request.Scheme = "http";
            httpContext.Request.Host = new HostString("localhost");
            httpContext.Request.Path = "/plugin/page";
            httpContext.Response.Body = new MemoryStream();
            httpContext.SetEndpoint(pageEndpoint);

            await pageEndpoint.RequestDelegate!(httpContext);

            Assert.IsGreaterThan(0, customActivator.InvocationCount, "Expected decorated host IComponentPropertyActivator to be invoked.");
            Assert.IsTrue(customActivator.SawPluginService, "Expected decorated activator to receive the composite host/plugin service provider.");
        }
    }

    [TestMethod]
    public async Task AddRazorComponents_PluginWithoutRoutableComponents_MapsNoRazorEndpointsAndDoesNotFail()
    {
        const String nonRazorPluginSource = """
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class PlainPlugin : ITestPlugin
            {
                public string Name => "Plain";
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(nonRazorPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp();

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assert.AreEqual(0, dataSource.Endpoints.Count);
        }
    }

    private sealed class RecordingComponentPropertyActivator : IComponentPropertyActivator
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

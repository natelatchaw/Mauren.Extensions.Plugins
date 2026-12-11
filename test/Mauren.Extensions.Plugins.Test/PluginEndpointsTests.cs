using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Test.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using System.Text;

namespace Mauren.Extensions.Plugins.Test;

[TestClass]
public sealed class PluginEndpointsTests
{
    private const String BasicEndpointsPluginSource = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Test.Infrastructure;

        public sealed class EndpointPlugin : ITestPlugin
        {
            public string Name => "Endpoints";
        }

        public sealed class PluginOnlyService
        {
            public string Greeting => "HelloFromPlugin";
        }

        public sealed class PluginServicesStartup
        {
            public void ConfigureServices(IServiceCollection services)
            {
                services.AddScoped<PluginOnlyService>();
            }
        }

        public sealed class PluginEndpointsStartup(TestEventRecorder recorder)
        {
            public void MapEndpoints(IEndpointRouteBuilder endpoints)
            {
                if (!recorder.MapEndpointsEnabled)
                    return;

                endpoints.MapGet("/plugin/hello", (PluginOnlyService svc) => $"{svc.Greeting}:{recorder.CurrentVersion}")
                    .WithMetadata("CustomEndpointMetadata");
            }
        }
        """;

    private static (WebApplication App, EndpointDataSource PluginDataSource) CreateWebApp(
        TestEventRecorder recorder,
        Action<IServiceCollection>? configureServices = null,
        Action<PluginLoaderOptions>? configureLoader = null,
        Action<PluginEndpointOptions>? configureEndpoints = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(recorder);
        configureServices?.Invoke(builder.Services);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration, options =>
        {
            options.ForwardHostService<TestEventRecorder>();
            configureLoader?.Invoke(options);
        });
        builder.Services.AddPluginEndpoints<ITestPlugin>(configureEndpoints);

        WebApplication app = builder.Build();
        Int32 beforeCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        app.MapPluginEndpoints<ITestPlugin>();
        EndpointDataSource pluginDataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeCount).Single();

        return (app, pluginDataSource);
    }

    private static async Task<(Int32 StatusCode, String Body)> InvokeEndpointAsync(
        IServiceProvider hostRootServices,
        Endpoint endpoint,
        String path = "/")
    {
        await using AsyncServiceScope hostRequestScope = hostRootServices.CreateAsyncScope();
        DefaultHttpContext httpContext = new()
        {
            RequestServices = hostRequestScope.ServiceProvider,
        };
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Path = path;
        httpContext.Response.Body = new MemoryStream();
        httpContext.SetEndpoint(endpoint);

        await endpoint.RequestDelegate!(httpContext);

        httpContext.Response.Body.Position = 0;
        using StreamReader reader = new(httpContext.Response.Body, Encoding.UTF8);
        String body = await reader.ReadToEndAsync();
        return (httpContext.Response.StatusCode, body);
    }

    [TestMethod]
    public async Task MapPluginEndpoints_DynamicallyRegistersOnLoadSignalsChangeTokenAndRemovesOnUnload()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BasicEndpointsPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(recorder);
        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

            Assert.AreEqual(0, dataSource.Endpoints.Count);
            IChangeToken tokenBeforeLoad = dataSource.GetChangeToken();
            Assert.IsFalse(tokenBeforeLoad.HasChanged);

            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assert.IsTrue(tokenBeforeLoad.HasChanged, "Change token must fire when plugin endpoints are added.");
            Assert.AreEqual(1, dataSource.Endpoints.Count);

            RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
            Assert.AreEqual("/plugin/hello", routeEndpoint.RoutePattern.RawText);
            Assert.AreEqual("CustomEndpointMetadata", routeEndpoint.Metadata.GetMetadata<String>());

            (Int32 status, String body) = await InvokeEndpointAsync(app.Services, routeEndpoint, "/plugin/hello");
            Assert.AreEqual(200, status);
            Assert.AreEqual("HelloFromPlugin:v1", body);

            IChangeToken tokenBeforeUnload = dataSource.GetChangeToken();
            Assert.IsFalse(tokenBeforeUnload.HasChanged);

            await loader.UnloadAsync(id);

            Assert.IsTrue(tokenBeforeUnload.HasChanged, "Change token must fire when plugin endpoints are removed.");
            Assert.AreEqual(0, dataSource.Endpoints.Count);
        }
    }

    [TestMethod]
    public async Task MapPluginEndpoints_PicksUpPluginsLoadedBeforeMapping()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BasicEndpointsPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(recorder);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration, options =>
        {
            options.ForwardHostService<TestEventRecorder>();
        });
        builder.Services.AddPluginEndpoints<ITestPlugin>();

        await using WebApplication app = builder.Build();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        // Load BEFORE calling MapPluginEndpoints
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Int32 beforeCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        app.MapPluginEndpoints<ITestPlugin>();
        EndpointDataSource dataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeCount).Single();

        Assert.AreEqual(1, dataSource.Endpoints.Count);
    }

    [TestMethod]
    public async Task ReloadPlugin_UpdatesEndpointsAndClearsThemWhenReloadedPluginMapsNone()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BasicEndpointsPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(recorder);
        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IFileInfo file = fileProvider.GetFileInfo(compiled.RelativePath);

            await loader.LoadAsync(file);
            Assert.AreEqual(1, dataSource.Endpoints.Count);

            // Reload with v2 endpoints
            recorder.CurrentVersion = "v2";
            await loader.LoadAsync(file);
            Assert.AreEqual(1, dataSource.Endpoints.Count);
            (_, String v2Body) = await InvokeEndpointAsync(app.Services, dataSource.Endpoints.Single(), "/plugin/hello");
            Assert.AreEqual("HelloFromPlugin:v2", v2Body);

            // Reload with zero endpoints mapped -> previous endpoints must be cleared
            recorder.MapEndpointsEnabled = false;
            await loader.LoadAsync(file);
            Assert.AreEqual(0, dataSource.Endpoints.Count);
        }
    }

    [TestMethod]
    public async Task StaticMapEndpointsMethod_IsSupportedByDefaultConvention()
    {
        const String staticEndpointSource = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class StaticEndpointPlugin : ITestPlugin
            {
                public string Name => "Static";
            }

            internal sealed class StaticStartup
            {
                public static void MapEndpoints(IEndpointRouteBuilder endpoints)
                {
                    endpoints.MapGet("/plugin/static", () => "StaticOk");
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(staticEndpointSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(recorder);
        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assert.AreEqual(1, dataSource.Endpoints.Count);
            (_, String body) = await InvokeEndpointAsync(app.Services, dataSource.Endpoints.Single(), "/plugin/static");
            Assert.AreEqual("StaticOk", body);
        }
    }

    [TestMethod]
    public async Task CustomEndpointRegistrationStrategy_ReplacesDefaultDiscovery()
    {
        const String customModuleSource = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class CustomEndpointPlugin : ITestPlugin
            {
                public string Name => "CustomEndpoint";
            }

            public sealed class MyEndpoints : ICustomEndpointModule
            {
                public void Map(IEndpointRouteBuilder endpoints)
                {
                    endpoints.MapGet("/custom/route", () => "FromCustomStrategy");
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(customModuleSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureEndpoints: options => options.EndpointRegistrationStrategy = new CustomEndpointStrategy());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assert.AreEqual(1, dataSource.Endpoints.Count);
            (_, String body) = await InvokeEndpointAsync(app.Services, dataSource.Endpoints.Single(), "/custom/route");
            Assert.AreEqual("FromCustomStrategy", body);
        }
    }

    [TestMethod]
    public async Task CompositeRequestServices_PrefersHostScopeFallsBackToPluginSupportsKeyedAndEnumerableAndDisposesPluginScope()
    {
        const String compositePluginSource = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class CompositePlugin : ITestPlugin
            {
                public string Name => "Composite";
            }

            public interface IPluginOnlyItem
            {
                string Value { get; }
            }

            public sealed class PluginItemA : IPluginOnlyItem { public string Value => "A"; }
            public sealed class PluginItemB : IPluginOnlyItem { public string Value => "B"; }

            public sealed class PluginScopedResource(TestEventRecorder recorder) : IAsyncDisposable
            {
                public string Id => "PluginScoped";

                public ValueTask DisposeAsync()
                {
                    recorder.Record("PluginRequestScopeDisposed");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class PluginSharedOverride : ISharedService
            {
                public string Source => "PluginContainer";
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginScopedResource>();
                    services.AddScoped<ISharedService, PluginSharedOverride>();
                    services.AddSingleton<IPluginOnlyItem, PluginItemA>();
                    services.AddSingleton<IPluginOnlyItem, PluginItemB>();
                    services.AddKeyedSingleton<string>("plugin-key", "plugin-keyed-value");
                    services.AddKeyedSingleton<string>("shared-key", "plugin-shadowed-value");
                }

                public void MapEndpoints(IEndpointRouteBuilder endpoints)
                {
                    endpoints.MapGet("/composite/check", (HttpContext ctx) =>
                    {
                        IServiceProvider sp = ctx.RequestServices;
                        IKeyedServiceProvider keyed = sp.GetRequiredService<IKeyedServiceProvider>();
                        IServiceProviderIsService isService = sp.GetRequiredService<IServiceProviderIsService>();
                        IServiceProviderIsKeyedService isKeyed = sp.GetRequiredService<IServiceProviderIsKeyedService>();

                        // Host-first resolution for shared service & shared keyed service
                        string sharedSource = sp.GetRequiredService<ISharedService>().Source;
                        string sharedKeyed = keyed.GetRequiredKeyedService<string>("shared-key");

                        // Host-only service resolves from host request scope
                        string hostOnly = sp.GetRequiredService<HostOnlyService>().Value;

                        // Plugin-only scoped service resolves from plugin request scope
                        string pluginScoped = sp.GetRequiredService<PluginScopedResource>().Id;

                        // Plugin-only keyed service falls back to plugin scope
                        string pluginKeyed = keyed.GetRequiredKeyedService<string>("plugin-key");

                        // Enumerable fallback to plugin scope when host has zero registrations
                        string pluginItems = string.Join(",", sp.GetServices<IPluginOnlyItem>().Select(i => i.Value));

                        // Service probing across both containers
                        bool probesOk =
                            isService.IsService(typeof(IServiceProvider)) &&
                            isService.IsService(typeof(HostOnlyService)) &&
                            isService.IsService(typeof(PluginScopedResource)) &&
                            isKeyed.IsKeyedService(typeof(string), "shared-key") &&
                            isKeyed.IsKeyedService(typeof(string), "plugin-key") &&
                            !isKeyed.IsKeyedService(typeof(string), "missing-key");

                        bool missingKeyedThrows = false;
                        try
                        {
                            keyed.GetRequiredKeyedService<string>("missing-key");
                        }
                        catch (InvalidOperationException)
                        {
                            missingKeyedThrows = true;
                        }

                        return $"{sharedSource}|{sharedKeyed}|{hostOnly}|{pluginScoped}|{pluginKeyed}|{pluginItems}|{probesOk}|{missingKeyedThrows}";
                    });

                    endpoints.MapGet("/composite/throw", (HttpContext _) =>
                    {
                        throw new InvalidOperationException("Endpoint failed");
                    });
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(compositePluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureServices: services =>
            {
                services.AddScoped<ISharedService>(_ => new TrackingHostSingleton());
                services.AddScoped(_ => new HostOnlyService("host-scoped"));
                services.AddKeyedSingleton<String>("shared-key", "host-keyed-value");
            });

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint checkEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/composite/check");

            (Int32 status, String body) = await InvokeEndpointAsync(app.Services, checkEndpoint, "/composite/check");

            Assert.AreEqual(200, status);
            Assert.AreEqual(
                "HostSingleton|host-keyed-value|host-scoped|PluginScoped|plugin-keyed-value|A,B|True|True",
                body);
            CollectionAssert.Contains(recorder.Events.ToList(), "PluginRequestScopeDisposed");

            // Verify RequestServices is restored even when the endpoint throws
            RouteEndpoint throwEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/composite/throw");

            await using AsyncServiceScope hostScope = app.Services.CreateAsyncScope();
            DefaultHttpContext throwingContext = new() { RequestServices = hostScope.ServiceProvider };
            throwingContext.Request.Method = HttpMethods.Get;
            throwingContext.Request.Path = "/composite/throw";
            throwingContext.SetEndpoint(throwEndpoint);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => throwEndpoint.RequestDelegate!(throwingContext));
            Assert.AreSame(hostScope.ServiceProvider, throwingContext.RequestServices);
        }
    }

    private sealed class CustomEndpointStrategy : IEndpointRegistrationStrategy
    {
        public Predicate<Type> ProvidesEndpoints =>
            type => type is { IsClass: true, IsAbstract: false } && typeof(ICustomEndpointModule).IsAssignableFrom(type);

        public void Apply(Type type, IEndpointRouteBuilder endpoints)
        {
            ICustomEndpointModule module = (ICustomEndpointModule)ActivatorUtilities.CreateInstance(endpoints.ServiceProvider, type);
            module.Map(endpoints);
        }
    }
}

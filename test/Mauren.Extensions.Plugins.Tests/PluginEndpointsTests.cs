using Mauren.Extensions.Plugins.AspNetCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using System.Text;
using Mauren.Extensions.Plugins.Tests.Infrastructure;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginEndpointsTests
{
    private const String BasicEndpointsPluginSource = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
        Action<PluginEndpointOptions>? configureEndpoints = null,
        Action<PluginEndpointConventionBuilder>? configureConventions = null)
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
        PluginEndpointConventionBuilder conventionBuilder = app.MapPluginEndpoints<ITestPlugin>();
        configureConventions?.Invoke(conventionBuilder);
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
    public async Task MapPluginEndpoints_StaticStartupClass_MapsEndpoints()
    {
        const String staticEndpointPluginSource = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class StaticEndpointPlugin : ITestPlugin
            {
                public string Name => "StaticEndpoint";
            }

            public static class StaticEndpointsStartup
            {
                public static void MapEndpoints(IEndpointRouteBuilder endpoints)
                {
                    endpoints.MapGet("/plugin/static", () => "HelloFromStaticStartup");
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(staticEndpointPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(recorder);
        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
            Assert.AreEqual("/plugin/static", routeEndpoint.RoutePattern.RawText);

            (Int32 status, String body) = await InvokeEndpointAsync(app.Services, routeEndpoint, "/plugin/static");
            Assert.AreEqual(200, status);
            Assert.AreEqual("HelloFromStaticStartup", body);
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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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

    [TestMethod]
    public async Task MapPluginEndpoints_AppliesChainedConventionsOnLoadAndReload()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BasicEndpointsPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureConventions: conventions => conventions
                .RequireAuthorization("PluginPolicy")
                .WithMetadata("HostGlobalMetadata"));

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IFileInfo file = fileProvider.GetFileInfo(compiled.RelativePath);

            await loader.LoadAsync(file);

            RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
            IReadOnlyList<IAuthorizeData> authMetadata = routeEndpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.AreEqual(1, authMetadata.Count);
            Assert.AreEqual("PluginPolicy", authMetadata[0].Policy);

            List<String> stringMetadata = routeEndpoint.Metadata.GetOrderedMetadata<String>().ToList();
            CollectionAssert.Contains(stringMetadata, "CustomEndpointMetadata");
            CollectionAssert.Contains(stringMetadata, "HostGlobalMetadata");

            // Reload and confirm conventions remain applied
            recorder.CurrentVersion = "v2";
            await loader.LoadAsync(file);

            RouteEndpoint reloadedEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
            Assert.AreEqual("PluginPolicy", reloadedEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);
            CollectionAssert.Contains(reloadedEndpoint.Metadata.GetOrderedMetadata<String>().ToList(), "HostGlobalMetadata");

            (Int32 status, String body) = await InvokeEndpointAsync(app.Services, reloadedEndpoint, "/plugin/hello");
            Assert.AreEqual(200, status);
            Assert.AreEqual("HelloFromPlugin:v2", body);
        }
    }

    [TestMethod]
    public async Task MapPluginEndpoints_AppliesConventionsToPreLoadedPluginsWithoutDoubleApplication()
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

        // Load plugin BEFORE MapPluginEndpoints and BEFORE conventions are registered
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Int32 beforeCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        PluginEndpointConventionBuilder conventionBuilder = app.MapPluginEndpoints<ITestPlugin>();
        EndpointDataSource dataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeCount).Single();

        IChangeToken tokenBeforeFirst = dataSource.GetChangeToken();
        conventionBuilder.RequireAuthorization("PreLoadedPolicy");
        Assert.IsTrue(tokenBeforeFirst.HasChanged, "Change token must fire when adding a convention with pre-loaded plugins.");

        IChangeToken tokenBeforeSecond = dataSource.GetChangeToken();
        conventionBuilder.WithMetadata("SecondConvention");
        Assert.IsTrue(tokenBeforeSecond.HasChanged, "Change token must fire when chaining additional conventions.");

        RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
        IReadOnlyList<IAuthorizeData> authMetadata = routeEndpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
        Assert.AreEqual(1, authMetadata.Count, "Earlier conventions must not be applied more than once.");
        Assert.AreEqual("PreLoadedPolicy", authMetadata[0].Policy);

        List<String> stringMetadata = routeEndpoint.Metadata.GetOrderedMetadata<String>().ToList();
        CollectionAssert.Contains(stringMetadata, "CustomEndpointMetadata");
        CollectionAssert.Contains(stringMetadata, "SecondConvention");
    }

    [TestMethod]
    public async Task MapPluginEndpoints_RunsFinallyConventionsAfterAllStandardConventions()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BasicEndpointsPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureConventions: conventions =>
            {
                conventions.Add(builder => builder.Metadata.Add("Conv:First"));
                conventions.Finally(builder => builder.Metadata.Add("Conv:Last"));
                conventions.Add(builder => builder.Metadata.Add("Conv:Second"));
                conventions.Finally(builder => builder.Metadata.Add("Conv:VeryLast"));
            });

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
            List<String> ordered = routeEndpoint.Metadata
                .GetOrderedMetadata<String>()
                .Where(m => m.StartsWith("Conv:", StringComparison.Ordinal))
                .ToList();

            CollectionAssert.AreEqual(
                new[] { "Conv:First", "Conv:Second", "Conv:Last", "Conv:VeryLast" },
                ordered);
        }
    }

    [TestMethod]
    public async Task MapPluginEndpoints_ConventionReceivesHostApplicationServicesAndCanWrapRequestDelegate()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BasicEndpointsPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        Boolean sawHostRecorder = false;

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureConventions: conventions => conventions.Add(builder =>
            {
                sawHostRecorder = ReferenceEquals(builder.ApplicationServices.GetService<TestEventRecorder>(), recorder);

                if (builder.RequestDelegate is RequestDelegate next)
                {
                    builder.RequestDelegate = async httpContext =>
                    {
                        httpContext.Response.Headers["X-Plugin-Convention"] = "applied";
                        await next(httpContext);
                    };
                }
            }));

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assert.IsTrue(sawHostRecorder, "EndpointBuilder.ApplicationServices should resolve host services.");

            RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();

            await using AsyncServiceScope hostRequestScope = app.Services.CreateAsyncScope();
            DefaultHttpContext httpContext = new()
            {
                RequestServices = hostRequestScope.ServiceProvider,
            };
            httpContext.Request.Method = HttpMethods.Get;
            httpContext.Request.Path = "/plugin/hello";
            httpContext.Response.Body = new MemoryStream();
            httpContext.SetEndpoint(routeEndpoint);

            await routeEndpoint.RequestDelegate!(httpContext);

            httpContext.Response.Body.Position = 0;
            using StreamReader reader = new(httpContext.Response.Body, Encoding.UTF8);
            String body = await reader.ReadToEndAsync();

            Assert.AreEqual(200, httpContext.Response.StatusCode);
            Assert.AreEqual("applied", httpContext.Response.Headers["X-Plugin-Convention"].ToString());
            Assert.AreEqual("HelloFromPlugin:v1", body);
        }
    }

    [TestMethod]
    public async Task MapPluginEndpoints_InsideMapGroup_CombinesGroupPrefixAndConventions()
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

        RouteGroupBuilder group = app.MapGroup("/plugins")
            .RequireAuthorization("GroupPolicy");
        group.MapPluginEndpoints<ITestPlugin>()
            .WithMetadata("PluginSpecificMetadata");

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        RouteEndpoint groupedEndpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(ds => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/plugins/plugin/hello");

        Assert.AreEqual("GroupPolicy", groupedEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);
        List<String> stringMetadata = groupedEndpoint.Metadata.GetOrderedMetadata<String>().ToList();
        CollectionAssert.Contains(stringMetadata, "CustomEndpointMetadata");
        CollectionAssert.Contains(stringMetadata, "PluginSpecificMetadata");

        (Int32 status, String body) = await InvokeEndpointAsync(app.Services, groupedEndpoint, "/plugins/plugin/hello");
        Assert.AreEqual(200, status);
        Assert.AreEqual("HelloFromPlugin:v1", body);
    }

    [TestMethod]
    public async Task MapPluginEndpoints_AndConventionBuilder_ThrowOnNullArguments()
    {
        IEndpointRouteBuilder? nullRouteBuilder = null;
        Assert.ThrowsExactly<ArgumentNullException>(() => nullRouteBuilder!.MapPluginEndpoints<ITestPlugin>());

        TestEventRecorder recorder = new();
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(recorder);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>();

        await using WebApplication app = builder.Build();
        PluginEndpointConventionBuilder conventionBuilder = app.MapPluginEndpoints<ITestPlugin>();

        Assert.ThrowsExactly<ArgumentNullException>(() => conventionBuilder.Add(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => conventionBuilder.Finally(null!));
    }

    [TestMethod]
    public async Task PluginEndpointDataSource_DisposeIsIdempotentAndIgnoresSubsequentConventionsAndLifecycleEvents()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BasicEndpointsPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        PluginEndpointConventionBuilder? capturedBuilder = null;
        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureConventions: builder => capturedBuilder = builder);

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
            Assert.AreEqual(1, dataSource.Endpoints.Count);

            ((IDisposable)dataSource).Dispose();
            ((IDisposable)dataSource).Dispose(); // idempotent

            Assert.AreEqual(0, dataSource.Endpoints.Count);

            // Adding conventions after dispose must not throw ObjectDisposedException
            capturedBuilder!.Add(endpointBuilder => endpointBuilder.Metadata.Add("AfterDispose"));
        }
    }

    private const String SlowEndpointPluginSource = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class SlowPlugin : ITestPlugin
        {
            public string Name => "Slow";
        }

        public sealed class SlowEndpointsStartup(TaskCompletionSource<Boolean>[] signals)
        {
            public void MapEndpoints(IEndpointRouteBuilder endpoints)
            {
                endpoints.MapGet("/plugin/slow", async () =>
                {
                    signals[0].TrySetResult(true);
                    await signals[1].Task;
                    return "Completed";
                });
            }
        }
        """;

    private static TaskCompletionSource<Boolean>[] CreateSlowEndpointSignals() =>
    [
        new(TaskCreationOptions.RunContinuationsAsynchronously),
        new(TaskCreationOptions.RunContinuationsAsynchronously),
    ];

    [TestMethod]
    public async Task UnloadAsync_DrainsInFlightRequestAndReturns503ForLateRequest()
    {
        TaskCompletionSource<Boolean>[] signals = CreateSlowEndpointSignals();

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(SlowEndpointPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureServices: services => services.AddSingleton(signals),
            configureLoader: options => options.ForwardHostService<TaskCompletionSource<Boolean>[]>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();

            // Start an in-flight request and wait until it is inside the endpoint handler
            Task<(Int32 StatusCode, String Body)> inFlightRequest =
                InvokeEndpointAsync(app.Services, routeEndpoint, "/plugin/slow");
            await signals[0].Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Start unloading while the request is still executing
            Task unloadTask = loader.UnloadAsync(id);

            // Give UnloadAsync a moment to unregister and begin draining
            await Task.Delay(50);
            Assert.IsFalse(unloadTask.IsCompleted, "UnloadAsync must wait for the in-flight request to finish.");
            Assert.AreEqual(0, dataSource.Endpoints.Count, "Endpoints should already be unregistered while draining.");

            // A late request that already held the matched Endpoint receives 503 instead of crashing
            (Int32 lateStatus, _) = await InvokeEndpointAsync(app.Services, routeEndpoint, "/plugin/slow");
            Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, lateStatus);

            // Release the in-flight request and verify both finish cleanly
            signals[1].TrySetResult(true);
            (Int32 status, String body) = await inFlightRequest.WaitAsync(TimeSpan.FromSeconds(5));
            await unloadTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(StatusCodes.Status200OK, status);
            Assert.AreEqual("Completed", body);
        }
    }

    [TestMethod]
    public async Task UnloadAsync_HonorsConfiguredUnloadDrainTimeout()
    {
        TaskCompletionSource<Boolean>[] signals = CreateSlowEndpointSignals();

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(SlowEndpointPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureServices: services => services.AddSingleton(signals),
            configureLoader: options => options.ForwardHostService<TaskCompletionSource<Boolean>[]>(),
            configureEndpoints: options => options.UnloadDrainTimeout = TimeSpan.FromMilliseconds(50));

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint routeEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
            Task<(Int32 StatusCode, String Body)> inFlightRequest =
                InvokeEndpointAsync(app.Services, routeEndpoint, "/plugin/slow");
            await signals[0].Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Unload must return after the configured 50ms drain timeout even though the request is still blocked
            await loader.UnloadAsync(id).WaitAsync(TimeSpan.FromSeconds(2));

            signals[1].TrySetResult(true);
            await inFlightRequest.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public void UnloadDrainTimeout_RejectsInvalidNegativeValue()
    {
        TestEventRecorder recorder = new();
        using WebApplication app = CreateWebApp(
            recorder,
            configureEndpoints: options =>
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                    options.UnloadDrainTimeout = TimeSpan.FromSeconds(-1));

                options.UnloadDrainTimeout = Timeout.InfiniteTimeSpan;
                Assert.AreEqual(Timeout.InfiniteTimeSpan, options.UnloadDrainTimeout);
            }).App;
    }

    [TestMethod]
    public async Task RemapLoadedPlugins_ReusesRequestGateSoInFlightRequestStillDrainsOnUnload()
    {
        TaskCompletionSource<Boolean>[] signals = CreateSlowEndpointSignals();

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(SlowEndpointPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateWebApp(
            recorder,
            configureServices: services => services.AddSingleton(signals),
            configureLoader: options => options.ForwardHostService<TaskCompletionSource<Boolean>[]>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint originalEndpoint = (RouteEndpoint)dataSource.Endpoints.Single();
            Task<(Int32 StatusCode, String Body)> inFlightRequest =
                InvokeEndpointAsync(app.Services, originalEndpoint, "/plugin/slow");
            await signals[0].Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Remap the plugin while a request is executing on the original endpoint snapshot
            dataSource.GetType()
                .GetMethod("RemapLoadedPlugins", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(dataSource, null);

            Task unloadTask = loader.UnloadAsync(id);
            await Task.Delay(50);
            Assert.IsFalse(unloadTask.IsCompleted,
                "UnloadAsync must still wait for an in-flight request that began before RemapLoadedPlugins.");

            signals[1].TrySetResult(true);
            (Int32 status, String body) = await inFlightRequest.WaitAsync(TimeSpan.FromSeconds(5));
            await unloadTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(StatusCodes.Status200OK, status);
            Assert.AreEqual("Completed", body);
        }
    }

    [TestMethod]
    public void MapPluginEndpoints_WithoutAddPluginEndpoints_ThrowsHelpfulInvalidOperationException()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);

        using WebApplication app = builder.Build();
        InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            app.MapPluginEndpoints<ITestPlugin>());

        StringAssert.Contains(exception.Message, "AddPluginEndpoints<ITestPlugin>()");
    }

    [TestMethod]
    public async Task MapPluginEndpoints_CalledOnTwoGroups_KeepsConventionsIsolated()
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
        RouteGroupBuilder groupA = app.MapGroup("/group-a");
        groupA.MapPluginEndpoints<ITestPlugin>().WithMetadata("GroupAOnly");

        RouteGroupBuilder groupB = app.MapGroup("/group-b");
        groupB.MapPluginEndpoints<ITestPlugin>().WithMetadata("GroupBOnly");

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        RouteEndpoint[] endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(ds => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(ep => ep.RoutePattern.RawText?.Contains("/plugin/hello", StringComparison.Ordinal) == true)
            .ToArray();

        Assert.AreEqual(2, endpoints.Length);

        RouteEndpoint endpointA = endpoints.Single(ep => ep.RoutePattern.RawText == "/group-a/plugin/hello");
        RouteEndpoint endpointB = endpoints.Single(ep => ep.RoutePattern.RawText == "/group-b/plugin/hello");

        CollectionAssert.Contains(endpointA.Metadata.OfType<String>().ToList(), "GroupAOnly");
        CollectionAssert.DoesNotContain(endpointA.Metadata.OfType<String>().ToList(), "GroupBOnly");

        CollectionAssert.Contains(endpointB.Metadata.OfType<String>().ToList(), "GroupBOnly");
        CollectionAssert.DoesNotContain(endpointB.Metadata.OfType<String>().ToList(), "GroupAOnly");
    }

    [TestMethod]
    public async Task MapPluginEndpoints_MultipleCalls_DisposesAllDataSourcesOnHostShutdown()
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

        EndpointDataSource[] dataSources;
        WebApplication app = builder.Build();
        Int32 beforeCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        app.MapGroup("/v1").MapPluginEndpoints<ITestPlugin>();
        app.MapGroup("/v2").MapPluginEndpoints<ITestPlugin>();
        dataSources = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeCount).ToArray();

        Assert.AreEqual(2, dataSources.Length);

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        foreach (EndpointDataSource dataSource in dataSources)
        {
            Assert.AreEqual(1, dataSource.Endpoints.Count);
        }

        await app.DisposeAsync();

        // Both per-call data sources should have been disposed by PluginEndpointLifetimeTracker on shutdown
        foreach (EndpointDataSource dataSource in dataSources)
        {
            Assert.AreEqual(0, dataSource.Endpoints.Count);
        }
    }

    [TestMethod]
    public async Task AddPluginEndpoints_RepeatedCalls_ComposeOptions()
    {
        Boolean firstCalled = false;
        Boolean secondCalled = false;

        TestEventRecorder recorder = new();
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(recorder);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>(options =>
        {
            firstCalled = true;
            options.UnloadDrainTimeout = TimeSpan.FromSeconds(7);
        });
        builder.Services.AddPluginEndpoints<ITestPlugin>(options =>
        {
            secondCalled = true;
            options.EndpointRegistrationStrategy = new CustomEndpointStrategy();
        });

        await using WebApplication app = builder.Build();
        app.MapPluginEndpoints<ITestPlugin>();

        Assert.IsTrue(firstCalled);
        Assert.IsTrue(secondCalled);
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

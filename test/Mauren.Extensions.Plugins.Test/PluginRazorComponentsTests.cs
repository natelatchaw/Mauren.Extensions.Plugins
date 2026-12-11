using Mauren.Extensions.Plugins.Endpoints;
using Mauren.Extensions.Plugins.Test.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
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
        Action<IServiceCollection>? configureServices = null,
        Action<PluginEndpointConventionBuilder>? configureConventions = null,
        Action<PluginLoaderOptions>? configureLoader = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddScoped(_ => new HostOnlyService("host-blazor-svc"));
        configureServices?.Invoke(builder.Services);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration, configureLoader);
        builder.Services.AddPluginEndpoints<ITestPlugin>(options =>
        {
            options.AddRazorComponents<TestRouterApp>(configureRazor);
        });

        WebApplication app = builder.Build();
        app.MapRazorComponents<TestRouterApp>();

        Int32 beforeCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        PluginEndpointConventionBuilder conventionBuilder = app.MapPluginEndpoints<ITestPlugin>();
        configureConventions?.Invoke(conventionBuilder);
        EndpointDataSource pluginDataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeCount).Single();

        return (app, pluginDataSource);
    }

    private static async Task<(Int32 StatusCode, String Html)> RenderEndpointAsync(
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
            CollectionAssert.DoesNotContain(routePatterns, "/host-widget-page");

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
    public async Task MapPluginEndpoints_ConventionsApplyToBothMinimalApiAndRazorComponentEndpoints()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp(
            configureConventions: conventions => conventions
                .RequireAuthorization("AllPluginsPolicy")
                .DisableAntiforgery());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            List<RouteEndpoint> endpoints = dataSource.Endpoints.OfType<RouteEndpoint>().ToList();
            RouteEndpoint apiEndpoint = endpoints.Single(e => e.RoutePattern.RawText == "/plugin/api/ping");
            RouteEndpoint pageEndpoint = endpoints.Single(e => e.RoutePattern.RawText == "/plugin/page");

            Assert.AreEqual("AllPluginsPolicy", apiEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);
            Assert.AreEqual("AllPluginsPolicy", pageEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);

            IAntiforgeryMetadata? pageAntiforgery = pageEndpoint.Metadata.GetMetadata<IAntiforgeryMetadata>();
            Assert.IsNotNull(pageAntiforgery);
            Assert.IsFalse(pageAntiforgery.RequiresValidation, "DisableAntiforgery convention should override Razor component antiforgery metadata.");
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

            (Int32 statusCode, String html) = await RenderEndpointAsync(app.Services, pageEndpoint, "/plugin/page");

            Assert.AreEqual(200, statusCode);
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
                services.AddPluginLoader<ISecondaryTestPlugin>(new ConfigurationBuilder().Build());
                services.AddPluginEndpoints<ISecondaryTestPlugin>(o => o.AddRazorComponents<TestRouterApp>());
            });

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint pageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/plugin/page");

            await RenderEndpointAsync(app.Services, pageEndpoint, "/plugin/page");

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

    [TestMethod]
    public async Task PluginComponentAssemblies_TracksLoadReloadUnloadAndIgnoresNonRoutablePlugins()
    {
        const String nonRoutablePluginSource = """
            using Microsoft.AspNetCore.Components;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class WidgetOnlyPlugin : ITestPlugin
            {
                public string Name => "WidgetOnly";
            }

            public sealed class NonRoutableOnlyWidget : ComponentBase
            {
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin routableCompiled = workspace.CompilePlugin(RazorComponentPluginSource, assemblyName: "RoutablePluginAsm");
        CompiledPlugin nonRoutableCompiled = workspace.CompilePlugin(nonRoutablePluginSource, assemblyName: "WidgetOnlyPluginAsm");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = CreateBlazorWebApp();

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IPluginComponentAssemblies componentAssemblies = app.Services.GetRequiredService<IPluginComponentAssemblies>();

            Int32 changeCount = 0;
            componentAssemblies.Changed += () => changeCount++;

            Assert.AreEqual(0, componentAssemblies.Assemblies.Count);

            // Load routable plugin -> snapshot updates & Changed fires
            IFileInfo routableFile = fileProvider.GetFileInfo(routableCompiled.RelativePath);
            String routableId = await loader.LoadAsync(routableFile);

            Assert.AreEqual(1, changeCount);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
            Assembly firstAssembly = componentAssemblies.Assemblies.Single();
            Assert.AreEqual("RoutablePluginAsm", firstAssembly.GetName().Name);

            // Load non-routable plugin -> snapshot unchanged & Changed does NOT fire
            await loader.LoadAsync(fileProvider.GetFileInfo(nonRoutableCompiled.RelativePath));
            Assert.AreEqual(1, changeCount);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);

            // Reload routable plugin -> snapshot swaps to the newly loaded Assembly instance
            // (reload triggers OnUnloadingAsync for the previous context followed by OnLoadedAsync for the replacement)
            await loader.LoadAsync(routableFile);
            Assert.AreEqual(3, changeCount);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
            Assembly reloadedAssembly = componentAssemblies.Assemblies.Single();
            Assert.AreNotSame(firstAssembly, reloadedAssembly);

            // Unload routable plugin -> snapshot empties & Changed fires
            await loader.UnloadAsync(routableId);
            Assert.AreEqual(4, changeCount);
            Assert.AreEqual(0, componentAssemblies.Assemblies.Count);
        }
    }

    [TestMethod]
    public async Task PluginComponentAssemblies_PicksUpPluginsLoadedBeforeResolution()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource, assemblyName: "PreLoadedRazorPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>(options => options.AddRazorComponents<TestRouterApp>());

        await using WebApplication app = builder.Build();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        // Load BEFORE IPluginComponentAssemblies or MapPluginEndpoints is resolved
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        IPluginComponentAssemblies componentAssemblies = app.Services.GetRequiredService<IPluginComponentAssemblies>();
        Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
        Assert.AreEqual("PreLoadedRazorPlugin", componentAssemblies.Assemblies.Single().GetName().Name);
    }

    [TestMethod]
    public async Task PluginComponentAssemblies_AggregatesAcrossMultipleContractsAndIsolatesThrowingSubscribers()
    {
        const String secondaryRoutableSource = """
            using Microsoft.AspNetCore.Components;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class SecondaryBlazorPlugin : ISecondaryTestPlugin
            {
                public string Tag => "Secondary";
            }

            [Route("/secondary/page")]
            public sealed class SecondaryRoutablePage : ComponentBase
            {
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin primaryCompiled = workspace.CompilePlugin(RazorComponentPluginSource, assemblyName: "PrimaryContractAsm");
        CompiledPlugin secondaryCompiled = workspace.CompilePlugin(secondaryRoutableSource, assemblyName: "SecondaryContractAsm");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = CreateBlazorWebApp(
            configureServices: services =>
            {
                services.AddPluginLoader<ISecondaryTestPlugin>(new ConfigurationBuilder().Build());
                services.AddPluginEndpoints<ISecondaryTestPlugin>(options => options.AddRazorComponents<TestRouterApp>());
            });

        await using (app)
        {
            IPluginComponentAssemblies componentAssemblies = app.Services.GetRequiredService<IPluginComponentAssemblies>();

            Int32 healthyNotifications = 0;
            // Register a throwing subscriber before the healthy one (simulates a disposed Blazor circuit)
            componentAssemblies.Changed += () => throw new ObjectDisposedException("SimulatedDisposedCircuit");
            componentAssemblies.Changed += () => healthyNotifications++;

            IPluginLoader<ITestPlugin> primaryLoader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IPluginLoader<ISecondaryTestPlugin> secondaryLoader = app.Services.GetRequiredService<IPluginLoader<ISecondaryTestPlugin>>();

            await primaryLoader.LoadAsync(fileProvider.GetFileInfo(primaryCompiled.RelativePath));
            String secondaryId = await secondaryLoader.LoadAsync(fileProvider.GetFileInfo(secondaryCompiled.RelativePath));

            Assert.AreEqual(2, healthyNotifications, "Throwing subscriber must not block subsequent subscribers.");
            List<String?> names = componentAssemblies.Assemblies.Select(a => a.GetName().Name).ToList();
            CollectionAssert.Contains(names, "PrimaryContractAsm");
            CollectionAssert.Contains(names, "SecondaryContractAsm");

            await secondaryLoader.UnloadAsync(secondaryId);

            Assert.AreEqual(3, healthyNotifications);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
            Assert.AreEqual("PrimaryContractAsm", componentAssemblies.Assemblies.Single().GetName().Name);
        }
    }

    [TestMethod]
    public async Task ComponentPropertyActivator_WithoutAmbientHttpRequest_ResolvesPluginAndHostServicesPerScopeAndDisposesWithScope()
    {
        const String interactiveCircuitPluginSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class CircuitPlugin : ITestPlugin
            {
                public string Name => "CircuitPlugin";
            }

            public sealed class PluginCircuitState(TestEventRecorder recorder) : IAsyncDisposable
            {
                public int InstanceId { get; } = recorder.NextCounter();

                public ValueTask DisposeAsync()
                {
                    recorder.Record($"Disposed:{InstanceId}");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginCircuitState>();
                    services.AddKeyedSingleton<string>("circuit-key", "CircuitKeyedValue");
                }
            }

            [Route("/circuit/page")]
            public sealed class InteractivePluginPage : ComponentBase
            {
                [Inject]
                public PluginCircuitState State { get; set; } = default!;

                [Inject(Key = "circuit-key")]
                public string KeyedBanner { get; set; } = default!;

                [Inject]
                public HostOnlyService HostService { get; set; } = default!;

                public string Describe() => $"{State.InstanceId}|{KeyedBanner}|{HostService.Value}";
            }

            public sealed class InteractiveChildWidget : ComponentBase
            {
                [Inject]
                public PluginCircuitState State { get; set; } = default!;

                public int StateId => State.InstanceId;
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(interactiveCircuitPluginSource, assemblyName: "InteractiveCircuitPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = CreateBlazorWebApp(
            configureServices: services => services.AddSingleton(recorder),
            configureLoader: options => options.ForwardHostService<TestEventRecorder>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            IPluginContext<ITestPlugin> pluginContext = loader.Plugins.Single();
            Assembly pluginAssembly = pluginContext.Context.Assemblies.Single(a => a.GetName().Name == "InteractiveCircuitPlugin");
            Type pageType = pluginAssembly.GetType("InteractivePluginPage", throwOnError: true)!;
            Type widgetType = pluginAssembly.GetType("InteractiveChildWidget", throwOnError: true)!;

            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();

            // Simulate two independent Blazor Interactive Server circuits (no ambient HTTP plugin request)
            AsyncServiceScope circuitScope1 = app.Services.CreateAsyncScope();
            AsyncServiceScope circuitScope2 = app.Services.CreateAsyncScope();

            Int32 circuit1StateId;
            Int32 circuit2StateId;

            try
            {
                IComponent page1 = (IComponent)Activator.CreateInstance(pageType)!;
                IComponent widget1 = (IComponent)Activator.CreateInstance(widgetType)!;
                activator.GetActivator(pageType)(circuitScope1.ServiceProvider, page1);
                activator.GetActivator(widgetType)(circuitScope1.ServiceProvider, widget1);

                String page1Summary = (String)pageType.GetMethod("Describe")!.Invoke(page1, null)!;
                Int32 widget1StateId = (Int32)widgetType.GetProperty("StateId")!.GetValue(widget1)!;
                circuit1StateId = widget1StateId;

                Assert.AreEqual($"{circuit1StateId}|CircuitKeyedValue|host-blazor-svc", page1Summary);

                // Second circuit gets its own isolated plugin scope
                IComponent page2 = (IComponent)Activator.CreateInstance(pageType)!;
                activator.GetActivator(pageType)(circuitScope2.ServiceProvider, page2);

                String page2Summary = (String)pageType.GetMethod("Describe")!.Invoke(page2, null)!;
                circuit2StateId = Int32.Parse(page2Summary.Split('|')[0]);
                Assert.AreNotEqual(circuit1StateId, circuit2StateId);
                Assert.AreEqual($"{circuit2StateId}|CircuitKeyedValue|host-blazor-svc", page2Summary);

                // Disposing circuit 1 disposes only circuit 1's plugin scope
                await circuitScope1.DisposeAsync();
                CollectionAssert.Contains(recorder.Events.ToList(), $"Disposed:{circuit1StateId}");
                CollectionAssert.DoesNotContain(recorder.Events.ToList(), $"Disposed:{circuit2StateId}");
            }
            finally
            {
                await circuitScope1.DisposeAsync();
                await circuitScope2.DisposeAsync();
            }

            CollectionAssert.Contains(recorder.Events.ToList(), $"Disposed:{circuit2StateId}");
        }
    }

    [TestMethod]
    public async Task PluginComponentScopeCache_UnloadingPluginWhileCircuitOpen_EvictsAndDisposesOnlyUnloadedPluginScopeOnce()
    {
        const String evictablePluginASource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class EvictablePluginA : ITestPlugin
            {
                public string Name => "EvictablePluginA";
            }

            public sealed class PluginAScopedState(TestEventRecorder recorder) : IAsyncDisposable
            {
                public ValueTask DisposeAsync()
                {
                    recorder.Record("PluginAScopeDisposed");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginAScopedState>();
                }
            }

            public sealed class PluginAWidget : ComponentBase
            {
                [Inject]
                public PluginAScopedState State { get; set; } = default!;
            }
            """;

        const String evictablePluginBSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class EvictablePluginB : ITestPlugin
            {
                public string Name => "EvictablePluginB";
            }

            public sealed class PluginBScopedState(TestEventRecorder recorder) : IAsyncDisposable
            {
                public ValueTask DisposeAsync()
                {
                    recorder.Record("PluginBScopeDisposed");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginBScopedState>();
                }
            }

            public sealed class PluginBWidget : ComponentBase
            {
                [Inject]
                public PluginBScopedState State { get; set; } = default!;
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiledA = workspace.CompilePlugin(evictablePluginASource, subdirectory: "EvictA", assemblyName: "EvictPluginA");
        CompiledPlugin compiledB = workspace.CompilePlugin(evictablePluginBSource, subdirectory: "EvictB", assemblyName: "EvictPluginB");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = CreateBlazorWebApp(
            configureServices: services => services.AddSingleton(recorder),
            configureLoader: options => options.ForwardHostService<TestEventRecorder>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String idA = await loader.LoadAsync(fileProvider.GetFileInfo(compiledA.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledB.RelativePath));

            Assembly assemblyA = loader.Plugins.SelectMany(p => p.Context.Assemblies).Single(a => a.GetName().Name == "EvictPluginA");
            Assembly assemblyB = loader.Plugins.SelectMany(p => p.Context.Assemblies).Single(a => a.GetName().Name == "EvictPluginB");
            Type widgetAType = assemblyA.GetType("PluginAWidget", throwOnError: true)!;
            Type widgetBType = assemblyB.GetType("PluginBWidget", throwOnError: true)!;

            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();

            // Keep a Blazor circuit scope open across a plugin unload
            await using (AsyncServiceScope circuitScope = app.Services.CreateAsyncScope())
            {
                IComponent widgetA = (IComponent)Activator.CreateInstance(widgetAType)!;
                IComponent widgetB = (IComponent)Activator.CreateInstance(widgetBType)!;
                activator.GetActivator(widgetAType)(circuitScope.ServiceProvider, widgetA);
                activator.GetActivator(widgetBType)(circuitScope.ServiceProvider, widgetB);

                Assert.AreEqual(0, recorder.Events.Count);

                // Unload Plugin A while the circuit is still open -> Plugin A's scope must be evicted immediately
                await loader.UnloadAsync(idA);

                Assert.AreEqual(1, recorder.Events.Count(e => e == "PluginAScopeDisposed"),
                    "Expected Plugin A's cached circuit scope to be proactively disposed during UnloadAsync.");
                Assert.AreEqual(0, recorder.Events.Count(e => e == "PluginBScopeDisposed"),
                    "Unloading Plugin A must NOT evict Plugin B's cached circuit scope.");
            }

            // Closing the circuit disposes Plugin B's scope and must NOT double-dispose Plugin A's already-evicted scope
            Assert.AreEqual(1, recorder.Events.Count(e => e == "PluginAScopeDisposed"));
            Assert.AreEqual(1, recorder.Events.Count(e => e == "PluginBScopeDisposed"));
        }
    }

    [TestMethod]
    public async Task HostPage_RenderingNonRoutablePluginWidget_ResolvesPluginServicesAndDisposesScope()
    {
        const String widgetPluginSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class WidgetPlugin : ITestPlugin
            {
                public string Name => "WidgetPlugin";
            }

            public sealed class WidgetService(TestEventRecorder recorder) : IAsyncDisposable
            {
                public string Text => "FromPluginWidgetService";

                public ValueTask DisposeAsync()
                {
                    recorder.Record("WidgetScopeDisposed");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<WidgetService>();
                }
            }

            // Intentionally has NO [Route] attribute
            public sealed class DashboardWidget : ComponentBase
            {
                [Inject]
                private WidgetService WidgetSvc { get; set; } = default!;

                [Inject]
                private HostOnlyService HostSvc { get; set; } = default!;

                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenElement(0, "span");
                    builder.AddContent(1, $"{WidgetSvc.Text}|{HostSvc.Value}");
                    builder.CloseElement();
                }
            }
            """;

        TestEventRecorder recorder = new();
        PluginWidgetHolder holder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(widgetPluginSource, assemblyName: "HostRenderedWidgetPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = CreateBlazorWebApp(
            configureServices: services =>
            {
                services.AddSingleton(recorder);
                services.AddSingleton(holder);
            },
            configureLoader: options => options.ForwardHostService<TestEventRecorder>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assembly pluginAssembly = loader.Plugins.Single().Context.Assemblies
                .Single(a => a.GetName().Name == "HostRenderedWidgetPlugin");
            holder.WidgetType = pluginAssembly.GetType("DashboardWidget", throwOnError: true)!;

            // Locate the HOST's own /host-widget-page endpoint (not wrapped by PluginEndpointRouteBuilder)
            RouteEndpoint hostEndpoint = ((IEndpointRouteBuilder)app).DataSources
                .SelectMany(ds => ds.Endpoints)
                .OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/host-widget-page");

            (Int32 statusCode, String html) = await RenderEndpointAsync(app.Services, hostEndpoint, "/host-widget-page");

            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "host-widget-host");
            StringAssert.Contains(html, "FromPluginWidgetService|host-blazor-svc");
            CollectionAssert.Contains(recorder.Events.ToList(), "WidgetScopeDisposed");
        }
    }

    [TestMethod]
    public async Task CrossPluginChildComponent_RenderedInsideAnotherPluginPage_ResolvesEachPluginsOwnServices()
    {
        const String pluginASource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class PluginA : ITestPlugin
            {
                public string Name => "PluginA";
            }

            public sealed class PluginAService
            {
                public string Label => "ServiceFromPluginA";
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginAService>();
                }
            }

            [Route("/plugin-a/composite")]
            public sealed class PluginAPage : ComponentBase
            {
                [Inject]
                private PluginAService ServiceA { get; set; } = default!;

                [Inject]
                private PluginWidgetHolder Holder { get; set; } = default!;

                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenElement(0, "div");
                    builder.AddContent(1, ServiceA.Label);
                    if (Holder.WidgetType is not null)
                    {
                        builder.OpenComponent(2, Holder.WidgetType);
                        builder.CloseComponent();
                    }
                    builder.CloseElement();
                }
            }
            """;

        const String pluginBSource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class PluginB : ITestPlugin
            {
                public string Name => "PluginB";
            }

            public sealed class PluginBService
            {
                public string Label => "ServiceFromPluginB";
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginBService>();
                }
            }

            public sealed class PluginBWidget : ComponentBase
            {
                [Inject]
                private PluginBService ServiceB { get; set; } = default!;

                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenElement(0, "em");
                    builder.AddContent(1, ServiceB.Label);
                    builder.CloseElement();
                }
            }
            """;

        PluginWidgetHolder holder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiledA = workspace.CompilePlugin(pluginASource, assemblyName: "CrossPluginA");
        CompiledPlugin compiledB = workspace.CompilePlugin(pluginBSource, assemblyName: "CrossPluginB");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp(
            configureServices: services => services.AddSingleton(holder));

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledA.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledB.RelativePath));

            Assembly pluginBAssembly = loader.Plugins
                .SelectMany(p => p.Context.Assemblies)
                .Single(a => a.GetName().Name == "CrossPluginB");
            holder.WidgetType = pluginBAssembly.GetType("PluginBWidget", throwOnError: true)!;

            RouteEndpoint pluginAPageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == "/plugin-a/composite");

            (Int32 statusCode, String html) = await RenderEndpointAsync(app.Services, pluginAPageEndpoint, "/plugin-a/composite");

            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "ServiceFromPluginA");
            StringAssert.Contains(html, "ServiceFromPluginB");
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

using Mauren.Extensions.Plugins.AspNetCore;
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
using Mauren.Extensions.Plugins.Tests.Infrastructure;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginRazorComponentsTests
{
    private const String RazorComponentPluginSource = """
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

    private static (WebApplication App, EndpointDataSource RazorDataSource) CreateBlazorWebApp(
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
    public async Task MapPluginRazorComponents_DiscoversOnlyPublicConcreteRoutableComponentsDoesNotDuplicateHostPagesAndCoexistsWithMinimalApis()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddScoped((IServiceProvider _) => new HostOnlyService("host-blazor-svc"));
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>();
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapRazorComponents<TestRouterApp>();

        Int32 beforeApiCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        app.MapPluginEndpoints<ITestPlugin>();
        EndpointDataSource apiDataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeApiCount).Single();

        Int32 beforeRazorCount = ((IEndpointRouteBuilder)app).DataSources.Count;
        app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>(
            (RazorComponentsEndpointConventionBuilder convention) => convention.WithMetadata("PluginRazorConventionApplied"));
        EndpointDataSource razorDataSource = ((IEndpointRouteBuilder)app).DataSources.Skip(beforeRazorCount).Single();

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        List<RouteEndpoint> apiEndpoints = apiDataSource.Endpoints.OfType<RouteEndpoint>().ToList();
        List<RouteEndpoint> razorEndpoints = razorDataSource.Endpoints.OfType<RouteEndpoint>().ToList();
        List<String?> apiPatterns = apiEndpoints.Select((RouteEndpoint e) => e.RoutePattern.RawText).ToList();
        List<String?> razorPatterns = razorEndpoints.Select((RouteEndpoint e) => e.RoutePattern.RawText).ToList();

        // Minimal APIs and Razor components are cleanly separated into their respective data sources
        CollectionAssert.Contains(apiPatterns, "/plugin/api/ping");
        CollectionAssert.DoesNotContain(apiPatterns, "/plugin/page");

        CollectionAssert.Contains(razorPatterns, "/plugin/page");
        CollectionAssert.DoesNotContain(razorPatterns, "/plugin/api/ping");

        // Host-owned pages must NOT be duplicated in plugin data source
        CollectionAssert.DoesNotContain(razorPatterns, "/host-only-page");
        CollectionAssert.DoesNotContain(razorPatterns, "/host-widget-page");

        // Internal, abstract, and non-routable components must NOT be mapped
        CollectionAssert.DoesNotContain(razorPatterns, "/plugin/internal-page");
        CollectionAssert.DoesNotContain(razorPatterns, "/plugin/abstract-page");

        // Convention callback was applied to plugin Razor component endpoint
        RouteEndpoint pageEndpoint = razorEndpoints.Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/page");
        Assert.AreEqual("PluginRazorConventionApplied", pageEndpoint.Metadata.GetMetadata<String>());
        Assert.IsNotNull(pageEndpoint.Metadata.GetMetadata<ComponentTypeMetadata>());
        Assert.AreEqual("PluginRoutablePage", pageEndpoint.Metadata.GetMetadata<ComponentTypeMetadata>()!.Type.Name);

        // Unloading removes both Razor component and Minimal API endpoints
        await loader.UnloadAsync(id);
        Assert.AreEqual(0, apiDataSource.Endpoints.Count);
        Assert.AreEqual(0, razorDataSource.Endpoints.Count);
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_ConventionsAndMapGroupApplyIndependentlyFromMinimalApiEndpoints()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddScoped((IServiceProvider _) => new HostOnlyService("host-blazor-svc"));
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>();
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapRazorComponents<TestRouterApp>();

        app.MapGroup("/api")
            .MapPluginEndpoints<ITestPlugin>()
            .RequireAuthorization("ApiPolicy");

        app.MapGroup("/ui")
            .MapPluginRazorComponents<ITestPlugin, TestRouterApp>()
            .RequireAuthorization("UiPolicy")
            .DisableAntiforgery();

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        List<RouteEndpoint> allEndpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany((EndpointDataSource ds) => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        RouteEndpoint apiEndpoint = allEndpoints.Single((RouteEndpoint e) => e.RoutePattern.RawText == "/api/plugin/api/ping");
        RouteEndpoint pageEndpoint = allEndpoints.Single((RouteEndpoint e) => e.RoutePattern.RawText == "/ui/plugin/page");

        Assert.AreEqual("ApiPolicy", apiEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);
        Assert.AreEqual("UiPolicy", pageEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);

        IAntiforgeryMetadata? pageAntiforgery = pageEndpoint.Metadata.GetMetadata<IAntiforgeryMetadata>();
        Assert.IsNotNull(pageAntiforgery);
        Assert.IsFalse(pageAntiforgery.RequiresValidation, "DisableAntiforgery convention should override Razor component antiforgery metadata.");
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_AddInteractiveServerRenderMode_AppliesForPostLoadedAndPreLoadedPlugins()
    {
        const String interactivePagePluginSource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.AspNetCore.Components.Web;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class InteractiveServerPlugin : ITestPlugin
            {
                public string Name => "InteractiveServerPlugin";
            }

            [Route("/plugin/interactive")]
            public sealed class InteractiveServerPage : ComponentBase
            {
                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenComponent<InteractiveCounterChild>(0);
                    builder.AddComponentRenderMode(RenderMode.InteractiveServer);
                    builder.CloseComponent();
                }
            }

            public sealed class InteractiveCounterChild : ComponentBase
            {
                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenElement(0, "p");
                    builder.AddContent(1, "InteractiveCounterReady");
                    builder.CloseElement();
                }
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(interactivePagePluginSource, assemblyName: "InteractiveServerPluginAsm");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        // Case 1: Plugin loaded AFTER MapPluginRazorComponents().AddInteractiveServerRenderMode()
        (WebApplication postLoadApp, EndpointDataSource postLoadDataSource) = CreateBlazorWebApp(
            configureConventions: (PluginRazorComponentsEndpointConventionBuilder conventions) => conventions
                .AddInteractiveServerRenderMode()
                .RequireAuthorization("InteractivePolicy"),
            enableInteractiveServer: true);

        await using (postLoadApp)
        {
            IPluginLoader<ITestPlugin> loader = postLoadApp.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint pageEndpoint = postLoadDataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/interactive");

            Assert.AreEqual("InteractivePolicy", pageEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);

            (Int32 statusCode, String html) = await RenderEndpointAsync(postLoadApp.Services, pageEndpoint, "/plugin/interactive");
            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "InteractiveCounterReady");
            StringAssert.Contains(html, "\"type\":\"server\"");
        }

        // Case 2: Plugin loaded BEFORE MapPluginRazorComponents() and BEFORE .AddInteractiveServerRenderMode()
        WebApplicationBuilder preLoadBuilder = WebApplication.CreateBuilder();
        preLoadBuilder.Services.AddRazorComponents().AddInteractiveServerComponents();
        preLoadBuilder.Services.AddPluginLoader<ITestPlugin>(preLoadBuilder.Configuration);
        preLoadBuilder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication preLoadApp = preLoadBuilder.Build();
        preLoadApp.MapRazorComponents<TestRouterApp>().AddInteractiveServerRenderMode();

        IPluginLoader<ITestPlugin> preLoader = preLoadApp.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await preLoader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Int32 beforeCount = ((IEndpointRouteBuilder)preLoadApp).DataSources.Count;
        preLoadApp.MapPluginRazorComponents<ITestPlugin, TestRouterApp>()
            .RequireAuthorization("PreLoadedPolicy")
            .AddInteractiveServerRenderMode();
        EndpointDataSource preLoadDataSource = ((IEndpointRouteBuilder)preLoadApp).DataSources.Skip(beforeCount).Single();

        RouteEndpoint preLoadedEndpoint = preLoadDataSource.Endpoints
            .OfType<RouteEndpoint>()
            .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/interactive");

        Assert.AreEqual("PreLoadedPolicy", preLoadedEndpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy);

        (Int32 preStatusCode, String preHtml) = await RenderEndpointAsync(preLoadApp.Services, preLoadedEndpoint, "/plugin/interactive");
        Assert.AreEqual(200, preStatusCode);
        StringAssert.Contains(preHtml, "InteractiveCounterReady");
        StringAssert.Contains(preHtml, "\"type\":\"server\"");
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_WithoutAddPluginRazorComponents_ThrowsInvalidOperationException()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginLoader<ISecondaryTestPlugin>(builder.Configuration);
        // Intentionally register Razor components ONLY for a different contract
        builder.Services.AddPluginRazorComponents<ISecondaryTestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapRazorComponents<TestRouterApp>();

        InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>());

        StringAssert.Contains(exception.Message, nameof(ITestPlugin));
        StringAssert.Contains(exception.Message, "AddPluginRazorComponents");
    }

    [TestMethod]
    public async Task AddPluginRazorComponents_AndMapPluginRazorComponents_ThrowOnNullArguments()
    {
        IServiceCollection? nullServices = null;
        IEndpointRouteBuilder? nullEndpoints = null;
        PluginRazorComponentsEndpointConventionBuilder? nullConventionBuilder = null;

        Assert.ThrowsExactly<ArgumentNullException>(() => nullServices!.AddPluginRazorComponents<ITestPlugin>());
        Assert.ThrowsExactly<ArgumentNullException>(() => nullEndpoints!.MapPluginRazorComponents<ITestPlugin, TestRouterApp>());
        Assert.ThrowsExactly<ArgumentNullException>(() => nullConventionBuilder!.AddInteractiveServerRenderMode());

        (WebApplication app, _) = CreateBlazorWebApp();
        await using (app)
        {
            PluginRazorComponentsEndpointConventionBuilder conventionBuilder =
                app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>();
            Assert.ThrowsExactly<ArgumentNullException>(() => conventionBuilder.Add(null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => conventionBuilder.Finally(null!));
        }
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_PluginComponentEndpoint_ExecutesWithCompositeHostAndPluginServices()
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
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/page");

            (Int32 statusCode, String html) = await RenderEndpointAsync(app.Services, pageEndpoint, "/plugin/page");

            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "host-shell");
            StringAssert.Contains(html, "PluginRazorHeadline|PluginKeyedBanner|host-blazor-svc");
        }
    }

    [TestMethod]
    public async Task AddPluginRazorComponents_DecoratesExistingHostComponentPropertyActivatorWithoutDoubleWrapping()
    {
        RecordingComponentPropertyActivator customActivator = new();

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp(
            configureServices: (IServiceCollection services) =>
            {
                services.AddSingleton<IComponentPropertyActivator>(customActivator);
                // Registering a second contract with AddPluginRazorComponents must not double-wrap
                services.AddPluginLoader<ISecondaryTestPlugin>(new ConfigurationBuilder().Build());
                services.AddPluginRazorComponents<ISecondaryTestPlugin>();
            });

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint pageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/page");

            await RenderEndpointAsync(app.Services, pageEndpoint, "/plugin/page");

            Assert.IsGreaterThan(0, customActivator.InvocationCount, "Expected decorated host IComponentPropertyActivator to be invoked.");
            Assert.IsTrue(customActivator.SawPluginService, "Expected decorated activator to receive the composite host/plugin service provider.");
        }
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_PluginWithoutRoutableComponents_MapsNoRazorEndpointsAndDoesNotFail()
    {
        const String nonRazorPluginSource = """
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        // Load BEFORE IPluginComponentAssemblies or MapPluginRazorComponents is resolved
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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            configureServices: (IServiceCollection services) =>
            {
                services.AddPluginLoader<ISecondaryTestPlugin>(new ConfigurationBuilder().Build());
                services.AddPluginRazorComponents<ISecondaryTestPlugin>();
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
            List<String?> names = componentAssemblies.Assemblies.Select((Assembly a) => a.GetName().Name).ToList();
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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            configureServices: (IServiceCollection services) => services.AddSingleton(recorder),
            configureLoader: (PluginLoaderOptions options) => options.ForwardHostService<TestEventRecorder>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            IPluginContext<ITestPlugin> pluginContext = loader.Plugins.Single();
            Assembly pluginAssembly = pluginContext.Context.Assemblies.Single((Assembly a) => a.GetName().Name == "InteractiveCircuitPlugin");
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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            configureServices: (IServiceCollection services) => services.AddSingleton(recorder),
            configureLoader: (PluginLoaderOptions options) => options.ForwardHostService<TestEventRecorder>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String idA = await loader.LoadAsync(fileProvider.GetFileInfo(compiledA.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledB.RelativePath));

            Assembly assemblyA = loader.Plugins.SelectMany((IPluginContext<ITestPlugin> p) => p.Context.Assemblies).Single((Assembly a) => a.GetName().Name == "EvictPluginA");
            Assembly assemblyB = loader.Plugins.SelectMany((IPluginContext<ITestPlugin> p) => p.Context.Assemblies).Single((Assembly a) => a.GetName().Name == "EvictPluginB");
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

                Assert.AreEqual(1, recorder.Events.Count((String e) => e == "PluginAScopeDisposed"),
                    "Expected Plugin A's cached circuit scope to be proactively disposed during UnloadAsync.");
                Assert.AreEqual(0, recorder.Events.Count((String e) => e == "PluginBScopeDisposed"),
                    "Unloading Plugin A must NOT evict Plugin B's cached circuit scope.");
            }

            // Closing the circuit disposes Plugin B's scope and must NOT double-dispose Plugin A's already-evicted scope
            Assert.AreEqual(1, recorder.Events.Count((String e) => e == "PluginAScopeDisposed"));
            Assert.AreEqual(1, recorder.Events.Count((String e) => e == "PluginBScopeDisposed"));
        }
    }

    [TestMethod]
    public async Task HostPage_RenderingNonRoutablePluginWidget_WorksWithAddPluginRazorComponentsAlone()
    {
        const String widgetPluginSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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

        // Intentionally call ONLY AddPluginRazorComponents (no AddPluginEndpoints, no MapPluginRazorComponents)
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddScoped((IServiceProvider _) => new HostOnlyService("host-blazor-svc"));
        builder.Services.AddSingleton(recorder);
        builder.Services.AddSingleton(holder);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration,
            (PluginLoaderOptions options) => options.ForwardHostService<TestEventRecorder>());
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapRazorComponents<TestRouterApp>();

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Assembly pluginAssembly = loader.Plugins.Single().Context.Assemblies
            .Single((Assembly a) => a.GetName().Name == "HostRenderedWidgetPlugin");
        holder.WidgetType = pluginAssembly.GetType("DashboardWidget", throwOnError: true)!;

        // Locate the HOST's own /host-widget-page endpoint (not wrapped by PluginEndpointRouteBuilder)
        RouteEndpoint hostEndpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany((EndpointDataSource ds) => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/host-widget-page");

        (Int32 statusCode, String html) = await RenderEndpointAsync(app.Services, hostEndpoint, "/host-widget-page");

        Assert.AreEqual(200, statusCode);
        StringAssert.Contains(html, "host-widget-host");
        StringAssert.Contains(html, "FromPluginWidgetService|host-blazor-svc");
        CollectionAssert.Contains(recorder.Events.ToList(), "WidgetScopeDisposed");
    }

    [TestMethod]
    public async Task CrossPluginChildComponent_RenderedInsideAnotherPluginPage_ResolvesEachPluginsOwnServices()
    {
        const String pluginASource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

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
            configureServices: (IServiceCollection services) => services.AddSingleton(holder));

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledA.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledB.RelativePath));

            Assembly pluginBAssembly = loader.Plugins
                .SelectMany((IPluginContext<ITestPlugin> p) => p.Context.Assemblies)
                .Single((Assembly a) => a.GetName().Name == "CrossPluginB");
            holder.WidgetType = pluginBAssembly.GetType("PluginBWidget", throwOnError: true)!;

            RouteEndpoint pluginAPageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin-a/composite");

            (Int32 statusCode, String html) = await RenderEndpointAsync(app.Services, pluginAPageEndpoint, "/plugin-a/composite");

            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "ServiceFromPluginA");
            StringAssert.Contains(html, "ServiceFromPluginB");
        }
    }

    [TestMethod]
    public async Task PropertyActivator_PopulatesBothBaseAndDerivedNewInjectProperties()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton(new BaseInjectDependency("from-base"));
        builder.Services.AddSingleton(new DerivedInjectDependency("from-derived"));

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            HiddenPropertyDerivedComponent component = new();

            activator.GetActivator(typeof(HiddenPropertyDerivedComponent)).Invoke(app.Services, component);

            Assert.AreEqual("from-base", component.BaseDependency.Value);
            Assert.AreEqual("from-derived", component.Dependency.Value);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_DeduplicatesOverriddenInjectProperty()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton(new BaseInjectDependency("override-value"));

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            OverriddenPropertyDerivedComponent component = new();

            activator.GetActivator(typeof(OverriddenPropertyDerivedComponent)).Invoke(app.Services, component);

            Assert.AreEqual(1, component.DerivedSetCount);
            Assert.AreEqual(0, component.BaseSetCount);
            Assert.AreEqual("override-value", component.Dependency.Value);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_MissingKeyedInjectProperty_IncludesKeyInExceptionMessage()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            KeyedPropertyComponent component = new();

            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                activator.GetActivator(typeof(KeyedPropertyComponent)).Invoke(app.Services, component));

            StringAssert.Contains(exception.Message, "Dependency");
            StringAssert.Contains(exception.Message, typeof(KeyedPropertyComponent).FullName!);
            StringAssert.Contains(exception.Message, typeof(BaseInjectDependency).ToString());
            StringAssert.Contains(exception.Message, "'missing-key'");
        }
    }

    [TestMethod]
    public async Task AddPluginRazorComponents_LeavesKeyedComponentPropertyActivatorUntouched()
    {
        RecordingComponentPropertyActivator keyedActivator = new();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddKeyedSingleton<IComponentPropertyActivator>("custom-key", keyedActivator);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator resolvedKeyed =
                app.Services.GetRequiredKeyedService<IComponentPropertyActivator>("custom-key");
            Assert.AreSame(keyedActivator, resolvedKeyed);
        }
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_ThrowsWhenPropertyActivatorOverwritten()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton<IComponentPropertyActivator>(new RecordingComponentPropertyActivator());

        WebApplication app = builder.Build();
        await using (app)
        {
            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>());

            StringAssert.Contains(exception.Message, "EnsurePluginComponentPropertyActivator");
        }
    }

    [TestMethod]
    public async Task MapPluginEndpoints_ThrowsWhenPropertyActivatorOverwritten()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>();
        builder.Services.AddSingleton<IComponentPropertyActivator>(new RecordingComponentPropertyActivator());

        WebApplication app = builder.Build();
        await using (app)
        {
            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                app.MapPluginEndpoints<ITestPlugin>());

            StringAssert.Contains(exception.Message, "EnsurePluginComponentPropertyActivator");
        }
    }

    [TestMethod]
    public async Task EnsurePluginComponentPropertyActivator_WrapsActivatorRegisteredAfterAddPluginRazorComponents()
    {
        RecordingComponentPropertyActivator customActivator = new();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton<IComponentPropertyActivator>(customActivator);
        builder.Services.EnsurePluginComponentPropertyActivator();
        builder.Services.EnsurePluginComponentPropertyActivator();
        builder.Services.AddSingleton(new BaseInjectDependency("wrapped-value"));

        WebApplication app = builder.Build();
        await using (app)
        {
            app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>();

            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            OverriddenPropertyBaseComponent component = new();
            activator.GetActivator(typeof(OverriddenPropertyBaseComponent)).Invoke(app.Services, component);

            Assert.AreEqual(1, customActivator.InvocationCount);
            Assert.AreEqual("wrapped-value", component.Dependency.Value);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_PopulatesValueTypeInjectProperty()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton(typeof(ValueTypeInjectDependency), new ValueTypeInjectDependency(42));

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            ValueTypePropertyComponent component = new();

            activator.GetActivator(typeof(ValueTypePropertyComponent)).Invoke(app.Services, component);

            Assert.AreEqual(42, component.Dependency.Number);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_CompiledActivator_DoesNotPreventCollectiblePluginAlcUnload()
    {
        const String pluginSource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class CollectibleActivatorPlugin : ITestPlugin
            {
                public string Name => "CollectibleActivator";
            }

            public sealed class CollectibleDependency
            {
                public string Message { get; } = "HelloFromPlugin";
            }

            public static class Startup
            {
                public static void ConfigureServices(IServiceCollection services)
                {
                    services.AddSingleton<CollectibleDependency>();
                }
            }

            public sealed class CollectibleComponent : ComponentBase
            {
                [Inject]
                public CollectibleDependency Dependency { get; set; } = null!;
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(pluginSource, assemblyName: "CollectibleActivatorPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration, options => options.UseInMemoryLoading());
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        WebApplication app = builder.Build();
        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();

            WeakReference alcWeakRef = await LoadActivateComponentAndUnloadAsync(
                loader,
                activator,
                fileProvider.GetFileInfo(compiled.RelativePath));

            for (Int32 i = 0; i < 20 && alcWeakRef.IsAlive; i++)
            {
                await Task.Yield();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
            }

            Assert.IsFalse(
                alcWeakRef.IsAlive,
                "Expected unloaded collectible AssemblyLoadContext with compiled property activator to be garbage collected.");
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadActivateComponentAndUnloadAsync(
        IPluginLoader<ITestPlugin> loader,
        IComponentPropertyActivator activator,
        IFileInfo fileInfo)
    {
        String id = await loader.LoadAsync(fileInfo);
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        WeakReference weakRef = new(context.Context, trackResurrection: true);

        Assembly pluginAssembly = context.Types.Single().Assembly;
        Type componentType = pluginAssembly.GetType("CollectibleComponent", throwOnError: true)!;
        IComponent component = (IComponent)Activator.CreateInstance(componentType)!;

        activator.GetActivator(componentType).Invoke(context.Provider, component);

        Object? injectedValue = componentType.GetProperty("Dependency")!.GetValue(component);
        Assert.IsNotNull(injectedValue);

        await loader.UnloadAsync(id);
        return weakRef;
    }

    [TestMethod]
    public async Task AddInteractiveServerRenderMode_WithMultiplePreloadedPlugins_FiresChangeTokenOnce()
    {
        const String pluginTemplate = """
            using Microsoft.AspNetCore.Components;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class BatchPlugin : ITestPlugin
            {
                public string Name => "Batch";
            }

            [Route("/plugin/batch")]
            public sealed class BatchPage : ComponentBase
            {
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin plugin1 = workspace.CompilePlugin(
            pluginTemplate.Replace("/plugin/batch", "/plugin/one"),
            subdirectory: "BatchRemap1",
            assemblyName: "BatchRemapRazorPlugin1");
        CompiledPlugin plugin2 = workspace.CompilePlugin(
            pluginTemplate.Replace("/plugin/batch", "/plugin/two"),
            subdirectory: "BatchRemap2",
            assemblyName: "BatchRemapRazorPlugin2");
        CompiledPlugin plugin3 = workspace.CompilePlugin(
            pluginTemplate.Replace("/plugin/batch", "/plugin/three"),
            subdirectory: "BatchRemap3",
            assemblyName: "BatchRemapRazorPlugin3");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        PluginRazorComponentsEndpointConventionBuilder? conventionBuilder = null;
        (WebApplication app, EndpointDataSource dataSource) = CreateBlazorWebApp(
            configureConventions: builder => conventionBuilder = builder,
            enableInteractiveServer: true);

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(plugin1.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(plugin2.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(plugin3.RelativePath));
            Assert.AreEqual(3, dataSource.Endpoints.Count);

            Int32 changeCount = 0;
            using IDisposable tokenSubscription = Microsoft.Extensions.Primitives.ChangeToken.OnChange(
                dataSource.GetChangeToken,
                () => Interlocked.Increment(ref changeCount));

            conventionBuilder!.AddInteractiveServerRenderMode();

            Assert.AreEqual(1, changeCount, "RemapLoadedPlugins should rotate the change token exactly once per batch.");
            Assert.AreEqual(3, dataSource.Endpoints.Count);
        }
    }

    private sealed record BaseInjectDependency(String Value);

    private sealed record DerivedInjectDependency(String Value);

    private readonly record struct ValueTypeInjectDependency(Int32 Number);

    private sealed class ValueTypePropertyComponent : ComponentBase
    {
        [Inject]
        public ValueTypeInjectDependency Dependency { get; set; }
    }

    private class HiddenPropertyBaseComponent : ComponentBase
    {
        [Inject]
        public BaseInjectDependency Dependency { get; set; } = null!;

        public BaseInjectDependency BaseDependency => Dependency;
    }

    private sealed class HiddenPropertyDerivedComponent : HiddenPropertyBaseComponent
    {
        [Inject]
        public new DerivedInjectDependency Dependency { get; set; } = null!;
    }

    private class OverriddenPropertyBaseComponent : ComponentBase
    {
        private BaseInjectDependency _dependency = null!;

        public Int32 BaseSetCount { get; private set; }

        [Inject]
        public virtual BaseInjectDependency Dependency
        {
            get => _dependency;
            set
            {
                BaseSetCount++;
                _dependency = value;
            }
        }
    }

    private sealed class OverriddenPropertyDerivedComponent : OverriddenPropertyBaseComponent
    {
        private BaseInjectDependency _derivedDependency = null!;

        public Int32 DerivedSetCount { get; private set; }

        [Inject]
        public override BaseInjectDependency Dependency
        {
            get => _derivedDependency;
            set
            {
                DerivedSetCount++;
                _derivedDependency = value;
            }
        }
    }

    private sealed class KeyedPropertyComponent : ComponentBase
    {
        [Inject(Key = "missing-key")]
        public BaseInjectDependency Dependency { get; set; } = null!;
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

using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginRazorEndpointsTests
{
    [TestMethod]
    public async Task MapPluginRazorComponents_DiscoversOnlyPublicConcreteRoutableComponentsDoesNotDuplicateHostPagesAndCoexistsWithMinimalApis()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BlazorTestHarness.RazorComponentPluginSource);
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

        CollectionAssert.Contains(apiPatterns, "/plugin/api/ping");
        CollectionAssert.DoesNotContain(apiPatterns, "/plugin/page");

        CollectionAssert.Contains(razorPatterns, "/plugin/page");
        CollectionAssert.DoesNotContain(razorPatterns, "/plugin/api/ping");

        CollectionAssert.DoesNotContain(razorPatterns, "/host-only-page");
        CollectionAssert.DoesNotContain(razorPatterns, "/host-widget-page");

        CollectionAssert.DoesNotContain(razorPatterns, "/plugin/internal-page");
        CollectionAssert.DoesNotContain(razorPatterns, "/plugin/abstract-page");

        RouteEndpoint pageEndpoint = razorEndpoints.Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/page");
        Assert.AreEqual("PluginRazorConventionApplied", pageEndpoint.Metadata.GetMetadata<String>());
        Assert.IsNotNull(pageEndpoint.Metadata.GetMetadata<ComponentTypeMetadata>());
        Assert.AreEqual("PluginRoutablePage", pageEndpoint.Metadata.GetMetadata<ComponentTypeMetadata>()!.Type.Name);

        await loader.UnloadAsync(id);
        Assert.AreEqual(0, apiDataSource.Endpoints.Count);
        Assert.AreEqual(0, razorDataSource.Endpoints.Count);
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_ConventionsAndMapGroupApplyIndependentlyFromMinimalApiEndpoints()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BlazorTestHarness.RazorComponentPluginSource);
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

        (WebApplication postLoadApp, EndpointDataSource postLoadDataSource) = BlazorTestHarness.CreateBlazorWebApp(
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

            (Int32 statusCode, String html) = await BlazorTestHarness.RenderEndpointAsync(postLoadApp.Services, pageEndpoint, "/plugin/interactive");
            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "InteractiveCounterReady");
            StringAssert.Contains(html, "\"type\":\"server\"");
        }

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

        (Int32 preStatusCode, String preHtml) = await BlazorTestHarness.RenderEndpointAsync(preLoadApp.Services, preLoadedEndpoint, "/plugin/interactive");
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

        (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp();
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
        CompiledPlugin compiled = workspace.CompilePlugin(BlazorTestHarness.RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = BlazorTestHarness.CreateBlazorWebApp();

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint pageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/page");

            (Int32 statusCode, String html) = await BlazorTestHarness.RenderEndpointAsync(app.Services, pageEndpoint, "/plugin/page");

            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "host-shell");
            StringAssert.Contains(html, "PluginRazorHeadline|PluginKeyedBanner|host-blazor-svc");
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

        (WebApplication app, EndpointDataSource dataSource) = BlazorTestHarness.CreateBlazorWebApp();

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assert.AreEqual(0, dataSource.Endpoints.Count);
        }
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
        (WebApplication app, EndpointDataSource dataSource) = BlazorTestHarness.CreateBlazorWebApp(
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
            using IDisposable tokenSubscription = ChangeToken.OnChange(
                dataSource.GetChangeToken,
                () => Interlocked.Increment(ref changeCount));

            conventionBuilder!.AddInteractiveServerRenderMode();

            Assert.AreEqual(1, changeCount, "RemapLoadedPlugins should rotate the change token exactly once per batch.");
            Assert.AreEqual(3, dataSource.Endpoints.Count);
        }
    }
}

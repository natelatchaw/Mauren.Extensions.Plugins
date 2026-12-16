using System.Net;
using System.Runtime.CompilerServices;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests;

/// <summary>
/// Verifies that plugin <see cref="System.Runtime.Loader.AssemblyLoadContext"/> instances remain
/// collectible across every integration layer after unloading.
/// </summary>
[TestClass]
public sealed class PluginCollectibilityTests
{
    private const String HostedServicePluginSource = """
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Hosting;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class GcHostedPlugin : ITestPlugin
        {
            public string Name => "GcHostedPlugin";
        }

        public sealed class GcBackgroundWorker : IHostedService
        {
            public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        public static class Startup
        {
            public static void ConfigureServices(IServiceCollection services)
            {
                services.AddHostedService<GcBackgroundWorker>();
            }
        }
        """;

    private const String MinimalApiPluginSource = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class GcEndpointPlugin : ITestPlugin
        {
            public string Name => "GcEndpointPlugin";
        }

        public static class Startup
        {
            public static void MapEndpoints(IEndpointRouteBuilder endpoints)
            {
                endpoints.MapGet("/gc/hello", () => "GcOk");
            }
        }
        """;

    private const String RazorComponentPluginSource = """
        using Microsoft.AspNetCore.Components;
        using Microsoft.AspNetCore.Components.Rendering;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class GcRazorPlugin : ITestPlugin
        {
            public string Name => "GcRazorPlugin";
        }

        public sealed class GcWidgetService
        {
            public string Value => "InjectedGcValue";
        }

        public static class Startup
        {
            public static void ConfigureServices(IServiceCollection services)
            {
                services.AddScoped<GcWidgetService>();
            }
        }

        [Route("/gc/page")]
        public sealed class GcPage : ComponentBase
        {
            [Inject]
            public GcWidgetService Widget { get; set; } = null!;

            protected override void BuildRenderTree(RenderTreeBuilder builder)
            {
                builder.OpenElement(0, "span");
                builder.AddContent(1, Widget.Value);
                builder.CloseElement();
            }
        }
        """;

    [TestMethod]
    public async Task ShadowCopyPlugin_AfterUnload_IsGarbageCollected()
    {
        using TestPluginWorkspace workspace = new();
        String shadowRoot = Path.Combine(Path.GetTempPath(), "MaurenCollectibleShadowTests", Guid.NewGuid().ToString("N"));
        CompiledPlugin compiled = workspace.CompilePlugin(
            TestPluginSources.SimplePlugin,
            subdirectory: "GcShadow",
            assemblyName: "GcShadowPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        try
        {
            ServiceCollection services = new();
            services.AddPluginLoader<ITestPlugin>(options =>
                options.UseShadowCopying(shadow => shadow.BaseDirectory = shadowRoot));

            await using ServiceProvider provider = services.BuildServiceProvider();
            IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

            WeakReference alcRef = await LoadAndUnloadAsync(loader, fileProvider.GetFileInfo(compiled.RelativePath));
            await AssertCollectedAsync(alcRef, "ShadowCopy plugin ALC should be collected after unload.");
        }
        finally
        {
            if (Directory.Exists(shadowRoot))
            {
                try { Directory.Delete(shadowRoot, recursive: true); } catch { }
            }
        }
    }

    [TestMethod]
    public async Task HostedServicePlugin_AfterUnload_IsGarbageCollected()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            HostedServicePluginSource,
            subdirectory: "GcHosted",
            assemblyName: "GcHostedPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        services.AddPluginHostedServices<ITestPlugin>();

        await using ServiceProvider provider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        WeakReference alcRef = await LoadAndUnloadAsync(loader, fileProvider.GetFileInfo(compiled.RelativePath));
        await AssertCollectedAsync(alcRef, "HostedServiceManager plugin ALC should be collected after unload.");
    }

    [TestMethod]
    public async Task MinimalApiPlugin_AfterRequestAndUnload_IsGarbageCollected()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            MinimalApiPluginSource,
            subdirectory: "GcEndpoint",
            assemblyName: "GcEndpointPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginEndpoints<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapPluginEndpoints<ITestPlugin>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        WeakReference alcRef = await LoadRequestAndUnloadAsync(
            loader,
            fileProvider.GetFileInfo(compiled.RelativePath),
            client,
            "/gc/hello",
            "GcOk");

        await AssertCollectedAsync(alcRef, "PluginEndpointDataSource plugin ALC should be collected after unload.");
    }

    [TestMethod]
    public async Task RazorComponentPlugin_AfterRenderAndUnload_IsGarbageCollected()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            RazorComponentPluginSource,
            subdirectory: "GcRazor",
            assemblyName: "GcRazorPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WeakReference alcRef;
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddRazorComponents();
            builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
            builder.Services.AddPluginRazorComponents<ITestPlugin>();

            await using WebApplication app = builder.Build();
            app.MapRazorComponents<SimpleTestApp>();
            app.MapPluginRazorComponents<ITestPlugin, SimpleTestApp>();
            await app.StartAsync();

            HttpClient client = app.GetTestClient();
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

            alcRef = await LoadRequestAndUnloadAsync(
                loader,
                fileProvider.GetFileInfo(compiled.RelativePath),
                client,
                "/gc/page",
                "InjectedGcValue");
        }

        await AssertCollectedAsync(
            alcRef,
            "Razor component plugin ALC (including compiled property activator) should be collected after host disposal.");
    }

    [TestMethod]
    public async Task RazorComponentPlugin_WithoutRender_AfterUnload_IsGarbageCollected()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            RazorComponentPluginSource,
            subdirectory: "GcRazorNoRender",
            assemblyName: "GcRazorNoRenderPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapRazorComponents<SimpleTestApp>();
        app.MapPluginRazorComponents<ITestPlugin, SimpleTestApp>();
        await app.StartAsync();

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        WeakReference alcRef = await LoadAndUnloadAsync(loader, fileProvider.GetFileInfo(compiled.RelativePath));

        await AssertCollectedAsync(
            alcRef,
            "Razor component plugin ALC (no render) should be collected after unload.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadAndUnloadAsync(
        IPluginLoader<ITestPlugin> loader,
        IFileInfo fileInfo)
    {
        String pluginId = await loader.LoadAsync(fileInfo);
        Assert.IsTrue(loader.TryGetPlugin(pluginId, out IPluginContext<ITestPlugin>? context));
        WeakReference weakRef = new(context.Context);
        await loader.UnloadAsync(pluginId);
        return weakRef;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadRequestAndUnloadAsync(
        IPluginLoader<ITestPlugin> loader,
        IFileInfo fileInfo,
        HttpClient client,
        String path,
        String expectedSubstring)
    {
        String pluginId = await loader.LoadAsync(fileInfo);
        Assert.IsTrue(loader.TryGetPlugin(pluginId, out IPluginContext<ITestPlugin>? context));
        WeakReference weakRef = new(context.Context);

        HttpResponseMessage response = await client.GetAsync(path);
        String body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(body, expectedSubstring);

        await loader.UnloadAsync(pluginId);
        return weakRef;
    }

    private static async Task AssertCollectedAsync(WeakReference alcRef, String message)
    {
        for (Int32 attempt = 0; attempt < 25 && alcRef.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(10);
        }

        Assert.IsFalse(alcRef.IsAlive, message);
    }

    private sealed class SimpleTestApp : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "html");
            builder.OpenElement(1, "body");
            builder.OpenComponent<SimpleTestRoutes>(2);
            builder.CloseComponent();
            builder.CloseElement();
            builder.CloseElement();
        }
    }

    private sealed class SimpleTestRoutes : ComponentBase
    {
        [Inject]
        private IPluginComponentAssemblies PluginAssemblies { get; set; } = null!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<Microsoft.AspNetCore.Components.Routing.Router>(0);
            builder.AddAttribute(1, "AppAssembly", typeof(SimpleTestApp).Assembly);
            builder.AddAttribute(2, "AdditionalAssemblies", PluginAssemblies.Assemblies);
            builder.AddAttribute(3, "Found", (RenderFragment<RouteData>)(routeData => foundBuilder =>
            {
                foundBuilder.OpenComponent<RouteView>(0);
                foundBuilder.AddAttribute(1, "RouteData", routeData);
                foundBuilder.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }
}

using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginRoutingIntegrationTests
{
    private const String MinimalApiPluginTemplate = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class RoutePlugin : ITestPlugin
        {
            public string Name => "RoutePlugin";
        }

        public sealed class RoutePluginStartup
        {
            public void MapEndpoints(IEndpointRouteBuilder endpoints)
            {
                endpoints.MapGet("__ROUTE__", () => "__BODY__");
            }
        }
        """;

    private const String RazorPagePluginSource = """
        using Microsoft.AspNetCore.Components;
        using Microsoft.AspNetCore.Components.Rendering;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class RazorRoutePlugin : ITestPlugin
        {
            public string Name => "RazorRoutePlugin";
        }

        public sealed class PluginBannerService
        {
            public string Text => "PluginBannerText";
        }

        public static class Startup
        {
            public static void ConfigureServices(IServiceCollection services)
            {
                services.AddScoped<PluginBannerService>();
            }
        }

        [Route("/plugin/ssr-page")]
        public sealed class PluginSsrPage : ComponentBase
        {
            [Inject]
            public PluginBannerService Banner { get; set; } = null!;

            [Inject]
            public HostOnlyService HostService { get; set; } = null!;

            protected override void BuildRenderTree(RenderTreeBuilder builder)
            {
                builder.OpenElement(0, "p");
                builder.AddContent(1, $"{Banner.Text}|{HostService.Value}");
                builder.CloseElement();
            }
        }
        """;

    [TestMethod]
    public async Task MinimalApi_LoadRequestUnload_UpdatesLiveRoutingTable()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            MinimalApiPluginTemplate.Replace("__ROUTE__", "/plugin/hello").Replace("__BODY__", "HelloFromTestServer"),
            assemblyName: "TestServerMinimalApi");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>();
        builder.Services.AddPluginEndpoints<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapPluginEndpoints<ITestPlugin>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        // Before load: 404
        HttpResponseMessage beforeLoad = await client.GetAsync("/plugin/hello");
        Assert.AreEqual(HttpStatusCode.NotFound, beforeLoad.StatusCode);

        // After load: 200 with body
        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        HttpResponseMessage afterLoad = await client.GetAsync("/plugin/hello");
        Assert.AreEqual(HttpStatusCode.OK, afterLoad.StatusCode);
        Assert.AreEqual("HelloFromTestServer", await afterLoad.Content.ReadAsStringAsync());

        // After unload: 404
        await loader.UnloadAsync(id);
        HttpResponseMessage afterUnload = await client.GetAsync("/plugin/hello");
        Assert.AreEqual(HttpStatusCode.NotFound, afterUnload.StatusCode);
    }

    [TestMethod]
    public async Task MinimalApi_Reload_ServesUpdatedResponse()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin v1 = workspace.CompilePlugin(
            MinimalApiPluginTemplate.Replace("__ROUTE__", "/plugin/version").Replace("__BODY__", "v1"),
            subdirectory: "ReloadPlugin",
            assemblyName: "TestServerReload");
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

        await loader.LoadAsync(fileProvider.GetFileInfo(v1.RelativePath));
        Assert.AreEqual("v1", await client.GetStringAsync("/plugin/version"));

        // Overwrite with v2 and reload same plugin file
        workspace.CompilePlugin(
            MinimalApiPluginTemplate.Replace("__ROUTE__", "/plugin/version").Replace("__BODY__", "v2"),
            subdirectory: "ReloadPlugin",
            assemblyName: "TestServerReload");

        await loader.LoadAsync(fileProvider.GetFileInfo(v1.RelativePath));
        Assert.AreEqual("v2", await client.GetStringAsync("/plugin/version"));
    }

    [TestMethod]
    public async Task MinimalApi_MapGroup_AppliesPrefixAndIsolatesRoutes()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            MinimalApiPluginTemplate.Replace("__ROUTE__", "/hello").Replace("__BODY__", "GroupedHello"),
            assemblyName: "TestServerGroup");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>();
        builder.Services.AddPluginEndpoints<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapGroup("/api").MapPluginEndpoints<ITestPlugin>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        HttpResponseMessage unprefixed = await client.GetAsync("/hello");
        Assert.AreEqual(HttpStatusCode.NotFound, unprefixed.StatusCode);

        HttpResponseMessage prefixed = await client.GetAsync("/api/hello");
        Assert.AreEqual(HttpStatusCode.OK, prefixed.StatusCode);
        Assert.AreEqual("GroupedHello", await prefixed.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task MinimalApi_RequireAuthorization_Returns401UnauthenticatedAnd200Authenticated()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            MinimalApiPluginTemplate.Replace("__ROUTE__", "/plugin/secret").Replace("__BODY__", "TopSecret"),
            assemblyName: "TestServerAuth");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddPluginLoader<ITestPlugin>();
        builder.Services.AddPluginEndpoints<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPluginEndpoints<ITestPlugin>().RequireAuthorization();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        HttpResponseMessage unauthenticated = await client.GetAsync("/plugin/secret");
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using HttpRequestMessage authorizedRequest = new(HttpMethod.Get, "/plugin/secret");
        authorizedRequest.Headers.Add(TestAuthHandler.AuthHeader, "true");
        HttpResponseMessage authenticated = await client.SendAsync(authorizedRequest);
        Assert.AreEqual(HttpStatusCode.OK, authenticated.StatusCode);
        Assert.AreEqual("TopSecret", await authenticated.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task RazorComponent_SsrRoute_RendersWithCompositeServicesAndReturns404AfterUnload()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(RazorPagePluginSource, assemblyName: "TestServerRazorSsr");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        builder.Services.AddScoped(_ => new HostOnlyService("HostServiceValue"));
        builder.Services.AddPluginLoader<ITestPlugin>();
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapRazorComponents<SimpleTestApp>();
        app.MapPluginRazorComponents<ITestPlugin, SimpleTestApp>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        HttpResponseMessage beforeLoad = await client.GetAsync("/plugin/ssr-page");
        Assert.AreEqual(HttpStatusCode.NotFound, beforeLoad.StatusCode);

        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        HttpResponseMessage afterLoad = await client.GetAsync("/plugin/ssr-page");
        String html = await afterLoad.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, afterLoad.StatusCode);
        StringAssert.Contains(html, "PluginBannerText|HostServiceValue");

        await loader.UnloadAsync(id);
        HttpResponseMessage afterUnload = await client.GetAsync("/plugin/ssr-page");
        Assert.AreEqual(HttpStatusCode.NotFound, afterUnload.StatusCode);
    }

    [TestMethod]
    public async Task MultiplePlugins_UnloadingOne_KeepsSiblingRoutesActive()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin pluginA = workspace.CompilePlugin(
            MinimalApiPluginTemplate.Replace("__ROUTE__", "/plugin/a").Replace("__BODY__", "FromA"),
            subdirectory: "PluginA",
            assemblyName: "TestServerSiblingA");
        CompiledPlugin pluginB = workspace.CompilePlugin(
            MinimalApiPluginTemplate.Replace("__ROUTE__", "/plugin/b").Replace("__BODY__", "FromB"),
            subdirectory: "PluginB",
            assemblyName: "TestServerSiblingB");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>();
        builder.Services.AddPluginEndpoints<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapPluginEndpoints<ITestPlugin>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        String idA = await loader.LoadAsync(fileProvider.GetFileInfo(pluginA.RelativePath));
        await loader.LoadAsync(fileProvider.GetFileInfo(pluginB.RelativePath));

        Assert.AreEqual("FromA", await client.GetStringAsync("/plugin/a"));
        Assert.AreEqual("FromB", await client.GetStringAsync("/plugin/b"));

        await loader.UnloadAsync(idA);

        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/plugin/a")).StatusCode);
        Assert.AreEqual("FromB", await client.GetStringAsync("/plugin/b"));
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const String SchemeName = "TestScheme";
        public const String AuthHeader = "X-Test-Auth";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey(AuthHeader))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            Claim[] claims = [new(ClaimTypes.Name, "TestUser")];
            ClaimsIdentity identity = new(claims, SchemeName);
            ClaimsPrincipal principal = new(identity);
            AuthenticationTicket ticket = new(principal, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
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

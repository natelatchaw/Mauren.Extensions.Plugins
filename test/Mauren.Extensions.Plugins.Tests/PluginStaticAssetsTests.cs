using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginStaticAssetsTests
{
    private const String SimplePluginSource = """
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class StaticAssetTestPlugin : ITestPlugin
        {
            public string Name => "StaticAssetTestPlugin";
        }
        """;

    [TestMethod]
    [DataRow("css/site.css")]
    [DataRow("/css/site.css")]
    [DataRow("MyPlugin.bundle.scp.css")]
    public async Task StaticAssets_ValidRelativePaths_AreServed(String rawPath)
    {
        String expectedPath = rawPath.TrimStart('/');
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(SimplePluginSource, assemblyName: "ValidPathAssetPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginStaticAssets<ITestPlugin>();
        builder.Services.AddSingleton<IPluginStaticAssetProvider<ITestPlugin>>(
            new SingleAssetProvider(rawPath, "ok"));

        await using WebApplication app = builder.Build();
        app.MapPluginStaticAssets<ITestPlugin>();
        await app.StartAsync();

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        HttpResponseMessage response = await app.GetTestClient().GetAsync($"/_content/ValidPathAssetPlugin/{expectedPath}");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("ok", await response.Content.ReadAsStringAsync());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("../secret.txt")]
    [DataRow("css/../../secret.txt")]
    [DataRow("./site.css")]
    [DataRow("css\\site.css")]
    [DataRow("css/site\0.css")]
    [DataRow("C:/Windows/win.ini")]
    [DataRow("/C:/Windows/win.ini")]
    public async Task StaticAssets_InvalidOrTraversalPaths_AreNotRegistered(String rawPath)
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(SimplePluginSource, assemblyName: "InvalidPathAssetPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginStaticAssets<ITestPlugin>();
        builder.Services.AddSingleton<IPluginStaticAssetProvider<ITestPlugin>>(
            new SingleAssetProvider(rawPath, "blocked"));

        await using WebApplication app = builder.Build();
        app.MapPluginStaticAssets<ITestPlugin>();
        await app.StartAsync();

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Assert.AreEqual(0, app.Services.GetRequiredService<IPluginStaticAssets>().Stylesheets.Count);
        HttpResponseMessage response = await app.GetTestClient().GetAsync("/_content/InvalidPathAssetPlugin/secret.txt");
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed class SingleAssetProvider(String requestPath, String content) : IPluginStaticAssetProvider<ITestPlugin>
    {
        public ValueTask<IReadOnlyList<PluginStaticAsset>> DiscoverAsync(
            IPluginContext<ITestPlugin> pluginContext,
            CancellationToken cancellationToken)
        {
            Byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
            PluginStaticAsset asset = new(
                RequestPath: requestPath,
                ContentType: "text/plain",
                ETag: "\"test-etag\"",
                Length: bytes.LongLength,
                OpenReadAsync: _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false)),
                IsScopedCssBundle: false);
            return ValueTask.FromResult<IReadOnlyList<PluginStaticAsset>>([asset]);
        }
    }

    [TestMethod]
    public void MapPluginStaticAssets_WithoutAddPluginStaticAssets_ThrowsInvalidOperationException()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddPluginLoader<ITestPlugin>();

        WebApplication app = builder.Build();

        InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => app.MapPluginStaticAssets<ITestPlugin>());

        StringAssert.Contains(exception.Message, "AddPluginStaticAssets<ITestPlugin>()");
    }

    [TestMethod]
    public async Task StaticAssets_LoadGetHeadConditionalReloadAndUnload_BehaveCorrectly()
    {
        const String assemblyName = "TestStaticAssetsLifecycle";
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            SimplePluginSource,
            subdirectory: "AssetPlugin",
            assemblyName: assemblyName);
        String pluginDir = Path.GetDirectoryName(compiled.DllPath)!;
        String wwwrootDir = Path.Combine(pluginDir, "wwwroot");
        String cssDir = Path.Combine(wwwrootDir, "css");
        Directory.CreateDirectory(cssDir);

        String siteCssPath = Path.Combine(cssDir, "site.css");
        String bundlePath = Path.Combine(wwwrootDir, $"{assemblyName}.bundle.scp.css");
        await File.WriteAllTextAsync(siteCssPath, "body { color: red; }");
        await File.WriteAllTextAsync(bundlePath, ".card[b-123] { padding: 4px; }");

        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginStaticAssets<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapPluginStaticAssets<ITestPlugin>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        IPluginStaticAssets staticAssets = app.Services.GetRequiredService<IPluginStaticAssets>();

        Int32 changedCount = 0;
        staticAssets.Changed += () => Interlocked.Increment(ref changedCount);

        // Before load: 404
        HttpResponseMessage beforeLoad = await client.GetAsync($"/_content/{assemblyName}/css/site.css");
        Assert.AreEqual(HttpStatusCode.NotFound, beforeLoad.StatusCode);

        // Load plugin
        String pluginId = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        // Stylesheet registered in reactive service
        Assert.AreEqual(1, staticAssets.Stylesheets.Count);
        Assert.AreEqual(1, changedCount);
        PluginStylesheet stylesheet = staticAssets.Stylesheets.Single();
        StringAssert.StartsWith(stylesheet.Href, $"/_content/{assemblyName}/{assemblyName}.bundle.scp.css?v=");

        // Unversioned GET returns 200, text/css, ETag, Cache-Control: no-cache
        HttpResponseMessage getResponse = await client.GetAsync($"/_content/{assemblyName}/css/site.css");
        Assert.AreEqual(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.AreEqual("text/css", getResponse.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("body { color: red; }", await getResponse.Content.ReadAsStringAsync());
        Assert.IsNotNull(getResponse.Headers.ETag);
        Assert.AreEqual("no-cache", getResponse.Headers.CacheControl?.ToString());

        String firstETag = getResponse.Headers.ETag.Tag;
        String firstVersion = firstETag.Trim('"');

        // Fingerprinted GET returns immutable caching
        HttpResponseMessage versionedResponse = await client.GetAsync(
            $"/_content/{assemblyName}/css/site.css?v={firstVersion}");
        Assert.AreEqual(HttpStatusCode.OK, versionedResponse.StatusCode);
        StringAssert.Contains(versionedResponse.Headers.CacheControl?.ToString() ?? String.Empty, "immutable");

        // If-None-Match returns 304 Not Modified
        using HttpRequestMessage conditionalRequest = new(HttpMethod.Get, $"/_content/{assemblyName}/css/site.css");
        conditionalRequest.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(firstETag));
        HttpResponseMessage conditionalResponse = await client.SendAsync(conditionalRequest);
        Assert.AreEqual(HttpStatusCode.NotModified, conditionalResponse.StatusCode);

        // HEAD returns headers with empty body
        using HttpRequestMessage headRequest = new(HttpMethod.Head, $"/_content/{assemblyName}/css/site.css");
        HttpResponseMessage headResponse = await client.SendAsync(headRequest);
        Assert.AreEqual(HttpStatusCode.OK, headResponse.StatusCode);
        Assert.AreEqual(0, (await headResponse.Content.ReadAsByteArrayAsync()).Length);

        // Reload with updated CSS and bundle
        await File.WriteAllTextAsync(siteCssPath, "body { color: blue; }");
        await File.WriteAllTextAsync(bundlePath, ".card[b-123] { padding: 8px; }");
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        HttpResponseMessage reloadedResponse = await client.GetAsync($"/_content/{assemblyName}/css/site.css");
        Assert.AreEqual(HttpStatusCode.OK, reloadedResponse.StatusCode);
        Assert.AreEqual("body { color: blue; }", await reloadedResponse.Content.ReadAsStringAsync());
        Assert.AreNotEqual(firstETag, reloadedResponse.Headers.ETag?.Tag);
        Assert.AreNotEqual(stylesheet.Href, staticAssets.Stylesheets.Single().Href);

        // Reload after removing wwwroot clears stale endpoints and stylesheets
        Directory.Delete(wwwrootDir, recursive: true);
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Assert.AreEqual(HttpStatusCode.NotFound,
            (await client.GetAsync($"/_content/{assemblyName}/css/site.css")).StatusCode);
        Assert.AreEqual(0, staticAssets.Stylesheets.Count);

        // Explicit unload leaves no stale entries
        await loader.UnloadAsync(pluginId);
        Assert.AreEqual(0, staticAssets.Stylesheets.Count);
    }

    [TestMethod]
    public async Task StaticAssets_AfterUnload_AllowsCollectibleAssemblyLoadContextToBeCollected()
    {
        const String assemblyName = "TestStaticAssetsGc";
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            SimplePluginSource,
            subdirectory: "GcAssetPlugin",
            assemblyName: assemblyName);
        String pluginDir = Path.GetDirectoryName(compiled.DllPath)!;
        String wwwrootDir = Path.Combine(pluginDir, "wwwroot");
        Directory.CreateDirectory(wwwrootDir);
        await File.WriteAllTextAsync(Path.Combine(wwwrootDir, $"{assemblyName}.bundle.scp.css"), ".gc { display: block; }");

        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginStaticAssets<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapPluginStaticAssets<ITestPlugin>();
        await app.StartAsync();

        HttpClient client = app.GetTestClient();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        WeakReference alcRef = await LoadServeAndUnloadAsync(loader, fileProvider.GetFileInfo(compiled.RelativePath), client, assemblyName);

        for (Int32 attempt = 0; attempt < 20 && alcRef.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(10);
        }

        Assert.IsFalse(alcRef.IsAlive, "Plugin AssemblyLoadContext should be collected after serving static assets and unloading.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadServeAndUnloadAsync(
        IPluginLoader<ITestPlugin> loader,
        IFileInfo fileInfo,
        HttpClient client,
        String assemblyName)
    {
        String pluginId = await loader.LoadAsync(fileInfo);
        Assert.IsTrue(loader.TryGetPlugin(pluginId, out IPluginContext<ITestPlugin>? context));
        WeakReference weakRef = new(context.Context);

        HttpResponseMessage response = await client.GetAsync($"/_content/{assemblyName}/{assemblyName}.bundle.scp.css");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        await loader.UnloadAsync(pluginId);
        return weakRef;
    }
}

using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginHotReloadTests
{
    [TestMethod]
    public async Task StartAsync_WithoutFileProvider_ThrowsInvalidOperationException()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginHotReload<ITestPlugin>(_ => { });

        using IHost host = builder.Build();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.StartAsync());
    }

    [TestMethod]
    public async Task ScanOnStart_LoadsExistingPluginsAutomatically()
    {
        using TestPluginWorkspace workspace = new();
        workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "HotStart", assemblyName: "HotStartPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginHotReload<ITestPlugin>(options =>
        {
            options.FileProvider = fileProvider;
            options.DebounceDelay = TimeSpan.FromMilliseconds(50);
            options.ScanOnStart = true;
        });

        using IHost host = builder.Build();
        IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await host.StartAsync();
        try
        {
            Boolean loaded = await WaitUntilAsync(() => loader.Plugins.Count == 1, TimeSpan.FromSeconds(5));
            Assert.IsTrue(loaded, "Expected ScanOnStart to load the existing plugin.");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task DeletePluginFile_WhenUnloadRemovedPluginsEnabled_UnloadsPluginAutomatically()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            TestPluginSources.SimplePlugin,
            subdirectory: "HotDelete",
            assemblyName: "HotDeletePlugin");
        using PhysicalFileProvider innerProvider = workspace.CreateFileProvider();
        using NotifyingFileProvider fileProvider = new(innerProvider);

        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));
        builder.Services.AddPluginHotReload<ITestPlugin>(options =>
        {
            options.FileProvider = fileProvider;
            options.Subpath = "HotDelete";
            options.DebounceDelay = TimeSpan.FromMilliseconds(50);
            options.UnloadRemovedPlugins = true;
        });

        using IHost host = builder.Build();
        IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await host.StartAsync();
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => loader.Plugins.Count == 1, TimeSpan.FromSeconds(5)));

            File.Delete(compiled.DllPath);
            fileProvider.NotifyChanged();

            Assert.IsTrue(
                await WaitUntilAsync(() => loader.Plugins.Count == 0, TimeSpan.FromSeconds(5)),
                "Expected deleted plugin to be automatically unloaded.");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task<Boolean> WaitUntilAsync(Func<Boolean> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(25);
        }

        return condition();
    }

    /// <summary>
    /// Wraps an <see cref="IFileProvider"/> and exposes a deterministic change token so
    /// hot-reload tests do not depend on Linux/container <c>inotify</c> timing.
    /// </summary>
    private sealed class NotifyingFileProvider(IFileProvider inner) : IFileProvider, IDisposable
    {
        private CancellationTokenSource _changeTokenSource = new();

        public IDirectoryContents GetDirectoryContents(String subpath) => inner.GetDirectoryContents(subpath);

        public IFileInfo GetFileInfo(String subpath) => inner.GetFileInfo(subpath);

        public IChangeToken Watch(String filter) => new CancellationChangeToken(_changeTokenSource.Token);

        public void NotifyChanged()
        {
            CancellationTokenSource previous = Interlocked.Exchange(ref _changeTokenSource, new CancellationTokenSource());
            previous.Cancel();
            previous.Dispose();
        }

        public void Dispose()
        {
            _changeTokenSource.Dispose();
        }
    }
}

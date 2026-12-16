using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using System.Collections.Concurrent;
using System.Runtime.Loader;
using Mauren.Extensions.Plugins.Tests.Infrastructure;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginLoaderTests
{
    private const String NoContractPluginSource = """
        public sealed class NotAPlugin
        {
            public string Value => "Nope";
        }
        """;

    private const String DisposableServicesPluginSource = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class DisposablePlugin : ITestPlugin
        {
            public string Name => "Disposable";
        }

        public sealed class SyncDisposableService(TestEventRecorder recorder) : IDisposable
        {
            public void Dispose() => recorder.Record("SyncDisposed");
        }

        public sealed class AsyncDisposableService(TestEventRecorder recorder) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                recorder.Record("AsyncDisposed");
                return ValueTask.CompletedTask;
            }
        }

        public sealed class Startup
        {
            public void ConfigureServices(IServiceCollection services)
            {
                services.AddSingleton<SyncDisposableService>();
                services.AddSingleton<AsyncDisposableService>();
            }
        }
        """;

    private static ServiceProvider CreateHostProvider(
        Action<IServiceCollection>? configureServices = null,
        Action<PluginLoaderOptions>? configureLoader = null)
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        configureServices?.Invoke(services);
        services.AddPluginLoader<ITestPlugin>(configuration, configureLoader);
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public async Task LoadAsync_ValidPlugin_DiscoversTypeAndReturnsNormalizedFullPathId()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        IFileInfo fileInfo = fileProvider.GetFileInfo(compiled.RelativePath);

        String id = await loader.LoadAsync(fileInfo);

        Assert.AreEqual(Path.GetFullPath(compiled.DllPath), id);
        Assert.AreEqual(1, loader.Plugins.Count);

        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        Assert.AreEqual(id, context.Id);
        Type pluginType = context.Types.Single();
        Assert.AreEqual("SimplePlugin", pluginType.Name);

        // Shared contract retains type identity across AssemblyLoadContext boundary
        Object instance = context.Provider.GetRequiredService(pluginType);
        Assert.IsInstanceOfType<ITestPlugin>(instance);
        Assert.AreEqual("Simple", ((ITestPlugin)instance).Name);
    }

    [TestMethod]
    public async Task LoadAsync_FileWithoutPhysicalPath_ThrowsArgumentException()
    {
        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        IFileInfo nonPhysicalFile = new NonPhysicalFileInfo("Virtual.dll");

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => loader.LoadAsync(nonPhysicalFile));
        Assert.AreEqual(0, loader.Plugins.Count);
    }

    [TestMethod]
    public async Task LoadAsync_AssemblyWithNoContractImplementations_ThrowsAndDoesNotRegister()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(NoContractPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath)));
        Assert.AreEqual(0, loader.Plugins.Count);
    }

    [TestMethod]
    public async Task LoadAsync_OnlyAbstractAndNonPublicContractTypes_ThrowsInvalidOperationException()
    {
        const String source = """
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public abstract class AbstractPlugin : ITestPlugin
            {
                public abstract string Name { get; }
            }

            internal sealed class InternalPlugin : ITestPlugin
            {
                public string Name => "Internal";
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(source);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath)));
        Assert.AreEqual(0, loader.Plugins.Count);
    }

    [TestMethod]
    public async Task ScanAsync_RootDirectory_LoadsAllSubdirectoriesAndSkipsInvalidDlls()
    {
        using TestPluginWorkspace workspace = new();
        workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "PluginA", assemblyName: "PluginA");
        workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "PluginB", assemblyName: "PluginB");
        workspace.CompilePlugin(NoContractPluginSource, subdirectory: "NotAPlugin", assemblyName: "NotAPlugin");
        workspace.WriteInvalidDll("Broken", "Corrupt.dll");

        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.ScanAsync(fileProvider);

        Assert.AreEqual(2, loader.Plugins.Count);
    }

    [TestMethod]
    public async Task ScanAsync_SubpathDoesNotExist_ThrowsInvalidOperationException()
    {
        using TestPluginWorkspace workspace = new();
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => loader.ScanAsync(fileProvider, "MissingSubdirectory"));
    }

    [TestMethod]
    public async Task ScanAsync_WithDepsJson_PrefersEntryPointDllsAndSkipsOtherDlls()
    {
        using TestPluginWorkspace workspace = new();
        // Entry-point assembly has matching .deps.json
        CompiledPlugin entryPoint = workspace.CompilePlugin(
            TestPluginSources.SimplePlugin,
            subdirectory: "PublishedPlugin",
            assemblyName: "EntryPointPlugin",
            writeDepsJson: true);

        // Another DLL in the same folder WITHOUT a .deps.json should NOT be probed as a plugin
        workspace.CompilePlugin(
            TestPluginSources.SimplePlugin,
            subdirectory: "PublishedPlugin",
            assemblyName: "SidecarDependency",
            writeDepsJson: false);

        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.ScanAsync(fileProvider, "PublishedPlugin");

        Assert.AreEqual(1, loader.Plugins.Count);
        Assert.AreEqual(Path.GetFullPath(entryPoint.DllPath), loader.Plugins.Single().Id);
    }

    [TestMethod]
    public async Task UnloadAsync_LoadedPlugin_RemovesFromRegistryDisposesServicesAndUnloadsContext()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(DisposableServicesPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider(
            services => services.AddSingleton(recorder),
            options => options.ForwardHostService<TestEventRecorder>());

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        // Materialize the singletons inside the plugin container so disposal runs on them
        Type syncType = context.Context.Assemblies.SelectMany(a => a.GetExportedTypes()).Single(t => t.Name == "SyncDisposableService");
        Type asyncType = context.Context.Assemblies.SelectMany(a => a.GetExportedTypes()).Single(t => t.Name == "AsyncDisposableService");
        _ = context.Provider.GetRequiredService(syncType);
        _ = context.Provider.GetRequiredService(asyncType);

        await loader.UnloadAsync(id);

        Assert.AreEqual(0, loader.Plugins.Count);
        CollectionAssert.Contains(recorder.Events.ToList(), "SyncDisposed");
        CollectionAssert.Contains(recorder.Events.ToList(), "AsyncDisposed");
    }

    [TestMethod]
    public async Task UnloadAsync_UnknownId_ThrowsInvalidOperationException()
    {
        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => loader.UnloadAsync("does-not-exist"));
    }

    [TestMethod]
    public async Task LifecycleHandlers_RunInSubscriptionOrderOnLoadAndReverseOrderOnUnload()
    {
        ConcurrentQueue<String> log = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "OrderPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        using IDisposable sub1 = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>("H1", log));
        using IDisposable sub2 = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>("H2", log));
        using IDisposable sub3 = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>("H3", log));

        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        await loader.UnloadAsync(id);

        String[] expected =
        [
            "H1:Loaded:OrderPlugin.dll",
            "H2:Loaded:OrderPlugin.dll",
            "H3:Loaded:OrderPlugin.dll",
            "H3:Unloading:OrderPlugin.dll",
            "H2:Unloading:OrderPlugin.dll",
            "H1:Unloading:OrderPlugin.dll",
        ];
        CollectionAssert.AreEqual(expected, log.ToArray());
    }

    [TestMethod]
    public async Task Subscribe_UnsubscribeIsIdempotentAndDoesNotReplayAlreadyLoadedPlugins()
    {
        ConcurrentQueue<String> log = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin first = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "First", assemblyName: "First");
        CompiledPlugin second = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "Second", assemblyName: "Second");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(first.RelativePath));

        RecordingLifecycleHandler<ITestPlugin> handler = new("H1", log);
        IDisposable subscription = loader.Subscribe(handler);

        // Already-loaded plugin is not replayed; caller catches up via loader.Plugins
        Assert.AreEqual(0, handler.LoadedPlugins.Count);
        Assert.AreEqual(1, loader.Plugins.Count);

        subscription.Dispose();
        subscription.Dispose(); // idempotent

        await loader.LoadAsync(fileProvider.GetFileInfo(second.RelativePath));
        Assert.AreEqual(0, handler.LoadedPlugins.Count);
    }

    [TestMethod]
    public async Task LifecycleHandler_ThrowingException_IsIsolatedAndDoesNotAbortOperation()
    {
        ConcurrentQueue<String> log = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "FaultTest");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        using IDisposable throwingSub = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>(
            "Faulty",
            log,
            onLoaded: (_, _) => throw new InvalidOperationException("Load handler boom"),
            onUnloading: (_, _) => throw new InvalidOperationException("Unload handler boom")));
        using IDisposable healthySub = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>("Healthy", log));

        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        Assert.AreEqual(1, loader.Plugins.Count);

        await loader.UnloadAsync(id);
        Assert.AreEqual(0, loader.Plugins.Count);

        String[] expected =
        [
            "Faulty:Loaded:FaultTest.dll",
            "Healthy:Loaded:FaultTest.dll",
            "Healthy:Unloading:FaultTest.dll",
            "Faulty:Unloading:FaultTest.dll",
        ];
        CollectionAssert.AreEqual(expected, log.ToArray());
    }

    [TestMethod]
    public async Task LoadAsync_SameFileTwice_ReloadsByTearingDownOldBeforeAnnouncingReplacement()
    {
        ConcurrentQueue<String> log = new();
        List<IPluginContext<ITestPlugin>> seenLoaded = [];
        List<IPluginContext<ITestPlugin>> seenUnloading = [];

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "ReloadPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        using IDisposable sub = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>(
            "H",
            log,
            onLoaded: (ctx, _) =>
            {
                seenLoaded.Add(ctx);
                return ValueTask.CompletedTask;
            },
            onUnloading: (ctx, _) =>
            {
                seenUnloading.Add(ctx);
                return ValueTask.CompletedTask;
            }));

        IFileInfo fileInfo = fileProvider.GetFileInfo(compiled.RelativePath);
        String firstId = await loader.LoadAsync(fileInfo);
        String secondId = await loader.LoadAsync(fileInfo);

        Assert.AreEqual(firstId, secondId);
        Assert.AreEqual(1, loader.Plugins.Count);
        Assert.AreEqual(2, seenLoaded.Count);
        Assert.AreEqual(1, seenUnloading.Count);
        Assert.AreSame(seenLoaded[0], seenUnloading[0]);
        Assert.AreNotSame(seenLoaded[0], seenLoaded[1]);
        Assert.AreSame(seenLoaded[1], loader.Plugins.Single());

        String[] expected =
        [
            "H:Loaded:ReloadPlugin.dll",
            "H:Unloading:ReloadPlugin.dll",
            "H:Loaded:ReloadPlugin.dll",
        ];
        CollectionAssert.AreEqual(expected, log.ToArray());
    }

    [TestMethod]
    public async Task ConcurrentLoadOperations_AreSerializedSoHandlersNeverOverlap()
    {
        Int32 activeHandlers = 0;
        Int32 maxObservedConcurrency = 0;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin pluginA = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "A", assemblyName: "ConcurrentA");
        CompiledPlugin pluginB = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "B", assemblyName: "ConcurrentB");
        CompiledPlugin pluginC = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "C", assemblyName: "ConcurrentC");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using ServiceProvider provider = CreateHostProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        using IDisposable sub = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>(
            "Gate",
            onLoaded: async (_, ct) =>
            {
                Int32 current = Interlocked.Increment(ref activeHandlers);
                Interlocked.Exchange(ref maxObservedConcurrency, Math.Max(maxObservedConcurrency, current));
                await Task.Delay(30, ct);
                Interlocked.Decrement(ref activeHandlers);
            }));

        await Task.WhenAll(
            loader.LoadAsync(fileProvider.GetFileInfo(pluginA.RelativePath)),
            loader.LoadAsync(fileProvider.GetFileInfo(pluginB.RelativePath)),
            loader.LoadAsync(fileProvider.GetFileInfo(pluginC.RelativePath)));

        Assert.AreEqual(3, loader.Plugins.Count);
        Assert.AreEqual(1, maxObservedConcurrency);
    }

    [TestMethod]
    public async Task AddPluginLoader_MultipleContractsAndDuplicateRegistrations_ExposedViaNonGenericEnumerable()
    {
        using TestPluginWorkspace workspace = new();
        workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "Primary", assemblyName: "Primary");
        workspace.CompilePlugin(TestPluginSources.SecondaryPlugin, subdirectory: "Secondary", assemblyName: "Secondary");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration);
        services.AddPluginLoader<ITestPlugin>(configuration); // duplicate should be ignored
        services.AddPluginLoader<ISecondaryTestPlugin>(configuration);

        using ServiceProvider provider = services.BuildServiceProvider();

        List<IPluginLoader> allLoaders = provider.GetServices<IPluginLoader>().ToList();
        Assert.AreEqual(2, allLoaders.Count);

        foreach (IPluginLoader genericLoader in allLoaders)
        {
            await genericLoader.ScanAsync(fileProvider);
        }

        IPluginLoader<ITestPlugin> primaryLoader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        IPluginLoader<ISecondaryTestPlugin> secondaryLoader = provider.GetRequiredService<IPluginLoader<ISecondaryTestPlugin>>();

        Assert.AreEqual(1, primaryLoader.Plugins.Count);
        Assert.AreEqual(1, secondaryLoader.Plugins.Count);
    }

    [TestMethod]
    public async Task CustomInfrastructureFactories_RegisteredBeforeAddPluginLoader_OverrideDefaults()
    {
        TrackingTypeDiscoverer customDiscoverer = new();

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        using ServiceProvider provider = CreateHostProvider(services =>
        {
            services.AddSingleton<IPluginTypeDiscoverer<ITestPlugin>>(customDiscoverer);
        });

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Assert.AreEqual(1, customDiscoverer.DiscoverCalls);
    }

    [TestMethod]
    public async Task DisposeAsync_ServiceProvider_TearsDownRemainingPluginsOnceAndRejectsSubsequentOperations()
    {
        TestEventRecorder recorder = new();
        ConcurrentQueue<String> lifecycleLog = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(DisposableServicesPluginSource, assemblyName: "DisposeAsyncPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        ServiceProvider provider = CreateHostProvider(
            services => services.AddSingleton(recorder),
            options => options.ForwardHostService<TestEventRecorder>());

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        // Also resolve via the non-generic forwarding registration so DI tracks both descriptors for disposal
        IPluginLoader nonGenericLoader = provider.GetServices<IPluginLoader>().Single();
        Assert.AreSame(loader, nonGenericLoader);

        using IDisposable subscription = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>("H", lifecycleLog));

        IFileInfo fileInfo = fileProvider.GetFileInfo(compiled.RelativePath);
        String id = await loader.LoadAsync(fileInfo);

        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        Type syncType = context.Context.Assemblies.SelectMany(a => a.GetExportedTypes()).Single(t => t.Name == "SyncDisposableService");
        Type asyncType = context.Context.Assemblies.SelectMany(a => a.GetExportedTypes()).Single(t => t.Name == "AsyncDisposableService");
        _ = context.Provider.GetRequiredService(syncType);
        _ = context.Provider.GetRequiredService(asyncType);

        await provider.DisposeAsync();
        await ((IAsyncDisposable)loader).DisposeAsync(); // idempotent

        Assert.AreEqual(0, loader.Plugins.Count);
        Assert.AreEqual(1, lifecycleLog.Count(e => e == "H:Unloading:DisposeAsyncPlugin.dll"));
        Assert.AreEqual(1, recorder.Events.Count(e => e == "SyncDisposed"));
        Assert.AreEqual(1, recorder.Events.Count(e => e == "AsyncDisposed"));

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => loader.LoadAsync(fileInfo));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => loader.UnloadAsync(id));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => loader.ScanAsync(fileProvider));
    }

    [TestMethod]
    public async Task Dispose_SyncServiceProvider_TearsDownRemainingPluginsOnceAndRejectsSubsequentOperations()
    {
        TestEventRecorder recorder = new();
        ConcurrentQueue<String> lifecycleLog = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(DisposableServicesPluginSource, assemblyName: "DisposeSyncPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        ServiceProvider provider = CreateHostProvider(
            services => services.AddSingleton(recorder),
            options => options.ForwardHostService<TestEventRecorder>());

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        _ = provider.GetServices<IPluginLoader>().ToList();

        using IDisposable subscription = loader.Subscribe(new RecordingLifecycleHandler<ITestPlugin>("H", lifecycleLog));

        IFileInfo fileInfo = fileProvider.GetFileInfo(compiled.RelativePath);
        String id = await loader.LoadAsync(fileInfo);

        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        Type syncType = context.Context.Assemblies.SelectMany(a => a.GetExportedTypes()).Single(t => t.Name == "SyncDisposableService");
        Type asyncType = context.Context.Assemblies.SelectMany(a => a.GetExportedTypes()).Single(t => t.Name == "AsyncDisposableService");
        _ = context.Provider.GetRequiredService(syncType);
        _ = context.Provider.GetRequiredService(asyncType);

        provider.Dispose();
        ((IDisposable)loader).Dispose(); // idempotent

        Assert.AreEqual(0, loader.Plugins.Count);
        Assert.AreEqual(1, lifecycleLog.Count(e => e == "H:Unloading:DisposeSyncPlugin.dll"));
        Assert.AreEqual(1, recorder.Events.Count(e => e == "SyncDisposed"));
        Assert.AreEqual(1, recorder.Events.Count(e => e == "AsyncDisposed"));

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => loader.LoadAsync(fileInfo));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => loader.UnloadAsync(id));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => loader.ScanAsync(fileProvider));
    }

    [TestMethod]
    public async Task ArgumentGuards_ThrowOnNullOrWhitespaceArguments()
    {
        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => loader.LoadAsync(null!));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => loader.UnloadAsync(String.Empty));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => loader.UnloadAsync("   "));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => loader.ScanAsync(null!));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => loader.ScanAsync(new NullFileProvider(), null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => loader.TryGetPlugin(null!, out _));
        Assert.ThrowsExactly<ArgumentException>(() => loader.TryGetPlugin(String.Empty, out _));
        Assert.ThrowsExactly<ArgumentException>(() => loader.TryGetPlugin("   ", out _));
    }

    [TestMethod]
    public async Task AddPluginLoader_WithoutExplicitConfiguration_ResolvesAndComposesRepeatedCallbacks()
    {
        Boolean firstCallbackInvoked = false;
        Boolean secondCallbackInvoked = false;

        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(_ => firstCallbackInvoked = true);
        services.AddPluginLoader<ITestPlugin>(_ => secondCallbackInvoked = true);

        await using ServiceProvider provider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        Assert.IsNotNull(loader);
        Assert.IsTrue(firstCallbackInvoked);
        Assert.IsTrue(secondCallbackInvoked);
    }

    [TestMethod]
    public async Task TryGetPlugin_ReturnsLoadedContextAndFalseAfterUnloadOrForUnknownId()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "TryGetPluginTest");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        Assert.IsFalse(loader.TryGetPlugin("missing-id", out IPluginContext<ITestPlugin>? missing));
        Assert.IsNull(missing);

        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Assert.IsTrue(loader.TryGetPlugin(id, out IPluginContext<ITestPlugin>? loaded));
        Assert.AreSame(loader.Plugins.Single(), loaded);

        await loader.UnloadAsync(id);

        Assert.IsFalse(loader.TryGetPlugin(id, out IPluginContext<ITestPlugin>? afterUnload));
        Assert.IsNull(afterUnload);
    }

    [TestMethod]
    public async Task LoadAsync_PopulatesEntryAssemblySourceFileAndLoadedAt_AndUnloadAllAsyncClearsAllPlugins()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin first = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "Meta1", assemblyName: "MetaPluginOne");
        CompiledPlugin second = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "Meta2", assemblyName: "MetaPluginTwo");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        IFileInfo firstFile = fileProvider.GetFileInfo(first.RelativePath);
        DateTimeOffset before = DateTimeOffset.UtcNow;
        String firstId = await loader.LoadAsync(firstFile);
        await loader.LoadAsync(fileProvider.GetFileInfo(second.RelativePath));
        DateTimeOffset after = DateTimeOffset.UtcNow;

        Assert.IsTrue(loader.TryGetPlugin(firstId, out IPluginContext<ITestPlugin>? context));
        Assert.AreEqual("MetaPluginOne", context.EntryAssembly.GetName().Name);
        Assert.AreSame(firstFile, context.SourceFile);
        Assert.IsTrue(context.LoadedAt >= before && context.LoadedAt <= after);
        Assert.AreEqual(2, loader.Plugins.Count);

        await loader.UnloadAllAsync();
        Assert.AreEqual(0, loader.Plugins.Count);
    }

    [TestMethod]
    public async Task ScanAsync_NonExistentRootDirectory_ThrowsInvalidOperationException()
    {
        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => loader.ScanAsync(new NullFileProvider()));
    }

    [TestMethod]
    public async Task ScanAsync_WhenCanceledDuringLoad_PropagatesOperationCanceledException()
    {
        using TestPluginWorkspace workspace = new();
        workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "CancelPlugin", assemblyName: "CancelPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        using CancellationTokenSource cts = new();
        using ServiceProvider provider = CreateHostProvider(services =>
        {
            services.AddSingleton<IPluginTypeDiscoverer<ITestPlugin>>(new CancelingTypeDiscoverer(cts));
        });

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => loader.ScanAsync(fileProvider, "CancelPlugin", cts.Token));
    }

    [TestMethod]
    public async Task ScanAsync_VirtualFileProviderWithSameFileNameInDifferentSubpaths_AssignsDistinctIds()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin first = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "PluginA", assemblyName: "SameName");
        CompiledPlugin second = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "PluginB", assemblyName: "SameName");

        Byte[] firstBytes = File.ReadAllBytes(first.DllPath);
        Byte[] secondBytes = File.ReadAllBytes(second.DllPath);

        VirtualFileProvider virtualProvider = new(new Dictionary<String, (String Name, Byte[] Bytes)[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["PluginA"] = [("SameName.dll", firstBytes)],
            ["PluginB"] = [("SameName.dll", secondBytes)],
        });

        using ServiceProvider provider = CreateHostProvider(services =>
        {
            services.UseInMemoryPluginLoading(loadSymbols: false);
        });

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.ScanAsync(virtualProvider);

        Assert.AreEqual(2, loader.Plugins.Count);
        String[] ids = loader.Plugins.Select(p => p.Id).Order(StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "PluginA/SameName.dll", "PluginB/SameName.dll" }, ids);
    }

    [TestMethod]
    public async Task LoadAsync_Reload_TearsDownPreviousBeforePublishingReplacement()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "ReloadOrderPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        IFileInfo fileInfo = fileProvider.GetFileInfo(compiled.RelativePath);

        using ServiceProvider provider = CreateHostProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        Int32? countDuringUnload = null;
        Int32? countDuringReplacementLoad = null;
        IPluginContext<ITestPlugin>? initialContext = null;
        IPluginContext<ITestPlugin>? replacementContext = null;
        Boolean isReload = false;

        using IDisposable sub = loader.Subscribe(new ObservingLifecycleHandler(
            onLoaded: plugin =>
            {
                if (!isReload)
                {
                    initialContext = plugin;
                }
                else
                {
                    countDuringReplacementLoad = loader.Plugins.Count;
                    replacementContext = plugin;
                }
            },
            onUnloading: _ =>
            {
                countDuringUnload = loader.Plugins.Count;
            }));

        await loader.LoadAsync(fileInfo);
        Assert.IsNotNull(initialContext);

        isReload = true;
        await loader.LoadAsync(fileInfo);

        Assert.AreEqual(0, countDuringUnload, "Replacement must not be visible in loader.Plugins during OnUnloadingAsync.");
        Assert.AreEqual(1, countDuringReplacementLoad, "Replacement must be visible in loader.Plugins during OnLoadedAsync.");
        Assert.IsNotNull(replacementContext);
        Assert.AreNotSame(initialContext, replacementContext);
        Assert.AreEqual(1, loader.Plugins.Count);
    }

    [TestMethod]
    public async Task LoadAsync_ConcurrentSameFile_SerializesCreatePluginContextPerId()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "ConcurrentSameFile");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        IFileInfo fileInfo = fileProvider.GetFileInfo(compiled.RelativePath);

        ConcurrencyTrackingTypeDiscoverer discoverer = new();
        using ServiceProvider provider = CreateHostProvider(services =>
        {
            services.AddSingleton<IPluginTypeDiscoverer<ITestPlugin>>(discoverer);
        });

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        Task<String> first = loader.LoadAsync(fileInfo);
        Task<String> second = loader.LoadAsync(fileInfo);
        String[] ids = await Task.WhenAll(first, second);

        Assert.AreEqual(ids[0], ids[1]);
        Assert.AreEqual(2, discoverer.TotalCalls);
        Assert.AreEqual(1, discoverer.MaxConcurrency, "Concurrent loads for the same plugin ID must be serialized.");
        Assert.AreEqual(1, loader.Plugins.Count);
    }

    private sealed class ObservingLifecycleHandler(
        Action<IPluginContext<ITestPlugin>> onLoaded,
        Action<IPluginContext<ITestPlugin>> onUnloading) : IPluginLifecycleHandler<ITestPlugin>
    {
        public ValueTask OnLoadedAsync(IPluginContext<ITestPlugin> pluginContext, CancellationToken cancellationToken)
        {
            onLoaded(pluginContext);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnUnloadingAsync(IPluginContext<ITestPlugin> pluginContext, CancellationToken cancellationToken)
        {
            onUnloading(pluginContext);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ConcurrencyTrackingTypeDiscoverer : IPluginTypeDiscoverer<ITestPlugin>
    {
        private Int32 _active;
        private Int32 _maxConcurrency;
        private Int32 _totalCalls;

        public Int32 MaxConcurrency => Volatile.Read(ref _maxConcurrency);
        public Int32 TotalCalls => Volatile.Read(ref _totalCalls);

        public IReadOnlyCollection<Type> Discover(AssemblyLoadContext assemblyLoadContext)
        {
            Interlocked.Increment(ref _totalCalls);
            Int32 current = Interlocked.Increment(ref _active);
            try
            {
                Int32 snapshot;
                while (current > (snapshot = Volatile.Read(ref _maxConcurrency)))
                {
                    if (Interlocked.CompareExchange(ref _maxConcurrency, current, snapshot) == snapshot)
                        break;
                }

                Thread.Sleep(50);

                return assemblyLoadContext.Assemblies
                    .SelectMany(a => a.GetExportedTypes())
                    .Where(t => typeof(ITestPlugin).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })
                    .ToList();
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private sealed class CancelingTypeDiscoverer(CancellationTokenSource cts) : IPluginTypeDiscoverer<ITestPlugin>
    {
        public IReadOnlyCollection<Type> Discover(AssemblyLoadContext assemblyLoadContext)
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }
    }

    private sealed class VirtualFileProvider(Dictionary<String, (String Name, Byte[] Bytes)[]> directories) : IFileProvider
    {
        public IDirectoryContents GetDirectoryContents(String subpath)
        {
            if (String.IsNullOrEmpty(subpath))
            {
                IFileInfo[] dirs = directories.Keys.Select(k => (IFileInfo)new VirtualDirectoryInfo(k)).ToArray();
                return new VirtualDirectoryContents(dirs);
            }

            if (directories.TryGetValue(subpath, out (String Name, Byte[] Bytes)[]? files))
            {
                IFileInfo[] items = files.Select(f => (IFileInfo)new InMemoryFileInfo(f.Name, f.Bytes)).ToArray();
                return new VirtualDirectoryContents(items);
            }

            return NotFoundDirectoryContents.Singleton;
        }

        public IFileInfo GetFileInfo(String subpath) => new NotFoundFileInfo(subpath);
        public IChangeToken Watch(String filter) => NullChangeToken.Singleton;
    }

    private sealed class VirtualDirectoryContents(IFileInfo[] entries) : IDirectoryContents
    {
        public Boolean Exists => true;
        public IEnumerator<IFileInfo> GetEnumerator() => ((IEnumerable<IFileInfo>)entries).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => entries.GetEnumerator();
    }

    private sealed class VirtualDirectoryInfo(String name) : IFileInfo
    {
        public Boolean Exists => true;
        public Int64 Length => -1;
        public String? PhysicalPath => null;
        public String Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public Boolean IsDirectory => true;
        public Stream CreateReadStream() => throw new InvalidOperationException();
    }

    private sealed class NonPhysicalFileInfo(String name) : IFileInfo
    {
        public Boolean Exists => true;
        public Int64 Length => 0;
        public String? PhysicalPath => null;
        public String Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public Boolean IsDirectory => false;
        public Stream CreateReadStream() => Stream.Null;
    }

    private sealed class TrackingTypeDiscoverer : IPluginTypeDiscoverer<ITestPlugin>
    {
        public Int32 DiscoverCalls { get; private set; }

        public IReadOnlyCollection<Type> Discover(AssemblyLoadContext assemblyLoadContext)
        {
            DiscoverCalls++;
            return assemblyLoadContext.Assemblies
                .SelectMany(a => a.GetExportedTypes())
                .Where(t => typeof(ITestPlugin).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })
                .ToList();
        }
    }
}

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginLoadContextStrategyTests
{
    private const String SiblingLibrarySource = """
        public static class SiblingHelper
        {
            public static string GetGreeting() => "HelloFromSibling";
        }
        """;

    private const String PluginUsingSiblingSource = """
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class SiblingDependentPlugin : ITestPlugin
        {
            public string Name => SiblingHelper.GetGreeting();
        }
        """;

    [TestMethod]
    public async Task InMemoryLoading_WithPdbAndSiblingDependency_LoadsExecutesAndAllowsImmediateFolderDeletion()
    {
        using TestPluginWorkspace workspace = new();
        const String pluginSubdir = "InMemoryWithDep";

        // Compile sibling dependency + PDB first, then entry plugin + PDB referencing the sibling
        CompiledPlugin sibling = workspace.CompilePlugin(
            SiblingLibrarySource,
            subdirectory: pluginSubdir,
            assemblyName: "InMemorySiblingDep",
            emitPdb: true);

        CompiledPlugin entry = workspace.CompilePlugin(
            PluginUsingSiblingSource,
            subdirectory: pluginSubdir,
            assemblyName: "InMemoryEntryPlugin",
            extraReferencePaths: [sibling.DllPath],
            emitPdb: true);

        String pluginDirectory = Path.GetDirectoryName(entry.DllPath)!;
        Assert.IsTrue(File.Exists(Path.ChangeExtension(entry.DllPath, ".pdb")));
        Assert.IsTrue(File.Exists(Path.ChangeExtension(sibling.DllPath, ".pdb")));

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration, options => options.UseInMemoryLoading(loadSymbols: true));

        await using ServiceProvider provider = services.BuildServiceProvider();
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        String id = await loader.LoadAsync(fileProvider.GetFileInfo(entry.RelativePath));

        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        Type pluginType = context.Types.Single();
        ITestPlugin instance = (ITestPlugin)context.Provider.GetRequiredService(pluginType);

        Assert.AreEqual("HelloFromSibling", instance.Name);
        Assert.AreEqual(String.Empty, pluginType.Assembly.Location, "In-memory loaded assemblies should not have a disk location.");

        // Original plugin folder (both entry + sibling DLLs and PDBs) must be deletable immediately, even while loaded
        Directory.Delete(pluginDirectory, recursive: true);
        Assert.IsFalse(Directory.Exists(pluginDirectory));

        await loader.UnloadAsync(id);
        Assert.AreEqual(0, loader.Plugins.Count);
    }

    [TestMethod]
    public async Task InMemoryLoading_VirtualNonPhysicalFileInfo_LoadsFromStream()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "VirtualStreamPlugin");
        Byte[] dllBytes = await File.ReadAllBytesAsync(compiled.DllPath);

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.UseInMemoryPluginLoading();
        services.AddPluginLoader<ITestPlugin>(configuration);

        await using ServiceProvider provider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        IFileInfo virtualFile = new InMemoryFileInfo("VirtualStreamPlugin.dll", dllBytes);
        String id = await loader.LoadAsync(virtualFile);

        Assert.AreEqual("VirtualStreamPlugin.dll", id);
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        ITestPlugin instance = (ITestPlugin)context.Provider.GetRequiredService(context.Types.Single());
        Assert.AreEqual("Simple", instance.Name);
    }

    [TestMethod]
    public async Task ShadowCopyLoading_WithSiblingDependencySubdirectoryAndReadOnlyFile_AllowsImmediateFolderDeletionAndCleansUpOnDispose()
    {
        using TestPluginWorkspace workspace = new();
        String shadowRoot = Path.Combine(Path.GetTempPath(), "MaurenShadowTests", Guid.NewGuid().ToString("N"));
        const String pluginSubdir = "ShadowWithDep";

        try
        {
            CompiledPlugin sibling = workspace.CompilePlugin(
                SiblingLibrarySource,
                subdirectory: pluginSubdir,
                assemblyName: "ShadowSiblingDep");

            CompiledPlugin entry = workspace.CompilePlugin(
                PluginUsingSiblingSource,
                subdirectory: pluginSubdir,
                assemblyName: "ShadowEntryPlugin",
                extraReferencePaths: [sibling.DllPath]);

            String pluginDirectory = Path.GetDirectoryName(entry.DllPath)!;
            String nestedDir = Path.Combine(pluginDirectory, "runtimes", "win-x64", "native");
            Directory.CreateDirectory(nestedDir);
            String nestedAsset = Path.Combine(nestedDir, "marker.txt");
            await File.WriteAllTextAsync(nestedAsset, "native-marker");

            // Mark a file read-only to verify shadow copy strips ReadOnly so shadow cleanup succeeds
            File.SetAttributes(nestedAsset, File.GetAttributes(nestedAsset) | FileAttributes.ReadOnly);

            IConfiguration configuration = new ConfigurationBuilder().Build();
            ServiceCollection services = new();
            services.AddPluginLoader<ITestPlugin>(configuration, options =>
            {
                options.UseShadowCopying(shadow => shadow.BaseDirectory = shadowRoot);
            });

            ServiceProvider provider = services.BuildServiceProvider();
            using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

            IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(entry.RelativePath));

            // Plugin ID remains the canonical original path
            Assert.AreEqual(Path.GetFullPath(entry.DllPath), id);

            String shadowEntryLocation = ExecuteAndGetLocation(loader);
            String shadowPluginDir = Path.GetDirectoryName(shadowEntryLocation)!;

            Assert.IsTrue(
                shadowEntryLocation.StartsWith(Path.GetFullPath(shadowRoot), StringComparison.OrdinalIgnoreCase),
                $"Expected shadow-copied assembly location under '{shadowRoot}', got '{shadowEntryLocation}'.");
            Assert.IsTrue(File.Exists(Path.Combine(shadowPluginDir, "runtimes", "win-x64", "native", "marker.txt")));

            // Clear read-only on original marker and delete original plugin folder immediately while still loaded
            File.SetAttributes(nestedAsset, FileAttributes.Normal);
            Directory.Delete(pluginDirectory, recursive: true);
            Assert.IsFalse(Directory.Exists(pluginDirectory));

            await loader.UnloadAsync(id);

            // Encourage GC so the collectible shadow ALC releases its mapped DLLs before session disposal
            for (Int32 i = 0; i < 10; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            await provider.DisposeAsync();

            Assert.IsFalse(Directory.Exists(shadowPluginDir), "Expected shadow-copied plugin directory to be cleaned up.");
            Assert.AreEqual(0, Directory.Exists(shadowRoot) ? Directory.GetDirectories(shadowRoot).Length : 0,
                "Expected per-session shadow directory to be removed on factory disposal.");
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
    public async Task ShadowCopyLoading_BaseDirectoryInsidePluginFolder_DoesNotRecurseInfinitely()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin entry = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "NestedShadowPlugin", assemblyName: "NestedShadow");
        String pluginDirectory = Path.GetDirectoryName(entry.DllPath)!;
        String nestedShadowRoot = Path.Combine(pluginDirectory, ".shadow");

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.UseShadowCopying(shadow => shadow.BaseDirectory = nestedShadowRoot);
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        String id = await loader.LoadAsync(fileProvider.GetFileInfo(entry.RelativePath));

        Assert.AreEqual(1, loader.Plugins.Count);
        await loader.UnloadAsync(id);
    }

    [TestMethod]
    public void ShadowCopyLoading_LoadAfterDispose_ThrowsObjectDisposedException()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin entry = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "DisposedShadowPlugin", assemblyName: "DisposedShadow");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        String shadowRoot = Path.Combine(Path.GetTempPath(), "MaurenDisposedShadowTests", Guid.NewGuid().ToString("N"));

        try
        {
            ShadowCopyPluginLoadContextFactory factory = new(new ShadowCopyOptions { BaseDirectory = shadowRoot });
            factory.Dispose();
            factory.Dispose(); // Idempotent

            Assert.ThrowsExactly<ObjectDisposedException>(() => factory.Load(fileProvider.GetFileInfo(entry.RelativePath)));
            Assert.IsFalse(Directory.Exists(shadowRoot), "Load after Dispose must not recreate shadow directories.");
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
    public void ShadowCopyLoading_CleanStaleSessionsOnStartup_PrunesOnlyTerminatedProcessSessions()
    {
        String shadowRoot = Path.Combine(Path.GetTempPath(), "MaurenStaleShadowTests", Guid.NewGuid().ToString("N"));
        String staleDir = Path.Combine(shadowRoot, $"99999999_{Guid.NewGuid():N}");
        String currentPidDir = Path.Combine(shadowRoot, $"{Environment.ProcessId}_{Guid.NewGuid():N}");
        String unrelatedDir = Path.Combine(shadowRoot, "custom_folder");

        Directory.CreateDirectory(staleDir);
        Directory.CreateDirectory(currentPidDir);
        Directory.CreateDirectory(unrelatedDir);

        try
        {
            // Default (false) leaves stale directory untouched
            using (ShadowCopyPluginLoadContextFactory defaultFactory = new(new ShadowCopyOptions
            {
                BaseDirectory = shadowRoot,
                CleanStaleSessionsOnStartup = false,
            }))
            {
                Assert.IsTrue(Directory.Exists(staleDir));
            }

            // Opt-in (true) removes only terminated-process session directory
            using (ShadowCopyPluginLoadContextFactory cleanupFactory = new(new ShadowCopyOptions
            {
                BaseDirectory = shadowRoot,
                CleanStaleSessionsOnStartup = true,
            }))
            {
                Assert.IsFalse(Directory.Exists(staleDir), "Expected stale session directory to be pruned.");
                Assert.IsTrue(Directory.Exists(currentPidDir), "Expected current-process session directory to be preserved.");
                Assert.IsTrue(Directory.Exists(unrelatedDir), "Expected unrelated directory to be preserved.");
            }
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
    public async Task ShadowCopyLoading_CopySubdirectoriesFalse_OmitsSubdirectories()
    {
        using TestPluginWorkspace workspace = new();
        String shadowRoot = Path.Combine(Path.GetTempPath(), "MaurenNoSubdirShadowTests", Guid.NewGuid().ToString("N"));

        try
        {
            CompiledPlugin entry = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "NoSubdirPlugin", assemblyName: "NoSubdirShadow");
            String pluginDirectory = Path.GetDirectoryName(entry.DllPath)!;
            String nestedDir = Path.Combine(pluginDirectory, "assets");
            Directory.CreateDirectory(nestedDir);
            await File.WriteAllTextAsync(Path.Combine(nestedDir, "ignore.txt"), "skip");

            IConfiguration configuration = new ConfigurationBuilder().Build();
            ServiceCollection services = new();
            services.AddPluginLoader<ITestPlugin>(configuration, options =>
            {
                options.UseShadowCopying(shadow =>
                {
                    shadow.BaseDirectory = shadowRoot;
                    shadow.CopySubdirectories = false;
                });
            });

            await using ServiceProvider provider = services.BuildServiceProvider();
            using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

            IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(entry.RelativePath));

            String shadowEntryLocation = loader.Plugins.Single().Types.Single().Assembly.Location;
            String shadowPluginDir = Path.GetDirectoryName(shadowEntryLocation)!;
            Assert.IsFalse(Directory.Exists(Path.Combine(shadowPluginDir, "assets")),
                "Subdirectories must not be copied when CopySubdirectories is false.");

            await loader.UnloadAsync(id);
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
    public void ShadowCopyLoading_FailedLoad_CleansUpShadowDirectory()
    {
        String tempRoot = Path.Combine(Path.GetTempPath(), "MaurenFailedShadowSource", Guid.NewGuid().ToString("N"));
        String shadowRoot = Path.Combine(Path.GetTempPath(), "MaurenFailedShadowDest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            String corruptDll = Path.Combine(tempRoot, "Corrupt.dll");
            File.WriteAllText(corruptDll, "not a valid assembly");

            using PhysicalFileProvider fileProvider = new(tempRoot);
            using (ShadowCopyPluginLoadContextFactory factory = new(new ShadowCopyOptions { BaseDirectory = shadowRoot }))
            {
                Assert.ThrowsExactly<BadImageFormatException>(() => factory.Load(fileProvider.GetFileInfo("Corrupt.dll")));

                // The per-plugin shadow folder inside the session directory must be deleted immediately.
                String[] sessionDirs = Directory.GetDirectories(shadowRoot);
                Assert.AreEqual(1, sessionDirs.Length);
                Assert.AreEqual(0, Directory.GetDirectories(sessionDirs[0]).Length,
                    "Failed shadow-copy load must clean up its per-plugin shadow directory.");
            }

            // Disposing the factory removes the session directory as well.
            Assert.AreEqual(0, Directory.Exists(shadowRoot) ? Directory.GetDirectories(shadowRoot).Length : 0,
                "Disposing the factory must remove the session directory.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
            if (Directory.Exists(shadowRoot))
            {
                try { Directory.Delete(shadowRoot, recursive: true); } catch { }
            }
        }
    }

    [TestMethod]
    public async Task GlobalAndPerContractStrategies_CanBeCombinedAcrossContractsRegardlessOfRegistrationOrder()
    {
        using TestPluginWorkspace workspace = new();
        String shadowRoot = Path.Combine(Path.GetTempPath(), "MaurenGlobalShadowTests", Guid.NewGuid().ToString("N"));

        try
        {
            CompiledPlugin primary = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "Primary", assemblyName: "GlobalShadowPrimary");
            CompiledPlugin secondary = workspace.CompilePlugin(TestPluginSources.SecondaryPlugin, subdirectory: "Secondary", assemblyName: "PerContractInMemSecondary");

            IConfiguration configuration = new ConfigurationBuilder().Build();
            ServiceCollection services = new();

            // Register AddPluginLoader FIRST, then override the global default via UseShadowCopyPluginLoading
            services.AddPluginLoader<ITestPlugin>(configuration);
            services.UseShadowCopyPluginLoading(shadow => shadow.BaseDirectory = shadowRoot);

            // Override only ISecondaryTestPlugin to use in-memory loading
            services.AddPluginLoader<ISecondaryTestPlugin>(configuration, options => options.UseInMemoryLoading());

            await using ServiceProvider provider = services.BuildServiceProvider();
            using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

            IPluginLoader<ITestPlugin> primaryLoader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IPluginLoader<ISecondaryTestPlugin> secondaryLoader = provider.GetRequiredService<IPluginLoader<ISecondaryTestPlugin>>();

            await primaryLoader.LoadAsync(fileProvider.GetFileInfo(primary.RelativePath));
            await secondaryLoader.LoadAsync(fileProvider.GetFileInfo(secondary.RelativePath));

            Assembly primaryAssembly = primaryLoader.Plugins.Single().Types.Single().Assembly;
            Assembly secondaryAssembly = secondaryLoader.Plugins.Single().Types.Single().Assembly;

            Assert.IsTrue(
                primaryAssembly.Location.StartsWith(Path.GetFullPath(shadowRoot), StringComparison.OrdinalIgnoreCase),
                $"Expected primary contract to use global shadow-copy strategy under '{shadowRoot}', got '{primaryAssembly.Location}'.");
            Assert.AreEqual(String.Empty, secondaryAssembly.Location,
                "Expected secondary contract to use per-contract in-memory override.");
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
    public async Task CustomLoadContextFactory_GlobalAndPerContractOwnership_RespectedOnLoadAndDispose()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin primary = workspace.CompilePlugin(TestPluginSources.SimplePlugin, subdirectory: "CustomGlobal", assemblyName: "CustomGlobalPlugin");
        CompiledPlugin secondary = workspace.CompilePlugin(TestPluginSources.SecondaryPlugin, subdirectory: "CustomPerContract", assemblyName: "CustomPerContractPlugin");

        TrackingLoadContextFactory callerOwnedFactory = new();

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.UsePluginLoadContextFactory<TrackingLoadContextFactory>();
        services.AddPluginLoader<ITestPlugin>(configuration);
        services.AddPluginLoader<ISecondaryTestPlugin>(configuration, options =>
        {
            options.UseLoadContextFactory(callerOwnedFactory);
        });

        ServiceProvider provider = services.BuildServiceProvider();
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        TrackingLoadContextFactory globalFactory = (TrackingLoadContextFactory)provider.GetRequiredService<IPluginLoadContextFactory>();
        IPluginLoader<ITestPlugin> primaryLoader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();
        IPluginLoader<ISecondaryTestPlugin> secondaryLoader = provider.GetRequiredService<IPluginLoader<ISecondaryTestPlugin>>();

        await primaryLoader.LoadAsync(fileProvider.GetFileInfo(primary.RelativePath));
        await secondaryLoader.LoadAsync(fileProvider.GetFileInfo(secondary.RelativePath));

        Assert.AreEqual(1, globalFactory.LoadCount);
        Assert.AreEqual(1, callerOwnedFactory.LoadCount);

        await provider.DisposeAsync();

        Assert.IsTrue(globalFactory.Disposed, "DI-registered factory should be disposed with ServiceProvider.");
        Assert.IsFalse(callerOwnedFactory.Disposed, "Caller-provided factory passed to UseLoadContextFactory must NOT be disposed by PluginLoader.");
    }

    [TestMethod]
    public async Task CollectibleAssemblyLoadContext_InMemoryPlugin_IsGarbageCollectedAfterUnload()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(TestPluginSources.SimplePlugin, assemblyName: "CollectibleInMemoryPlugin");

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration, options => options.UseInMemoryLoading());

        await using ServiceProvider provider = services.BuildServiceProvider();
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        WeakReference alcWeakRef = await LoadExecuteAndUnloadAsync(loader, fileProvider.GetFileInfo(compiled.RelativePath));

        for (Int32 i = 0; i < 10 && alcWeakRef.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.IsFalse(alcWeakRef.IsAlive, "Expected unloaded collectible AssemblyLoadContext to be garbage collected.");
    }

    [TestMethod]
    public async Task IsolatedMode_SiblingDependencyWithSameNameAsHostAssembly_LoadsPluginCopy()
    {
        const String depSource = """
            public static class SharedNameDep
            {
                public static string Version => "PluginCopy";
            }
            """;

        const String pluginSource = """
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class IsolatedDepPlugin : ITestPlugin
            {
                public string Name => SharedNameDep.Version;
            }
            """;

        using TestPluginWorkspace workspace = new();
        String depName = $"Bug06Dep_{Guid.NewGuid():N}";
        CompiledPlugin hostCopy = workspace.CompilePlugin(
            depSource.Replace("PluginCopy", "HostCopy"),
            subdirectory: "HostCopy",
            assemblyName: depName);
        Assembly hostAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(hostCopy.DllPath);

        CompiledPlugin pluginCopy = workspace.CompilePlugin(
            depSource,
            subdirectory: "PluginDir",
            assemblyName: depName);
        CompiledPlugin plugin = workspace.CompilePlugin(
            pluginSource,
            subdirectory: "PluginDir",
            assemblyName: "IsolatedDepPlugin",
            extraReferencePaths: [pluginCopy.DllPath]);

        PluginAssemblySharingOptions isolatedOptions = new(); // defaults to Isolated
        PluginLoadContextFactory isolatedFactory = new(isolatedOptions);
        PluginLoadContextFactory hostFirstFactory = new(new PluginAssemblySharingOptions
        {
            Mode = PluginAssemblySharingMode.HostFirst,
        });

        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        IFileInfo pluginFile = fileProvider.GetFileInfo(plugin.RelativePath);

        AssemblyLoadContext isolatedAlc = isolatedFactory.Load(pluginFile).Context;
        try
        {
            Assembly loadedDep = isolatedAlc.LoadFromAssemblyName(new AssemblyName(depName));
            Assert.AreNotSame(hostAssembly, loadedDep,
                "Isolated mode must load the plugin's own sibling dependency instead of the host copy.");
        }
        finally
        {
            isolatedAlc.Unload();
        }

        AssemblyLoadContext hostFirstAlc = hostFirstFactory.Load(pluginFile).Context;
        try
        {
            Assembly loadedDep = hostFirstAlc.LoadFromAssemblyName(new AssemblyName(depName));
            Assert.AreSame(hostAssembly, loadedDep,
                "HostFirst mode should reuse the host-loaded assembly.");
        }
        finally
        {
            hostFirstAlc.Unload();
        }
    }

    [TestMethod]
    public void SharedAssemblyNames_InIsolatedMode_DelegatesToDefaultContext()
    {
        using TestPluginWorkspace workspace = new();
        String depName = $"Bug06Shared_{Guid.NewGuid():N}";
        CompiledPlugin hostCopy = workspace.CompilePlugin(
            "public static class SharedLib { public static string Source => \"Host\"; }",
            subdirectory: "HostShared",
            assemblyName: depName);
        Assembly hostAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(hostCopy.DllPath);

        CompiledPlugin pluginCopy = workspace.CompilePlugin(
            "public static class SharedLib { public static string Source => \"Plugin\"; }",
            subdirectory: "PluginShared",
            assemblyName: depName);
        CompiledPlugin plugin = workspace.CompilePlugin(
            TestPluginSources.SimplePlugin,
            subdirectory: "PluginShared",
            assemblyName: "SharedContractPlugin",
            extraReferencePaths: [pluginCopy.DllPath]);

        PluginAssemblySharingOptions sharingOptions = new PluginAssemblySharingOptions()
            .ShareAssembly(depName);
        PluginLoadContextFactory factory = new(sharingOptions);

        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        AssemblyLoadContext alc = factory.Load(fileProvider.GetFileInfo(plugin.RelativePath)).Context;
        try
        {
            Assembly loadedDep = alc.LoadFromAssemblyName(new AssemblyName(depName));
            Assert.AreSame(hostAssembly, loadedDep,
                "Explicitly shared assembly names must delegate to AssemblyLoadContext.Default even in Isolated mode.");
        }
        finally
        {
            alc.Unload();
        }
    }

    [TestMethod]
    public void UseShadowCopying_WhenOverriddenByUseInMemoryLoading_NeverInvokesConfigureOrConstructsFactory()
    {
        Boolean shadowConfigureCalled = false;
        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.UseShadowCopying(_ => shadowConfigureCalled = true);
            options.UseInMemoryLoading(loadSymbols: false);
        });

        using ServiceProvider provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        Assert.IsFalse(shadowConfigureCalled,
            "Overridden UseShadowCopying must not invoke its configure callback or construct a factory.");
    }

    [TestMethod]
    public void UseShadowCopying_WhenLoaderNeverResolved_NeverInvokesConfigureOrConstructsFactory()
    {
        Boolean shadowConfigureCalled = false;
        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.UseShadowCopying(_ => shadowConfigureCalled = true);
        });

        using (ServiceProvider provider = services.BuildServiceProvider())
        {
            // Intentionally do not resolve IPluginLoader<ITestPlugin>
        }

        Assert.IsFalse(shadowConfigureCalled,
            "Unused AddPluginLoader registration must not construct a disposable factory.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static String ExecuteAndGetLocation(IPluginLoader<ITestPlugin> loader)
    {
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        Type pluginType = context.Types.Single();
        ITestPlugin instance = (ITestPlugin)context.Provider.GetRequiredService(pluginType);
        Assert.AreEqual("HelloFromSibling", instance.Name);
        return pluginType.Assembly.Location;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadExecuteAndUnloadAsync(IPluginLoader<ITestPlugin> loader, IFileInfo fileInfo)
    {
        String id = await loader.LoadAsync(fileInfo);
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        WeakReference weakRef = new(context.Context, trackResurrection: true);

        ITestPlugin instance = (ITestPlugin)context.Provider.GetRequiredService(context.Types.Single());
        Assert.AreEqual("Simple", instance.Name);

        await loader.UnloadAsync(id);
        return weakRef;
    }

    private sealed class TrackingLoadContextFactory : IPluginLoadContextFactory, IDisposable
    {
        private readonly InMemoryPluginLoadContextFactory _inner = new();

        public Int32 LoadCount { get; private set; }
        public Boolean Disposed { get; private set; }

        public PluginLoadResult Load(IFileInfo fileInfo)
        {
            LoadCount++;
            return _inner.Load(fileInfo);
        }

        public void Dispose() => Disposed = true;
    }
}

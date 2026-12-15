using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class HostedServiceManagerTests
{
    private const String HostedWorkerPluginSource = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Hosting;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class WorkerPlugin : ITestPlugin
        {
            public string Name => "Worker";
        }

        public sealed class PluginDisposableDep(TestEventRecorder recorder) : IDisposable
        {
            public void Dispose() => recorder.Record("PluginDepDisposed");
        }

        public sealed class PluginWorker(TestEventRecorder recorder, PluginDisposableDep dep) : IHostedService
        {
            private readonly PluginDisposableDep _dep = dep;

            public Task StartAsync(CancellationToken cancellationToken)
            {
                recorder.Record($"WorkerStarted:{recorder.CurrentVersion}");
                return Task.CompletedTask;
            }

            public Task StopAsync(CancellationToken cancellationToken)
            {
                recorder.Record($"WorkerStopped:{recorder.CurrentVersion}");
                return Task.CompletedTask;
            }
        }

        public sealed class Startup
        {
            public void ConfigureServices(IServiceCollection services)
            {
                services.AddSingleton<PluginDisposableDep>();
                services.AddHostedService<PluginWorker>();
            }
        }
        """;

    private const String StoppingTokenObserverPluginSource = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Hosting;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class TokenObserverPlugin : ITestPlugin
        {
            public string Name => "TokenObserver";
        }

        public sealed class TokenObserverWorker(TestEventRecorder recorder) : IHostedService
        {
            private CancellationToken _startToken;

            public Task StartAsync(CancellationToken cancellationToken)
            {
                _startToken = cancellationToken;
                recorder.Record($"StartTokenCancelled:{cancellationToken.IsCancellationRequested}");
                cancellationToken.Register(() => recorder.Record("LinkedTokenCallbackFired"));
                return Task.CompletedTask;
            }

            public Task StopAsync(CancellationToken cancellationToken)
            {
                recorder.Record($"StopObservedCancelled:{_startToken.IsCancellationRequested}");
                return Task.CompletedTask;
            }
        }

        public sealed class Startup
        {
            public void ConfigureServices(IServiceCollection services)
            {
                services.AddHostedService<TokenObserverWorker>();
            }
        }
        """;

    private static IHost CreateHost(
        TestEventRecorder recorder,
        Action<IServiceCollection>? configureServices = null,
        Action<PluginLoaderOptions>? configureLoader = null)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(recorder);
        configureServices?.Invoke(builder.Services);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration, options =>
        {
            options.ForwardHostService<TestEventRecorder>();
            configureLoader?.Invoke(options);
        });
        builder.Services.AddPluginHostedServices<ITestPlugin>();
        return builder.Build();
    }

    [TestMethod]
    public async Task LoadAndUnload_AfterHostStarts_StartsWorkerOnLoadAndStopsBeforePluginDisposal()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(HostedWorkerPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        await host.StartAsync();

        try
        {
            IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            // Loader awaits HostedServiceManager, so worker is already started when LoadAsync returns
            CollectionAssert.Contains(recorder.Events.ToList(), "WorkerStarted:v1");

            await loader.UnloadAsync(id);

            List<String> events = recorder.Events.ToList();
            Int32 stoppedIndex = events.IndexOf("WorkerStopped:v1");
            Int32 disposedIndex = events.IndexOf("PluginDepDisposed");

            Assert.IsGreaterThanOrEqualTo(0, stoppedIndex, "Expected worker to stop on unload.");
            Assert.IsGreaterThanOrEqualTo(0, disposedIndex, "Expected plugin dependency to be disposed on unload.");
            Assert.IsLessThan(disposedIndex, stoppedIndex, "Hosted service must stop BEFORE plugin container disposal.");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task PreLoadedPlugin_StartedWhenHostStartsWithoutDuplicateStart()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(HostedWorkerPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        // Load BEFORE the host starts
        IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        Assert.AreEqual(0, recorder.Events.Count);

        await host.StartAsync();

        // Catch-up completes deterministically during StartAsync before it returns
        Assert.AreEqual(1, recorder.Events.Count(e => e == "WorkerStarted:v1"));

        await host.StopAsync();

        // Host shutdown stops all loaded plugin hosted services
        Assert.AreEqual(1, recorder.Events.Count(e => e == "WorkerStopped:v1"));
    }

    [TestMethod]
    public async Task HostDefinedHostedService_ForwardedIntoPluginContainer_IsIgnoredByHostedServiceManager()
    {
        // Regression test: HostedServiceManager must filter IHostedService instances to only those
        // defined in assemblies belonging to the plugin's AssemblyLoadContext.
        TestEventRecorder recorder = new();
        HostDefinedHostedService hostWorker = new(recorder);

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(HostedWorkerPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(
            recorder,
            services => services.AddSingleton<IHostedService>(hostWorker),
            options => options.ForwardHostService<IHostedService>());

        await host.StartAsync();
        try
        {
            Assert.AreEqual(1, hostWorker.StartCount, "Host itself should start its own hosted service once.");

            IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            Assert.AreEqual(1, hostWorker.StartCount, "Plugin load must NOT re-start host-defined IHostedService.");
            CollectionAssert.Contains(recorder.Events.ToList(), "WorkerStarted:v1");

            await loader.UnloadAsync(id);

            Assert.AreEqual(0, hostWorker.StopCount, "Plugin unload must NOT stop host-defined IHostedService.");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task ReloadPlugin_StopsOldWorkerAndStartsNewWorker()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(HostedWorkerPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        await host.StartAsync();
        try
        {
            IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IFileInfo file = fileProvider.GetFileInfo(compiled.RelativePath);

            await loader.LoadAsync(file);
            recorder.CurrentVersion = "v2";
            await loader.LoadAsync(file);

            List<String> events = recorder.Events.ToList();
            Int32 startV1 = events.IndexOf("WorkerStarted:v1");
            Int32 stopV2 = events.IndexOf("WorkerStopped:v2");
            Int32 startV2 = events.IndexOf("WorkerStarted:v2");

            Assert.IsGreaterThanOrEqualTo(0, startV1);
            Assert.IsGreaterThan(startV1, stopV2);
            Assert.IsGreaterThan(stopV2, startV2);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task FailingHostedService_DoesNotPreventSiblingHostedServicesFromStartingOrStopping()
    {
        const String multiWorkerSource = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class MultiWorkerPlugin : ITestPlugin
            {
                public string Name => "MultiWorker";
            }

            public sealed class BrokenWorker : IHostedService
            {
                public Task StartAsync(CancellationToken ct) => throw new InvalidOperationException("Start boom");
                public Task StopAsync(CancellationToken ct) => throw new InvalidOperationException("Stop boom");
            }

            public sealed class HealthyWorker(TestEventRecorder recorder) : IHostedService
            {
                public Task StartAsync(CancellationToken ct)
                {
                    recorder.Record("HealthyStarted");
                    return Task.CompletedTask;
                }

                public Task StopAsync(CancellationToken ct)
                {
                    recorder.Record("HealthyStopped");
                    return Task.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddHostedService<BrokenWorker>();
                    services.AddHostedService<HealthyWorker>();
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(multiWorkerSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        await host.StartAsync();
        try
        {
            IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            CollectionAssert.Contains(recorder.Events.ToList(), "HealthyStarted");

            await loader.UnloadAsync(id);

            CollectionAssert.Contains(recorder.Events.ToList(), "HealthyStopped");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task HostedLifecycleService_InvokesAllStagesInOrderOnLoadAndUnload()
    {
        const String lifecycleWorkerSource = """
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class LifecycleWorkerPlugin : ITestPlugin
            {
                public string Name => "LifecycleWorker";
            }

            public sealed class LifecycleWorker(TestEventRecorder recorder) : IHostedLifecycleService
            {
                public Task StartingAsync(CancellationToken ct) { recorder.Record("Starting"); return Task.CompletedTask; }
                public Task StartAsync(CancellationToken ct) { recorder.Record("Start"); return Task.CompletedTask; }
                public Task StartedAsync(CancellationToken ct) { recorder.Record("Started"); return Task.CompletedTask; }
                public Task StoppingAsync(CancellationToken ct) { recorder.Record("Stopping"); return Task.CompletedTask; }
                public Task StopAsync(CancellationToken ct) { recorder.Record("Stop"); return Task.CompletedTask; }
                public Task StoppedAsync(CancellationToken ct) { recorder.Record("Stopped"); return Task.CompletedTask; }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddHostedService<LifecycleWorker>();
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(lifecycleWorkerSource, assemblyName: "LifecycleWorkerPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        await host.StartAsync();
        try
        {
            IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
            await loader.UnloadAsync(id);

            CollectionAssert.AreEqual(
                new[] { "Starting", "Start", "Started", "Stopping", "Stop", "Stopped" },
                recorder.Events.ToArray());
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task UnloadPlugin_CancelsPerPluginLinkedStoppingTokenWithoutCancellingHostLifetime()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(StoppingTokenObserverPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        await host.StartAsync();
        try
        {
            IHostApplicationLifetime lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            CollectionAssert.Contains(recorder.Events.ToList(), "StartTokenCancelled:False");
            CollectionAssert.DoesNotContain(recorder.Events.ToList(), "LinkedTokenCallbackFired");

            await loader.UnloadAsync(id);

            Assert.IsFalse(lifetime.ApplicationStopping.IsCancellationRequested,
                "Unloading a plugin must only cancel its per-plugin linked token, not the host ApplicationStopping token.");

            List<String> events = recorder.Events.ToList();
            Int32 callbackIndex = events.IndexOf("LinkedTokenCallbackFired");
            Int32 stopIndex = events.IndexOf("StopObservedCancelled:True");

            Assert.IsGreaterThanOrEqualTo(0, callbackIndex, "Expected per-plugin stopping token callbacks to fire on unload.");
            Assert.IsGreaterThanOrEqualTo(0, stopIndex, "Expected StopAsync to observe the cancelled per-plugin token.");
            Assert.IsLessThan(stopIndex, callbackIndex, "Linked stopping token should be cancelled before StopAsync runs.");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task HostShutdown_CancelsLinkedPerPluginStoppingTokenForLoadedPlugins()
    {
        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(StoppingTokenObserverPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        await host.StartAsync();

        IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        await host.StopAsync();

        List<String> events = recorder.Events.ToList();
        Assert.AreEqual(1, events.Count(e => e == "LinkedTokenCallbackFired"));
        CollectionAssert.Contains(events, "StopObservedCancelled:True");
    }

    [TestMethod]
    public async Task FailingHostedService_StartThrows_StopAsyncIsNotCalledOnUnload()
    {
        const String failingStartSource = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class FailingStartPlugin : ITestPlugin
            {
                public string Name => "FailingStart";
            }

            public sealed class FailingStartWorker(TestEventRecorder recorder) : IHostedService
            {
                public Task StartAsync(CancellationToken cancellationToken)
                {
                    recorder.Record("FailingStartCalled");
                    throw new InvalidOperationException("Start boom");
                }

                public Task StopAsync(CancellationToken cancellationToken)
                {
                    recorder.Record("FailingStopCalled");
                    return Task.CompletedTask;
                }
            }

            public sealed class FailingStartStartup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddHostedService<FailingStartWorker>();
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(failingStartSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(recorder);

        await host.StartAsync();
        try
        {
            IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
            await loader.UnloadAsync(id);

            List<String> events = recorder.Events.ToList();
            CollectionAssert.Contains(events, "FailingStartCalled");
            CollectionAssert.DoesNotContain(events, "FailingStopCalled");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [TestMethod]
    public async Task StopAsync_RespectsHostOptionsShutdownTimeout()
    {
        const String waitingStopSource = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class WaitingStopPlugin : ITestPlugin
            {
                public string Name => "WaitingStop";
            }

            public sealed class WaitingStopWorker(TestEventRecorder recorder) : IHostedService
            {
                public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

                public async Task StopAsync(CancellationToken cancellationToken)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        recorder.Record("StopTokenCanceled");
                    }
                }
            }

            public sealed class WaitingStopStartup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddHostedService<WaitingStopWorker>();
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(waitingStopSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(
            recorder,
            services => services.Configure<HostOptions>(options =>
            {
                options.ShutdownTimeout = TimeSpan.FromMilliseconds(150);
            }));

        await host.StartAsync();

        IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await host.StopAsync();
        stopwatch.Stop();

        CollectionAssert.Contains(recorder.Events.ToList(), "StopTokenCanceled");
        Assert.IsLessThan(TimeSpan.FromSeconds(2), stopwatch.Elapsed,
            "StopAsync should honor the configured HostOptions.ShutdownTimeout instead of the hardcoded 5-second timeout.");
    }

    [TestMethod]
    public async Task StopAsync_RespectsCallerCancellationToken()
    {
        const String waitingStopSource = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class CallerCancelPlugin : ITestPlugin
            {
                public string Name => "CallerCancel";
            }

            public sealed class CallerCancelWorker(TestEventRecorder recorder) : IHostedService
            {
                public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

                public async Task StopAsync(CancellationToken cancellationToken)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        recorder.Record("CallerStopCanceled");
                    }
                }
            }

            public sealed class CallerCancelStartup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddHostedService<CallerCancelWorker>();
                }
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(waitingStopSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();
        using IHost host = CreateHost(
            recorder,
            services => services.Configure<HostOptions>(options =>
            {
                options.ShutdownTimeout = TimeSpan.FromSeconds(30);
            }));

        await host.StartAsync();

        IPluginLoader<ITestPlugin> loader = host.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        using CancellationTokenSource stopCts = new(TimeSpan.FromMilliseconds(150));
        await host.StopAsync(stopCts.Token);

        CollectionAssert.Contains(recorder.Events.ToList(), "CallerStopCanceled");
    }

    private sealed class HostDefinedHostedService(TestEventRecorder recorder) : IHostedService
    {
        public Int32 StartCount { get; private set; }
        public Int32 StopCount { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            StartCount++;
            recorder.Record("HostWorkerStarted");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            StopCount++;
            recorder.Record("HostWorkerStopped");
            return Task.CompletedTask;
        }
    }
}

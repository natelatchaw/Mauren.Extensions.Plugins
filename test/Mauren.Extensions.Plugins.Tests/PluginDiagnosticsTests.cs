using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PluginDiagnosticsTests
{
    private const String DiagnosticsName = "Mauren.Extensions.Plugins";

    [TestMethod]
    public async Task ScanLoadReloadAndUnload_EmitExpectedActivitiesAndMetrics()
    {
        ConcurrentQueue<Activity> activities = new();
        ConcurrentQueue<(String Instrument, Double Value, String? Contract)> measurements = new();

        using ActivityListener activityListener = new()
        {
            ShouldListenTo = source => source.Name == DiagnosticsName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(activityListener);

        using MeterListener meterListener = new();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == DiagnosticsName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<Int64>((instrument, value, tags, _) =>
            measurements.Enqueue((instrument.Name, value, ReadContractTag(tags))));
        meterListener.SetMeasurementEventCallback<Double>((instrument, value, tags, _) =>
            measurements.Enqueue((instrument.Name, value, ReadContractTag(tags))));
        meterListener.Start();

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(
            TestPluginSources.SimplePlugin,
            subdirectory: "DiagPlugin",
            assemblyName: "DiagTestPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));

        await using ServiceProvider provider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        // Scan loads the plugin
        await loader.ScanAsync(fileProvider, "DiagPlugin");

        // Reload replaces the plugin
        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        // Unload removes the plugin
        await loader.UnloadAsync(id);

        List<Activity> recordedActivities = [.. activities];
        Assert.IsTrue(recordedActivities.Any(a => a.OperationName == "plugin.scan"));
        Assert.IsTrue(recordedActivities.Any(a => a.OperationName == "plugin.load" && Equals(a.GetTagItem("plugin.replaced"), true)));
        Assert.IsTrue(recordedActivities.Any(a => a.OperationName == "plugin.unload"));

        List<(String Instrument, Double Value, String? Contract)> recordedMetrics = [.. measurements];
        Double netLoaded = recordedMetrics
            .Where(m => m.Instrument == "plugins.loaded" && m.Contract == nameof(ITestPlugin))
            .Sum(m => m.Value);
        Assert.AreEqual(0d, netLoaded, "Net plugins.loaded delta after load/reload/unload must return to 0.");

        Assert.IsTrue(recordedMetrics.Any(m => m.Instrument == "plugins.load.duration" && m.Value > 0d));
    }

    [TestMethod]
    public async Task FailedLoad_RecordsFailureMetricAndErrorActivity()
    {
        ConcurrentQueue<Activity> activities = new();
        Int64 failures = 0;

        using ActivityListener activityListener = new()
        {
            ShouldListenTo = source => source.Name == DiagnosticsName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(activityListener);

        using MeterListener meterListener = new();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == DiagnosticsName && instrument.Name == "plugins.load.failures")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<Int64>((_, value, _, _) => Interlocked.Add(ref failures, value));
        meterListener.Start();

        String tempRoot = Path.Combine(Path.GetTempPath(), "MaurenDiagFailTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            String corruptDll = Path.Combine(tempRoot, "CorruptDiag.dll");
            await File.WriteAllTextAsync(corruptDll, "not a valid assembly");

            using PhysicalFileProvider fileProvider = new(tempRoot);
            ServiceCollection services = new();
            services.AddLogging();
            services.AddPluginLoader<ITestPlugin>(options => options.UseInMemoryLoading(loadSymbols: false));

            await using ServiceProvider provider = services.BuildServiceProvider();
            IPluginLoader<ITestPlugin> loader = provider.GetRequiredService<IPluginLoader<ITestPlugin>>();

            await Assert.ThrowsExactlyAsync<BadImageFormatException>(() =>
                loader.LoadAsync(fileProvider.GetFileInfo("CorruptDiag.dll")));

            Assert.IsGreaterThanOrEqualTo(1L, Interlocked.Read(ref failures));
            Assert.IsTrue(activities.Any(a =>
                a.OperationName == "plugin.load" &&
                a.Status == ActivityStatusCode.Error &&
                Equals(a.GetTagItem("plugin.file"), "CorruptDiag.dll")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
    }

    private static String? ReadContractTag(ReadOnlySpan<KeyValuePair<String, Object?>> tags)
    {
        foreach (KeyValuePair<String, Object?> tag in tags)
        {
            if (tag.Key == "plugin.contract")
            {
                return tag.Value?.ToString();
            }
        }

        return null;
    }
}

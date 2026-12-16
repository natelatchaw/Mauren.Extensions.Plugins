using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// Provides zero-dependency <see cref="ActivitySource"/> and <see cref="Meter"/> instruments
/// for observing plugin scan, load, and unload operations.
/// </summary>
internal static class PluginDiagnostics
{
    /// <summary>
    /// The shared instrumentation name for both metrics and distributed tracing.
    /// </summary>
    internal const String MeterName = "Mauren.Extensions.Plugins";

    /// <summary>
    /// The <see cref="System.Diagnostics.ActivitySource"/> emitting spans for plugin lifecycle operations.
    /// </summary>
    internal static readonly ActivitySource ActivitySource = new(MeterName);

    /// <summary>
    /// The <see cref="System.Diagnostics.Metrics.Meter"/> publishing plugin lifecycle counters and histograms.
    /// </summary>
    private static readonly Meter Meter = new(MeterName);

    /// <summary>
    /// Current number of loaded plugin contexts across all contracts.
    /// </summary>
    internal static readonly UpDownCounter<Int64> LoadedPlugins =
        Meter.CreateUpDownCounter<Int64>(
            name: Metrics.LoadedPlugins,
            unit: "{plugin}",
            description: "Number of currently loaded plugin contexts.");

    /// <summary>
    /// Duration of individual plugin load operations in milliseconds.
    /// </summary>
    internal static readonly Histogram<Double> LoadDurationMs =
        Meter.CreateHistogram<Double>(
            name: Metrics.LoadDuration,
            unit: "ms",
            description: "Duration of plugin load operations.");

    /// <summary>
    /// Total number of failed plugin load attempts.
    /// </summary>
    internal static readonly Counter<Int64> LoadFailures =
        Meter.CreateCounter<Int64>(
            name: Metrics.LoadFailures,
            unit: "{failure}",
            description: "Total number of failed plugin load operations.");

    /// <summary>
    /// Starts a tracing activity for scanning a directory of plugins.
    /// </summary>
    ///
    /// <param name="contract">
    /// The plugin contract name.
    /// </param>
    ///
    /// <param name="subpath">
    /// The logical directory path being scanned.
    /// </param>
    ///
    /// <returns>
    /// The started <see cref="Activity"/>, or <see langword="null"/> if unobserved.
    /// </returns>
    internal static Activity? StartScanActivity(String contract, String subpath)
    {
        Activity? activity = ActivitySource.StartActivity(Activities.Scan, ActivityKind.Internal);
        if (activity is not null)
        {
            activity.SetTag(Tags.Contract, contract);
            activity.SetTag(Tags.ScanPath, subpath);
        }

        return activity;
    }

    /// <summary>
    /// Starts a tracing activity for loading or reloading a plugin.
    /// </summary>
    ///
    /// <param name="contract">
    /// The plugin contract name.
    /// </param>
    ///
    /// <param name="fileName">
    /// The candidate plugin file name.
    /// </param>
    ///
    /// <returns>
    /// The started <see cref="Activity"/>, or <see langword="null"/> if unobserved.
    /// </returns>
    internal static Activity? StartLoadActivity(String contract, String fileName)
    {
        Activity? activity = ActivitySource.StartActivity(Activities.Load, ActivityKind.Internal);
        if (activity is not null)
        {
            activity.SetTag(Tags.Contract, contract);
            activity.SetTag(Tags.File, fileName);
        }

        return activity;
    }

    /// <summary>
    /// Starts a tracing activity for unloading a plugin.
    /// </summary>
    ///
    /// <param name="contract">
    /// The plugin contract name.
    /// </param>
    ///
    /// <param name="pluginId">
    /// The unique identifier of the plugin being unloaded.
    /// </param>
    ///
    /// <returns>
    /// The started <see cref="Activity"/>, or <see langword="null"/> if unobserved.
    /// </returns>
    internal static Activity? StartUnloadActivity(String contract, String pluginId)
    {
        Activity? activity = ActivitySource.StartActivity(Activities.Unload, ActivityKind.Internal);
        if (activity is not null)
        {
            activity.SetTag(Tags.Contract, contract);
            activity.SetTag(Tags.Id, pluginId);
        }

        return activity;
    }

    /// <summary>
    /// Creates a <see cref="TagList"/> containing the low-cardinality contract tag for metric measurements.
    /// </summary>
    ///
    /// <param name="contract">
    /// The plugin contract name.
    /// </param>
    ///
    /// <returns>
    /// A populated <see cref="TagList"/>.
    /// </returns>
    internal static TagList CreateContractTags(String contract)
    {
        return new TagList { { Tags.Contract, contract } };
    }

    /// <summary>
    /// Standardized activity span names emitted by <see cref="ActivitySource"/>.
    /// </summary>
    internal static class Activities
    {
        /// <summary>
        /// Span name for scanning a plugin directory.
        /// </summary>
        internal const String Scan = "plugin.scan";

        /// <summary>
        /// Span name for loading or reloading a plugin.
        /// </summary>
        internal const String Load = "plugin.load";

        /// <summary>
        /// Span name for unloading a plugin.
        /// </summary>
        internal const String Unload = "plugin.unload";
    }

    /// <summary>
    /// Standardized metric instrument names published on <see cref="MeterName"/>.
    /// </summary>
    internal static class Metrics
    {
        /// <summary>
        /// UpDownCounter tracking currently loaded plugin contexts.
        /// </summary>
        internal const String LoadedPlugins = "plugins.loaded";

        /// <summary>
        /// Histogram tracking plugin load duration in milliseconds.
        /// </summary>
        internal const String LoadDuration = "plugins.load.duration";

        /// <summary>
        /// Counter tracking failed plugin load attempts.
        /// </summary>
        internal const String LoadFailures = "plugins.load.failures";
    }

    /// <summary>
    /// Standardized tag/attribute keys attached to plugin spans and metric measurements.
    /// </summary>
    internal static class Tags
    {
        /// <summary>
        /// The plugin contract type name (low cardinality; safe for both metrics and spans).
        /// </summary>
        internal const String Contract = "plugin.contract";

        /// <summary>
        /// The logical directory path being scanned (spans only).
        /// </summary>
        internal const String ScanPath = "plugin.scan.path";

        /// <summary>
        /// The candidate plugin file name (spans only).
        /// </summary>
        internal const String File = "plugin.file";

        /// <summary>
        /// The unique plugin identifier (spans only).
        /// </summary>
        internal const String Id = "plugin.id";

        /// <summary>
        /// Whether a load operation replaced an already loaded plugin (spans only).
        /// </summary>
        internal const String Replaced = "plugin.replaced";
    }
}

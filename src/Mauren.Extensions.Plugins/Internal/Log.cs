using System;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// Source-generated structured log messages for <c>Mauren.Extensions.Plugins</c>.
/// </summary>
internal static partial class Log
{
    /// <summary>
    /// Logs the start of scanning a directory for plugins of a given contract.
    /// </summary>
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "Scanning directory '{Path}' for {Contract} plugins.")]
    internal static partial void ScanningDirectory(ILogger logger, String path, String contract);

    /// <summary>
    /// Logs completion of scanning a directory.
    /// </summary>
    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Scanning directory '{Path}' completed: discovered {Count} contexts.")]
    internal static partial void ScanCompleted(ILogger logger, String path, Int32 count);

    /// <summary>
    /// Logs a warning when a candidate plugin file fails to load during directory scanning.
    /// </summary>
    [LoggerMessage(EventId = 1003, Level = LogLevel.Warning, Message = "Failed to load plugin context from candidate file '{FileName}'.")]
    internal static partial void CandidateLoadFailedWarning(ILogger logger, Exception exception, String fileName);

    /// <summary>
    /// Logs a debug message when a candidate plugin file fails to load.
    /// </summary>
    [LoggerMessage(EventId = 1004, Level = LogLevel.Debug, Message = "Failed to load plugin context from candidate file '{FileName}'.")]
    internal static partial void CandidateLoadFailedDebug(ILogger logger, Exception exception, String fileName);

    /// <summary>
    /// Logs when an already loaded plugin is being replaced.
    /// </summary>
    [LoggerMessage(EventId = 1005, Level = LogLevel.Information, Message = "Replacing already loaded plugin '{PluginId}'.")]
    internal static partial void ReplacingPlugin(ILogger logger, String pluginId);

    /// <summary>
    /// Logs a warning when unloading a plugin context fails.
    /// </summary>
    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "Failed to unload plugin context with id '{PluginId}'.")]
    internal static partial void UnloadFailed(ILogger logger, Exception exception, String pluginId);

    /// <summary>
    /// Logs an error when a plugin lifecycle handler throws during load notification.
    /// </summary>
    [LoggerMessage(EventId = 1007, Level = LogLevel.Error, Message = "A plugin lifecycle handler failed to handle the load of plugin '{PluginId}'.")]
    internal static partial void LifecycleLoadHandlerFailed(ILogger logger, Exception exception, String pluginId);

    /// <summary>
    /// Logs an error when a plugin lifecycle handler throws during unload notification.
    /// </summary>
    [LoggerMessage(EventId = 1008, Level = LogLevel.Error, Message = "A plugin lifecycle handler failed to handle the unload of plugin '{PluginId}'.")]
    internal static partial void LifecycleUnloadHandlerFailed(ILogger logger, Exception exception, String pluginId);

    /// <summary>
    /// Logs a warning when a forwarded host singleton cannot be resolved.
    /// </summary>
    [LoggerMessage(EventId = 1101, Level = LogLevel.Warning, Message = "Skipping forwarded host singleton {ServiceType} because it could not be resolved.")]
    internal static partial void ForwardedSingletonSkipped(ILogger logger, Exception exception, String? serviceType);

    /// <summary>
    /// Logs a warning when a keyed host singleton cannot be forwarded because the host provider is not keyed.
    /// </summary>
    [LoggerMessage(EventId = 1102, Level = LogLevel.Warning, Message = "Skipping forwarded keyed host singleton {ServiceType} (key: {ServiceKey}) because the host provider does not implement IKeyedServiceProvider.")]
    internal static partial void ForwardedKeyedSingletonProviderUnsupported(ILogger logger, String? serviceType, Object? serviceKey);

    /// <summary>
    /// Logs a warning when a forwarded keyed host singleton cannot be resolved.
    /// </summary>
    [LoggerMessage(EventId = 1103, Level = LogLevel.Warning, Message = "Skipping forwarded keyed host singleton {ServiceType} (key: {ServiceKey}) because it could not be resolved.")]
    internal static partial void ForwardedKeyedSingletonSkipped(ILogger logger, Exception exception, String? serviceType, Object? serviceKey);

    /// <summary>
    /// Logs a warning when fallback resolution for a forwarded host service fails.
    /// </summary>
    [LoggerMessage(EventId = 1104, Level = LogLevel.Warning, Message = "Skipping forwarded host service {ServiceType} because fallback resolution failed.")]
    internal static partial void ForwardedServiceFallbackFailed(ILogger logger, Exception exception, String? serviceType);

    /// <summary>
    /// Logs a warning when fallback resolution for a forwarded keyed host service fails.
    /// </summary>
    [LoggerMessage(EventId = 1105, Level = LogLevel.Warning, Message = "Skipping forwarded keyed host service {ServiceType} (key: {ServiceKey}) because fallback resolution failed.")]
    internal static partial void ForwardedKeyedServiceFallbackFailed(ILogger logger, Exception exception, String? serviceType, Object? serviceKey);
}

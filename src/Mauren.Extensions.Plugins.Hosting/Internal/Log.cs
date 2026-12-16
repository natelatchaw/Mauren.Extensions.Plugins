using System;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.Hosting;

/// <summary>
/// Source-generated structured log messages for <c>Mauren.Extensions.Plugins.Hosting</c>.
/// </summary>
internal static partial class Log
{
    /// <summary>
    /// Logs the start of hosted services for a loaded plugin.
    /// </summary>
    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "Starting {Count} hosted services for plugin {PluginId}.")]
    internal static partial void StartingHostedServices(ILogger logger, Int32 count, String pluginId);

    /// <summary>
    /// Logs an error when a plugin hosted service fails to start.
    /// </summary>
    [LoggerMessage(EventId = 2002, Level = LogLevel.Error, Message = "Plugin hosted service '{ServiceType}' in plugin '{PluginId}' failed to start.")]
    internal static partial void HostedServiceStartFailed(ILogger logger, Exception exception, Type serviceType, String pluginId);

    /// <summary>
    /// Logs an error when resolving or starting hosted services for a plugin fails.
    /// </summary>
    [LoggerMessage(EventId = 2003, Level = LogLevel.Error, Message = "Could not resolve or start hosted services from plugin {PluginId}.")]
    internal static partial void HostedServicesResolveFailed(ILogger logger, Exception exception, String pluginId);

    /// <summary>
    /// Logs a debug message when no hosted services were running for an unloading plugin.
    /// </summary>
    [LoggerMessage(EventId = 2004, Level = LogLevel.Debug, Message = "No hosted services were running for plugin '{PluginId}'.")]
    internal static partial void NoHostedServicesRunning(ILogger logger, String pluginId);

    /// <summary>
    /// Logs the stopping of hosted services for a plugin.
    /// </summary>
    [LoggerMessage(EventId = 2005, Level = LogLevel.Information, Message = "Stopping {Count} hosted services for plugin {PluginId}.")]
    internal static partial void StoppingHostedServices(ILogger logger, Int32 count, String pluginId);

    /// <summary>
    /// Logs an error when a plugin hosted service fails during <c>StoppingAsync</c>.
    /// </summary>
    [LoggerMessage(EventId = 2006, Level = LogLevel.Error, Message = "Plugin hosted service '{ServiceType}' in plugin '{PluginId}' failed during StoppingAsync.")]
    internal static partial void HostedServiceStoppingAsyncFailed(ILogger logger, Exception exception, Type serviceType, String pluginId);

    /// <summary>
    /// Logs an error when a plugin hosted service fails to stop.
    /// </summary>
    [LoggerMessage(EventId = 2007, Level = LogLevel.Error, Message = "Plugin hosted service '{ServiceType}' in plugin '{PluginId}' failed to stop.")]
    internal static partial void HostedServiceStopFailed(ILogger logger, Exception exception, Type serviceType, String pluginId);

    /// <summary>
    /// Logs an error when a plugin hosted service fails during <c>StoppedAsync</c>.
    /// </summary>
    [LoggerMessage(EventId = 2008, Level = LogLevel.Error, Message = "Plugin hosted service '{ServiceType}' in plugin '{PluginId}' failed during StoppedAsync.")]
    internal static partial void HostedServiceStoppedAsyncFailed(ILogger logger, Exception exception, Type serviceType, String pluginId);

    /// <summary>
    /// Logs a warning when a hot-reload reconcile pass fails.
    /// </summary>
    [LoggerMessage(EventId = 2101, Level = LogLevel.Warning, Message = "Hot-reload reconciliation failed for {Contract} plugins.")]
    internal static partial void HotReloadReconcileFailed(ILogger logger, Exception exception, String contract);
}

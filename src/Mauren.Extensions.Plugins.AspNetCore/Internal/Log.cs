using System;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Source-generated structured log messages for <c>Mauren.Extensions.Plugins.AspNetCore</c>.
/// </summary>
internal static partial class Log
{
    /// <summary>
    /// Logs a debug message when a subscriber throws while handling component assembly changes.
    /// </summary>
    [LoggerMessage(EventId = 3001, Level = LogLevel.Debug, Message = "A subscriber threw an exception while handling plugin component assembly changes.")]
    internal static partial void ComponentAssembliesSubscriberFailed(ILogger logger, Exception exception);

    /// <summary>
    /// Logs a debug message when asynchronously disposing an evicted component scope fails.
    /// </summary>
    [LoggerMessage(EventId = 3002, Level = LogLevel.Debug, Message = "Failed to asynchronously dispose an evicted plugin component service scope.")]
    internal static partial void EvictedComponentScopeDisposeAsyncFailed(ILogger logger, Exception exception);

    /// <summary>
    /// Logs a debug message when asynchronously disposing a cached component scope fails.
    /// </summary>
    [LoggerMessage(EventId = 3003, Level = LogLevel.Debug, Message = "Failed to asynchronously dispose a cached plugin component service scope.")]
    internal static partial void CachedComponentScopeDisposeAsyncFailed(ILogger logger, Exception exception);

    /// <summary>
    /// Logs a debug message when synchronously disposing a cached component scope fails.
    /// </summary>
    [LoggerMessage(EventId = 3004, Level = LogLevel.Debug, Message = "Failed to dispose a cached plugin component service scope.")]
    internal static partial void CachedComponentScopeDisposeFailed(ILogger logger, Exception exception);

    /// <summary>
    /// Logs the registration of endpoints for a loaded plugin.
    /// </summary>
    [LoggerMessage(EventId = 3101, Level = LogLevel.Information, Message = "Registered {Count} endpoints from plugin {PluginId}.")]
    internal static partial void EndpointsRegistered(ILogger logger, Int32 count, String pluginId);

    /// <summary>
    /// Logs an error when mapping endpoints for a plugin fails.
    /// </summary>
    [LoggerMessage(EventId = 3102, Level = LogLevel.Error, Message = "Failed to map endpoints for plugin {PluginId}.")]
    internal static partial void EndpointsMappingFailed(ILogger logger, Exception exception, String pluginId);

    /// <summary>
    /// Logs the removal of endpoints for an unloading plugin.
    /// </summary>
    [LoggerMessage(EventId = 3103, Level = LogLevel.Information, Message = "Unregistered endpoints for plugin {PluginId}.")]
    internal static partial void EndpointsUnregistered(ILogger logger, String pluginId);

    /// <summary>
    /// Logs the registration of static assets for a loaded plugin.
    /// </summary>
    [LoggerMessage(EventId = 3201, Level = LogLevel.Information, Message = "Registered {Count} static assets from plugin {PluginId}.")]
    internal static partial void StaticAssetsRegistered(ILogger logger, Int32 count, String pluginId);

    /// <summary>
    /// Logs the removal of static assets for an unloading plugin.
    /// </summary>
    [LoggerMessage(EventId = 3202, Level = LogLevel.Information, Message = "Unregistered static assets for plugin {PluginId}.")]
    internal static partial void StaticAssetsUnregistered(ILogger logger, String pluginId);
}

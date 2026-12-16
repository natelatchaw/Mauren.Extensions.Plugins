using System;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.Debugging;

/// <summary>
/// Source-generated structured log messages for <c>Mauren.Extensions.Plugins.Debugging</c>.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(EventId = 4001, Level = LogLevel.Error, Message = "{Message}")]
    internal static partial void PluginAssemblyMissing(ILogger logger, String message);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Error, Message = "Failed to load plugin assembly '{PluginPath}'.")]
    internal static partial void PluginLoadFailed(ILogger logger, Exception exception, String pluginPath);

    [LoggerMessage(EventId = 4003, Level = LogLevel.Error, Message = "{Message}")]
    internal static partial void NoContractImplementationsFound(ILogger logger, String message);

    [LoggerMessage(EventId = 4004, Level = LogLevel.Information, Message = "Loaded debug plugin '{PluginId}' ({AlcName}) with {Count} '{Contract}' type(s).")]
    internal static partial void DebugPluginLoaded(ILogger logger, String pluginId, String? alcName, Int32 count, String contract);
}

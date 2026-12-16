using System;
using System.Diagnostics.Metrics;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Provides zero-dependency <see cref="Meter"/> instruments for observing ASP.NET Core
/// plugin component scopes.
/// </summary>
internal static class PluginAspNetCoreDiagnostics
{
    /// <summary>
    /// The shared instrumentation name matching <c>Mauren.Extensions.Plugins</c>.
    /// </summary>
    internal const String MeterName = "Mauren.Extensions.Plugins";

    /// <summary>
    /// The <see cref="System.Diagnostics.Metrics.Meter"/> publishing ASP.NET Core plugin metrics.
    /// </summary>
    private static readonly Meter Meter = new(MeterName);

    /// <summary>
    /// Current number of active cached plugin component service scopes.
    /// </summary>
    internal static readonly UpDownCounter<Int64> ActiveComponentScopes =
        Meter.CreateUpDownCounter<Int64>(
            name: Metrics.ActiveComponentScopes,
            unit: "{scope}",
            description: "Number of currently active cached plugin component service scopes.");

    /// <summary>
    /// Standardized metric instrument names published by <c>Mauren.Extensions.Plugins.AspNetCore</c>.
    /// </summary>
    internal static class Metrics
    {
        /// <summary>
        /// UpDownCounter tracking active cached plugin component service scopes.
        /// </summary>
        internal const String ActiveComponentScopes = "plugins.component_scopes.active";
    }
}

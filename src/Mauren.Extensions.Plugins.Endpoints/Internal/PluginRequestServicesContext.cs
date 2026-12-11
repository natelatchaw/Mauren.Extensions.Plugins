using System;
using System.Threading;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Tracks the active composite <see cref="IServiceProvider"/> for the current asynchronous
/// execution flow while a wrapped plugin endpoint is running.
/// </summary>
internal static class PluginRequestServicesContext
{
    /// <summary>
    /// The <see cref="AsyncLocal{T}"/> storage holding the active plugin request's
    /// composite <see cref="IServiceProvider"/>.
    /// </summary>
    private static readonly AsyncLocal<IServiceProvider?> CurrentProvider = new();

    /// <summary>
    /// Gets or sets the composite <see cref="IServiceProvider"/> active for the current
    /// asynchronous execution context, or <see langword="null"/> outside of a plugin request.
    /// </summary>
    public static IServiceProvider? Current
    {
        get => CurrentProvider.Value;
        set => CurrentProvider.Value = value;
    }
}

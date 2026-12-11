using System;
using System.Threading;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Captures the active composite <see cref="IServiceProvider"/> and owning plugin root
/// <see cref="IServiceProvider"/> for an executing plugin endpoint request.
/// </summary>
///
/// <param name="CompositeServices">
/// The composite host/plugin <see cref="IServiceProvider"/> for the current request.
/// </param>
///
/// <param name="PluginRootProvider">
/// The root <see cref="IServiceProvider"/> of the plugin handling the current request.
/// </param>
internal sealed record PluginRequestServicesScope(
    IServiceProvider CompositeServices,
    IServiceProvider PluginRootProvider);

/// <summary>
/// Tracks the active composite <see cref="IServiceProvider"/> for the current asynchronous
/// execution flow while a wrapped plugin endpoint is running.
/// </summary>
internal static class PluginRequestServicesContext
{
    /// <summary>
    /// The <see cref="AsyncLocal{T}"/> storage holding the active plugin request's scope state.
    /// </summary>
    private static readonly AsyncLocal<PluginRequestServicesScope?> CurrentScope = new();

    /// <summary>
    /// Gets or sets the <see cref="PluginRequestServicesScope"/> active for the current
    /// asynchronous execution context, or <see langword="null"/> outside of a plugin request.
    /// </summary>
    public static PluginRequestServicesScope? Current
    {
        get => CurrentScope.Value;
        set => CurrentScope.Value = value;
    }
}

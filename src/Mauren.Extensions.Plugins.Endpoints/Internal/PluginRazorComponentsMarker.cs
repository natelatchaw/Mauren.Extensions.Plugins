namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Marker service registered by <c>AddPluginRazorComponents&lt;TContract&gt;</c> so
/// <c>MapPluginRazorComponents&lt;TContract, TRootComponent&gt;</c> can verify that required
/// plugin Razor component services were registered for <typeparamref name="TContract"/>.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginRazorComponentsMarker<TContract>;

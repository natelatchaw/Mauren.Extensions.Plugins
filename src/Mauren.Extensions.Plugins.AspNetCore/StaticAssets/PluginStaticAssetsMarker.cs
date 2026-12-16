namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Marker service registered by <c>AddPluginStaticAssets&lt;TContract&gt;()</c> to indicate
/// that static web asset services have been configured for <typeparamref name="TContract"/>.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginStaticAssetsMarker<TContract>;
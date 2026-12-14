namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Marker service registered by <c>AddPluginEndpoints&lt;TContract&gt;</c> so
/// <c>MapPluginEndpoints&lt;TContract&gt;</c> can verify required services were added.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginEndpointsMarker<TContract> { }
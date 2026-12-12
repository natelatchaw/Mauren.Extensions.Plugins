using Mauren.Extensions.Plugins.Endpoints.Internal;

namespace Mauren.Extensions.Plugins.Endpoints;

/// <summary>
/// Options for configuring a contract-specific <see cref="PluginEndpointDataSource{TContract}"/>.
/// </summary>
public sealed class PluginEndpointOptions
{
    /// <summary>
    /// Gets or sets the strategy used to discover and map endpoints from plugin types.
    /// When <see langword="null"/>, <see cref="StartupEndpointRegistrationStrategy"/> is used.
    /// </summary>
    public IEndpointRegistrationStrategy? EndpointRegistrationStrategy { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginEndpointOptions"/> class.
    /// </summary>
    internal PluginEndpointOptions() { }
}

namespace Mauren.Extensions.Plugins.Endpoints.Configuration
{
    /// <summary>
    /// Options for configuring a contract-specific <see cref="PluginEndpointDataSource{TContract}"/>.
    /// </summary>
    public class PluginEndpointOptions
    {
        /// <summary>
        /// Gets or sets the strategy used to discover and map endpoints from plugin types.
        /// When <see langword="null"/>, <see cref="StartupEndpointRegistrationStrategy"/> is used.
        /// </summary>
        public IEndpointRegistrationStrategy? EndpointRegistrationStrategy { get; set; }
    }
}


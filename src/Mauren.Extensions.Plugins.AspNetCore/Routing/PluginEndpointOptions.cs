using System;
using System.Threading;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Options for configuring dynamic endpoint discovery, mapping, and unload draining
/// for a contract-specific plugin endpoint data source.
/// </summary>
public sealed class PluginEndpointOptions
{
    /// <summary>
    /// Gets or sets the strategy used to discover and map endpoints from plugin types.
    /// When <see langword="null"/>, a default convention-based <c>Startup.MapEndpoints</c> strategy is used.
    /// </summary>
    public IEndpointRegistrationStrategy? EndpointRegistrationStrategy { get; set; }

    /// <summary>
    /// Gets or sets the maximum amount of time to wait for in-flight HTTP requests to finish
    /// when unloading a plugin's endpoints before allowing container disposal to proceed.
    /// Defaults to 5 seconds. Use <see cref="Timeout.InfiniteTimeSpan"/> to wait indefinitely.
    /// </summary>
    ///
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when set to a negative value other than <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </exception>
    public TimeSpan UnloadDrainTimeout
    {
        get;
        set
        {
            if (value < TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value,
                    "Unload drain timeout must be non-negative or Timeout.InfiniteTimeSpan.");
            }

            field = value;
        }
    } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginEndpointOptions"/> class.
    /// </summary>
    public PluginEndpointOptions() { }
}

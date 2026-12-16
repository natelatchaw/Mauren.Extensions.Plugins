using System;

namespace Spike.Contracts;

/// <summary>
/// The shared plugin contract used by the debug-site spike. It lives in its own assembly so the host
/// (<c>AssemblyLoadContext.Default</c>) and the collectible plugin context must agree on its type identity.
/// </summary>
public interface ISpikePlugin
{
    /// <summary>
    /// Gets the display name of the plugin.
    /// </summary>
    String Name { get; }
}

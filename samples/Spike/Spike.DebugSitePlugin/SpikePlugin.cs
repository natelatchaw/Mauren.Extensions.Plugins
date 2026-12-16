using System;
using Spike.Contracts;

namespace Spike.DebugSitePlugin;

/// <summary>
/// The plugin's <see cref="ISpikePlugin"/> implementation. If the loader discovers this type, the contract's
/// type identity is shared correctly between the host and the collectible plugin context.
/// </summary>
public sealed class SpikePlugin : ISpikePlugin
{
    /// <inheritdoc />
    public String Name => "Debug Site Spike";
}

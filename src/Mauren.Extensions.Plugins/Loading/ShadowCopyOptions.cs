using System.IO;
using System;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Configuration options for <see cref="ShadowCopyPluginLoadContextFactory"/>.
/// </summary>
public sealed class ShadowCopyOptions
{
    /// <summary>
    /// Gets or sets the root directory under which per-session shadow-copy folders are created.
    /// Defaults to a subdirectory under <see cref="Path.GetTempPath"/>.
    /// </summary>
    public String BaseDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "Mauren.Extensions.Plugins", "ShadowCopy");

    /// <summary>
    /// Gets or sets whether subdirectories of the plugin folder (such as <c>runtimes/</c>
    /// native libraries and satellite resource assemblies) are copied alongside the plugin.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public Boolean CopySubdirectories { get; set; } = true;

    /// <summary>
    /// Gets or sets whether stale session directories belonging to terminated processes are
    /// best-effort deleted when the factory is initialized.
    /// Defaults to <see langword="false"/>.
    /// </summary>
    public Boolean CleanStaleSessionsOnStartup { get; set; }
}
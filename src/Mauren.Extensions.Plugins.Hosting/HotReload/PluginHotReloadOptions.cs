using System;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Hosting;

/// <summary>
/// Configuration options for automatic debounced plugin hot-reloading.
/// </summary>
public sealed class PluginHotReloadOptions
{
    /// <summary>
    /// Gets or sets the <see cref="IFileProvider"/> whose root or <see cref="Subpath"/>
    /// is watched for plugin changes.
    /// </summary>
    public IFileProvider? FileProvider { get; set; }

    /// <summary>
    /// Gets or sets an optional directory subpath within <see cref="FileProvider"/> to watch.
    /// Defaults to the root directory (<see cref="String.Empty"/>).
    /// </summary>
    public String Subpath { get; set; } = String.Empty;

    /// <summary>
    /// Gets or sets the glob filter passed to <see cref="IFileProvider.Watch"/>.
    /// Defaults to <c>"**/*"</c>.
    /// </summary>
    public String Filter { get; set; } = "**/*";

    /// <summary>
    /// Gets or sets the quiet window to wait after the last file-change notification before
    /// reconciling loaded plugins. Defaults to 500 milliseconds.
    /// </summary>
    public TimeSpan DebounceDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Gets or sets whether to run an initial scan immediately when the host starts.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public Boolean ScanOnStart { get; set; } = true;

    /// <summary>
    /// Gets or sets whether plugins whose source files disappear from the watched directory
    /// are automatically unloaded. Defaults to <see langword="true"/>.
    /// </summary>
    public Boolean UnloadRemovedPlugins { get; set; } = true;
}

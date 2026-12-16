using System;
using System.Collections.Generic;

namespace Spike.DebugShell;

/// <summary>
/// Host-supplied settings for the debug shell (title and extra stylesheets such as plugin CSS bundles).
/// </summary>
public sealed class ShellOptions
{
    /// <summary>
    /// Gets or sets the title displayed in the shell header.
    /// </summary>
    public String Title { get; set; } = "Plugin Debug Site";

    /// <summary>
    /// Gets the additional stylesheet URLs rendered in the document head.
    /// </summary>
    public List<String> Stylesheets { get; } = [];
}

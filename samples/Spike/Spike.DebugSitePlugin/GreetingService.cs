using System;
using System.Runtime.Loader;

namespace Spike.DebugSitePlugin;

/// <summary>
/// A plugin-scoped service, registered only in the plugin's child container.
/// </summary>
public sealed class GreetingService
{
    /// <summary>
    /// Gets the name of the <see cref="AssemblyLoadContext"/> this service's code is running in.
    /// </summary>
    public String LoadContextName =>
        AssemblyLoadContext.GetLoadContext(typeof(GreetingService).Assembly)?.Name ?? "?";

    /// <summary>
    /// Builds a greeting for <paramref name="name"/>.
    /// </summary>
    /// <param name="name">The name to greet.</param>
    /// <returns>The greeting.</returns>
    public String Greet(String name) => $"Hello, {name}!";
}

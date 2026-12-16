using System;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Represents a stylesheet exposed by a loaded plugin, including a cache-busting href.
/// </summary>
/// <param name="PluginId">The identifier of the owning plugin context.</param>
/// <param name="AssemblyName">The simple name of the plugin entry assembly.</param>
/// <param name="Href">The relative URL to render in a stylesheet link element.</param>
/// <param name="ETag">The strong content fingerprint for this stylesheet version.</param>
public sealed record PluginStylesheet(String PluginId, String AssemblyName, String Href, String ETag);
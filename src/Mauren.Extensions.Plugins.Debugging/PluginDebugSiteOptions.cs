using System;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins.Debugging;

/// <summary>
/// Options for configuring a self-hosted plugin debug site.
/// </summary>
public sealed class PluginDebugSiteOptions
{
    /// <summary>
    /// Gets or sets the path to the plugin assembly to load.
    /// Defaults to the entry assembly location when omitted.
    /// </summary>
    public String? PluginAssemblyPath { get; set; }

    /// <summary>
    /// Gets or sets an optional callback to configure <see cref="PluginLoaderOptions"/>
    /// for the debug site's plugin loader.
    /// </summary>
    public Action<PluginLoaderOptions>? ConfigureLoader { get; set; }

    /// <summary>
    /// Gets or sets an optional callback to register stand-in or fake host services
    /// that the production host would normally forward to the plugin.
    /// </summary>
    public Action<IServiceCollection>? ConfigureHostServices { get; set; }

    /// <summary>
    /// Gets the layout component type used by the debug shell router.
    /// When <see langword="null"/>, the built-in <c>DebugLayout</c> is used.
    /// </summary>
    public Type? LayoutType { get; private set; }

    /// <summary>
    /// Configures the debug shell router to render pages using <typeparamref name="TLayout"/>.
    /// </summary>
    /// <typeparam name="TLayout">The layout component type.</typeparam>
    /// <returns>This <see cref="PluginDebugSiteOptions"/> instance for chaining.</returns>
    public PluginDebugSiteOptions UseLayout<TLayout>() where TLayout : LayoutComponentBase
    {
        LayoutType = typeof(TLayout);
        return this;
    }
}

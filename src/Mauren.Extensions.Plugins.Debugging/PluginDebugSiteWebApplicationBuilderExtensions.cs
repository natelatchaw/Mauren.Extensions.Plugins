using System;
using System.Reflection;
using Mauren.Extensions.Plugins;
using Mauren.Extensions.Plugins.Debugging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

// ReSharper disable once CheckNamespace - WebApplicationBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Provides extension methods that turn a plugin project into a self-hosted debug site.
/// </summary>
public static class PluginDebugSiteWebApplicationBuilderExtensions
{
    /// <summary>
    /// Registers the plugin debug site services, loader, endpoints, and Blazor shell infrastructure
    /// for <typeparamref name="TContract"/> on <paramref name="builder"/>.
    /// </summary>
    /// <typeparam name="TContract">The plugin contract implemented by the plugin under development.</typeparam>
    /// <param name="builder">The <see cref="WebApplicationBuilder"/> to configure.</param>
    /// <param name="configure">An optional callback to customize the debug site.</param>
    /// <returns>The <paramref name="builder"/> instance for chaining.</returns>
    public static WebApplicationBuilder AddPluginDebugSite<TContract>(
        this WebApplicationBuilder builder,
        Action<PluginDebugSiteOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        PluginDebugSiteOptions options = new();
        configure?.Invoke(options);

        // Default to the running executable, which IS the plugin's build output in Debug.
        // Overridable so integration tests can point at a TestPluginCompiler output instead.
        String pluginPath = options.PluginAssemblyPath
            ?? Assembly.GetEntryAssembly()?.Location
            ?? throw new InvalidOperationException(
                "Unable to determine the plugin assembly path; set PluginDebugSiteOptions.PluginAssemblyPath.");

        // Serve shell + plugin static web assets from the build output even when the environment isn't Development.
        builder.WebHost.UseStaticWebAssets();

        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddPluginLoader<TContract>(builder.Configuration, loaderOptions =>
        {
            loaderOptions.ConfigureAssemblySharing(sharing => sharing.ShareAssembly<TContract>());
            options.ConfigureLoader?.Invoke(loaderOptions);
        });
        builder.Services.AddPluginHostedServices<TContract>();
        builder.Services.AddPluginEndpoints<TContract>();
        builder.Services.AddPluginRazorComponents<TContract>();

        builder.Services.TryAddSingleton(options);
        builder.Services.TryAddSingleton(new PluginDebugSiteTarget(pluginPath));
        builder.Services.TryAddSingleton<PluginDebugSiteState>();
        builder.Services.AddHostedService<PluginDebugSiteLoader<TContract>>();

        // Fakes/stand-ins for services the production host would normally forward.
        options.ConfigureHostServices?.Invoke(builder.Services);

        return builder;
    }

    /// <summary>
    /// Registers the plugin infrastructure for <typeparamref name="TContract"/>, builds the application,
    /// maps the debug shell and plugin endpoints, and schedules the current plugin assembly to load on startup.
    /// </summary>
    /// <typeparam name="TContract">The plugin contract implemented by the plugin under development.</typeparam>
    /// <param name="builder">The <see cref="WebApplicationBuilder"/> to configure.</param>
    /// <param name="configure">An optional callback to customize the debug site.</param>
    /// <returns>The built <see cref="WebApplication"/>, ready to run.</returns>
    public static WebApplication BuildPluginDebugSite<TContract>(
        this WebApplicationBuilder builder,
        Action<PluginDebugSiteOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddPluginDebugSite<TContract>(configure);

        WebApplication application = builder.Build();
        application.UseAntiforgery();
        application.MapPluginDebugSite<TContract>();
        return application;
    }
}

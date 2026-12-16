using System;
using Mauren.Extensions.Plugins.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

// ReSharper disable once CheckNamespace - Dependency Injection extensions
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering automatic plugin hot-reloading.
/// </summary>
public static class PluginHotReloadServiceCollectionExtensions
{
    /// <summary>
    /// Registers an opt-in background watcher that monitors a file provider and automatically
    /// loads, reloads, and unloads <typeparamref name="TContract"/> plugins.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract type.
    /// </typeparam>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to add services to.
    /// </param>
    ///
    /// <param name="configureOptions">
    /// Configures <see cref="PluginHotReloadOptions"/> for <typeparamref name="TContract"/>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection AddPluginHotReload<TContract>(
        this IServiceCollection services,
        Action<PluginHotReloadOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        services.AddOptions<PluginHotReloadOptions>(PluginHotReloadWatcher<TContract>.OptionsName)
            .Configure(configureOptions);

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHostedService, PluginHotReloadWatcher<TContract>>());

        return services;
    }
}

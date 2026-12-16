using System.Collections.Generic;
using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// Minimal empty <see cref="IConfiguration"/> used when no configuration instance is supplied
/// or registered in dependency injection.
/// </summary>
internal sealed class NullConfiguration : IConfiguration
{
    /// <summary>
    /// Gets the shared empty <see cref="IConfiguration"/> instance.
    /// </summary>
    public static readonly NullConfiguration Instance = new();

    /// <inheritdoc/>
    public String? this[String key]
    {
        get => null;
        set => throw new NotSupportedException("The null fallback configuration is read-only.");
    }

    /// <inheritdoc/>
    public IEnumerable<IConfigurationSection> GetChildren() => [];

    /// <inheritdoc/>
    public IChangeToken GetReloadToken() => NullConfigurationChangeToken.Instance;

    /// <inheritdoc/>
    public IConfigurationSection GetSection(String key) => new NullConfigurationSection(key);

    /// <summary>
    /// Minimal empty <see cref="IConfigurationSection"/> returned by <see cref="NullConfiguration"/>.
    /// </summary>
    ///
    /// <param name="key">
    /// The section key.
    /// </param>
    private sealed class NullConfigurationSection(String key) : IConfigurationSection
    {
        /// <inheritdoc/>
        public String? this[String key]
        {
            get => null;
            set => throw new NotSupportedException("The null fallback configuration is read-only.");
        }

        /// <inheritdoc/>
        public String Key { get; } = key;

        /// <inheritdoc/>
        public String Path { get; } = key;

        /// <inheritdoc/>
        public String? Value
        {
            get => null;
            set => throw new NotSupportedException("The null fallback configuration is read-only.");
        }

        /// <inheritdoc/>
        public IEnumerable<IConfigurationSection> GetChildren() => [];

        /// <inheritdoc/>
        public IChangeToken GetReloadToken() => NullConfigurationChangeToken.Instance;

        /// <inheritdoc/>
        public IConfigurationSection GetSection(String key) => new NullConfigurationSection($"{Path}:{key}");
    }

    /// <summary>
    /// Minimal non-signaling <see cref="IChangeToken"/> returned by <see cref="NullConfiguration"/>.
    /// </summary>
    private sealed class NullConfigurationChangeToken : IChangeToken
    {
        /// <summary>
        /// Gets the shared non-signaling <see cref="IChangeToken"/> instance.
        /// </summary>
        public static readonly NullConfigurationChangeToken Instance = new();

        /// <inheritdoc/>
        public Boolean HasChanged => false;

        /// <inheritdoc/>
        public Boolean ActiveChangeCallbacks => false;

        /// <inheritdoc/>
        public IDisposable RegisterChangeCallback(Action<Object?> callback, Object? state) => NoopDisposable.Instance;

        /// <summary>
        /// No-op <see cref="IDisposable"/> returned by <see cref="RegisterChangeCallback"/>.
        /// </summary>
        private sealed class NoopDisposable : IDisposable
        {
            /// <summary>
            /// Gets the shared no-op <see cref="IDisposable"/> instance.
            /// </summary>
            public static readonly NoopDisposable Instance = new();

            /// <inheritdoc/>
            public void Dispose() { }
        }
    }
}

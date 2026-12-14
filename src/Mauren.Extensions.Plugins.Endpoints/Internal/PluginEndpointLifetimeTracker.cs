using System;
using System.Collections.Generic;
using System.Threading;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Tracks host-lifetime <see cref="IDisposable"/> instances created outside the DI container
/// (such as per-call plugin endpoint data sources) and disposes them on host shutdown.
/// </summary>
internal sealed class PluginEndpointLifetimeTracker : IDisposable
{
    /// <summary>
    /// Synchronizes access to <see cref="_disposables"/> and <see cref="_disposed"/>.
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// The tracked disposables to clean up when the host shuts down.
    /// </summary>
    private readonly List<IDisposable> _disposables = [];

    /// <summary>
    /// Indicates whether this tracker has already been disposed.
    /// </summary>
    private Boolean _disposed;

    /// <summary>
    /// Registers <paramref name="disposable"/> to be disposed when this tracker is disposed.
    /// If the tracker has already been disposed, <paramref name="disposable"/> is disposed immediately.
    /// </summary>
    ///
    /// <param name="disposable">
    /// The disposable resource to track.
    /// </param>
    public void Track(IDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);

        Boolean alreadyDisposed;
        lock (_lock)
        {
            alreadyDisposed = _disposed;
            if (!alreadyDisposed)
            {
                _disposables.Add(disposable);
            }
        }

        if (alreadyDisposed)
        {
            disposable.Dispose();
        }
    }

    /// <inheritdoc/>
    void IDisposable.Dispose()
    {
        IDisposable[] toDispose;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            
            _disposed = true;
            toDispose = [.. _disposables];
            _disposables.Clear();
        }

        foreach (IDisposable disposable in toDispose)
        {
            disposable.Dispose();
        }
    }
}
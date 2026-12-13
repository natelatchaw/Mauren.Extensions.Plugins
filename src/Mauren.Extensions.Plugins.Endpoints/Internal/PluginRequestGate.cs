using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Tracks active HTTP requests executing against a plugin's endpoints and allows
/// plugin unload to stop admitting new requests while draining in-flight ones.
/// </summary>
internal sealed class PluginRequestGate
{
    /// <summary>
    /// Low bit (<c>1</c>) indicates draining has started; upper bits store the active request count shifted left by 1.
    /// </summary>
    private Int32 _state;

    /// <summary>
    /// Completed when draining has started and the active request count reaches zero.
    /// </summary>
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Attempts to enter the gate for an incoming request.
    /// </summary>
    ///
    /// <returns>
    /// <see langword="true"/> if the request was admitted and must call <see cref="Exit"/>;
    /// <see langword="false"/> if the plugin is draining or unloading.
    /// </returns>
    public Boolean TryEnter()
    {
        while (true)
        {
            Int32 current = Volatile.Read(ref _state);
            if ((current & 1) != 0)
                return false; // draining

            if (Interlocked.CompareExchange(ref _state, current + 2, current) == current)
                return true;
        }
    }

    /// <summary>
    /// Releases a slot previously acquired with <see cref="TryEnter"/>.
    /// </summary>
    public void Exit()
    {
        Int32 updated = Interlocked.Add(ref _state, -2);
        if (updated == 1) // draining bit set AND active count reached 0
        {
            _drained.TrySetResult();
        }
    }

    /// <summary>
    /// Stops admitting new requests and waits until all in-flight requests finish,
    /// <paramref name="timeout"/> elapses, or <paramref name="cancellationToken"/> is canceled.
    /// </summary>
    ///
    /// <param name="timeout">
    /// The maximum time to wait for active requests to drain.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token used to abort waiting early.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> representing the drain operation.
    /// </returns>
    public async Task DrainAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        Int32 current;
        do
        {
            current = Volatile.Read(ref _state);
            if ((current & 1) != 0)
                break;
        }
        while (Interlocked.CompareExchange(ref _state, current | 1, current) != current);

        if (Volatile.Read(ref _state) == 1)
            return; // no active requests

        try
        {
            await _drained.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}
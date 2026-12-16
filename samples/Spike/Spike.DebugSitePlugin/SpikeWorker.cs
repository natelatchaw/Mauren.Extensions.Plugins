using System;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Spike.DebugSitePlugin;

/// <summary>
/// A plugin <see cref="BackgroundService"/> used to verify that the host's HostedServiceManager starts it on load
/// and stops it on unload (watch the console output while using the dashboard's reload button).
/// </summary>
public sealed class SpikeWorker : BackgroundService
{
    private readonly ILogger<SpikeWorker> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpikeWorker"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public SpikeWorker(ILogger<SpikeWorker> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        String loadContextName = AssemblyLoadContext.GetLoadContext(typeof(SpikeWorker).Assembly)?.Name ?? "?";
        _logger.LogInformation("SpikeWorker started in load context {LoadContext}.", loadContextName);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
                _logger.LogInformation("SpikeWorker tick from {LoadContext}.", loadContextName);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on unload / shutdown.
        }

        _logger.LogInformation("SpikeWorker stopped in load context {LoadContext}.", loadContextName);
    }
}

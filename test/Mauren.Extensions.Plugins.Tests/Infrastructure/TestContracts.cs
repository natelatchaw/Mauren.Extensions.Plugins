using System.Collections.Concurrent;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins.Tests.Infrastructure;

/// <summary>
/// Primary plugin contract used across tests.
/// </summary>
public interface ITestPlugin
{
    String Name { get; }
}

/// <summary>
/// Secondary plugin contract used to test multi-contract loader scenarios.
/// </summary>
public interface ISecondaryTestPlugin
{
    String Tag { get; }
}

/// <summary>
/// Shared service contract registered by the host and optionally forwarded or overridden by plugins.
/// </summary>
public interface ISharedService
{
    String Source { get; }
}

/// <summary>
/// Open generic service contract used to test open-generic host service forwarding.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public interface ITestRepository<T>
{
    String Describe();
}

/// <summary>
/// Default host implementation of <see cref="ITestRepository{T}"/>.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public sealed class HostTestRepository<T> : ITestRepository<T>
{
    public String Describe() => $"HostRepo<{typeof(T).Name}>";
}

/// <summary>
/// Host singleton service that tracks whether it was disposed.
/// </summary>
public sealed class TrackingHostSingleton : ISharedService, IDisposable
{
    public String Source => "HostSingleton";
    public Boolean IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}

/// <summary>
/// Thread-safe event sink forwarded into plugins so tests can assert exact lifecycle,
/// disposal, hosted service, and endpoint call ordering without static cross-test coupling.
/// </summary>
public sealed class TestEventRecorder
{
    private readonly ConcurrentQueue<String> _events = new();
    private Int32 _counter;

    public IReadOnlyList<String> Events => _events.ToArray();

    public Boolean MapEndpointsEnabled { get; set; } = true;

    public String CurrentVersion { get; set; } = "v1";

    public void Record(String entry) => _events.Enqueue(entry);

    public Int32 NextCounter() => Interlocked.Increment(ref _counter);
}

/// <summary>
/// Custom module contract used to test custom <see cref="IServiceRegistrationStrategy"/> implementations.
/// </summary>
public interface ICustomServiceModule
{
    void Register(IServiceCollection services);
}

/// <summary>
/// Custom endpoint module contract used to test custom <see cref="Endpoints.IEndpointRegistrationStrategy"/> implementations.
/// </summary>
public interface ICustomEndpointModule
{
    void Map(IEndpointRouteBuilder endpoints);
}

/// <summary>
/// Sample strongly-typed options class used to verify <c>IOptions&lt;T&gt;</c> inside plugins.
/// </summary>
public sealed class SamplePluginSettings
{
    public String Message { get; set; } = String.Empty;
}

/// <summary>
/// Host-side service used for keyed and composite service provider tests.
/// </summary>
public sealed class HostOnlyService(String value = "from-host")
{
    public String Value { get; } = value;
}

/// <summary>
/// Host-side holder exposing a dynamically discovered plugin child component type
/// to host pages and cross-plugin pages in Razor component tests.
/// </summary>
public sealed class PluginWidgetHolder
{
    public Type? WidgetType { get; set; }
}

/// <summary>
/// Minimal Blazor root component shell used to test <c>AddRazorComponents&lt;TestRouterApp&gt;</c>.
/// </summary>
public sealed class TestRouterApp : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "id", "host-shell");
        builder.OpenComponent<Microsoft.AspNetCore.Components.Routing.Router>(2);
        builder.AddAttribute(3, "AppAssembly", typeof(TestRouterApp).Assembly);
        builder.AddAttribute(4, "Found", (RenderFragment<Microsoft.AspNetCore.Components.RouteData>)(routeData => foundBuilder =>
        {
            foundBuilder.OpenComponent<RouteView>(5);
            foundBuilder.AddAttribute(6, "RouteData", routeData);
            foundBuilder.CloseComponent();
        }));
        builder.CloseComponent();
        builder.CloseElement();
    }
}

/// <summary>
/// Host-owned routable Razor component used to verify that plugin Razor component discovery
/// does not duplicate host pages.
/// </summary>
[Route("/host-only-page")]
public sealed class HostOnlyPage : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.AddContent(0, "Host Page");
    }
}

/// <summary>
/// Host-owned routable Razor component that renders a dynamically supplied plugin child component
/// outside any plugin endpoint, verifying host-scope plugin DI activation.
/// </summary>
[Route("/host-widget-page")]
public sealed class HostWidgetHostPage : ComponentBase
{
    [Inject]
    private PluginWidgetHolder Holder { get; set; } = default!;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "section");
        builder.AddAttribute(1, "id", "host-widget-host");
        if (Holder.WidgetType is not null)
        {
            builder.OpenComponent(2, Holder.WidgetType);
            builder.CloseComponent();
        }
        builder.CloseElement();
    }
}

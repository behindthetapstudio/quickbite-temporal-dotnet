using System.Net.Http.Json;
using QuickBite.Core;

namespace QuickBite.Worker.Infrastructure;

/// <summary>Pushes events to the web app, which fans them out to browsers over Blazor's SignalR circuit.</summary>
public class HttpOrderEventPublisher(HttpClient http) : IOrderEventPublisher
{
    public async Task PublishAsync(OrderEvent orderEvent, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("/internal/events", orderEvent, ct);
        response.EnsureSuccessStatusCode();
    }
}

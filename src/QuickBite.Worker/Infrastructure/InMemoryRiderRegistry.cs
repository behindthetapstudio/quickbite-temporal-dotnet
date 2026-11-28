using System.Collections.Concurrent;
using QuickBite.Core;

namespace QuickBite.Worker.Infrastructure;

/// <summary>
/// Demo rider store. In production this is a database or a Redis geo index.
/// This in-memory state resets when the worker restarts; workflow state does NOT.
/// </summary>
public class InMemoryRiderRegistry(ILogger<InMemoryRiderRegistry> logger) : IRiderRegistry
{
    // riderId -> orderId currently holding the rider
    private readonly ConcurrentDictionary<string, string> reservations = new();

    public Task<RiderInfo?> FindNearestAvailableAsync(GeoPoint near, IReadOnlyCollection<string> exclude)
    {
        var nearest = RiderDirectory.All
            .Where(r => !reservations.ContainsKey(r.Id) && !exclude.Contains(r.Id))
            .OrderBy(r => Geo.DistanceKm(r.Location, near))
            .FirstOrDefault();
        return Task.FromResult(nearest);
    }

    public Task<bool> TryReserveAsync(string riderId, string orderId)
    {
        // Idempotent: if this order already holds the rider (activity retried), that's a success.
        var holder = reservations.GetOrAdd(riderId, orderId);
        var ok = holder == orderId;
        logger.LogInformation("Reserve {Rider} for {Order}: {Result}", riderId, orderId, ok ? "OK" : $"busy with {holder}");
        return Task.FromResult(ok);
    }

    public Task ReleaseAsync(string riderId, string orderId)
    {
        // Only the holder can release, so calling twice is safe.
        reservations.TryRemove(new KeyValuePair<string, string>(riderId, orderId));
        logger.LogInformation("Released {Rider} from {Order}", riderId, orderId);
        return Task.CompletedTask;
    }
}

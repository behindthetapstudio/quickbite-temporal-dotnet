namespace QuickBite.Core;

/// <summary>Task queue the worker polls and the web app starts workflows on.</summary>
public static class TaskQueues
{
    public const string Orders = "quickbite-orders";
}

// Order matters: comparisons like "stage >= PickedUp" are used for business rules.
public enum OrderStage
{
    Placed,
    AwaitingPayment,
    Paid,
    AwaitingRestaurant,
    Preparing,
    SearchingRider,
    AwaitingRiderResponse,
    RiderAssigned,
    PickedUp,
    Delivered,
    Cancelled,
    RestaurantRejected,
    NoRiderFound,
    PaymentExpired,
    PaymentFailed,
}

public enum Decision { Accepted, Rejected }

public record GeoPoint(double Lat, double Lng);

/// <summary>Demo knobs (seconds). Production values would be minutes.</summary>
public record OrderSettings(
    int PaymentWindowSeconds = 300,
    int RestaurantAcceptSeconds = 60,
    int KitchenSlaSeconds = 180,
    int RiderOfferSeconds = 30,
    int MaxRiderOffers = 5,
    int FeedbackDelaySeconds = 60,
    bool SimulateFlakyPayments = true);

public record OrderLine(string ItemId, int Quantity);

public record FoodOrder(
    string OrderId,
    string CustomerName,
    string Phone,
    string RestaurantId,
    List<OrderLine> Lines,
    GeoPoint DeliveryLocation,
    string DeliveryAddress,
    OrderSettings? Settings = null);

public record OrderQuote(decimal ItemsTotal, decimal DeliveryFee, decimal Total, string Summary);

public record RiderInfo(string Id, string Name, string Vehicle, GeoPoint Location);

public record MenuItem(string Id, string Name, decimal Price, bool Veg);

public record Restaurant(string Id, string Name, string Area, GeoPoint Location, IReadOnlyList<MenuItem> Menu);

public record TimelineEntry(DateTime At, string Message);

/// <summary>Returned by the workflow query: the single source of truth for every screen.</summary>
public record OrderStatus(
    string OrderId,
    OrderStage Stage,
    string CustomerName,
    string RestaurantId,
    string RestaurantName,
    string DeliveryAddress,
    string ItemsSummary,
    decimal? Total,
    decimal? DeliveryFee,
    string? GatewayOrderId,
    string? PaymentId,
    decimal RefundedAmount,
    int? PrepMinutes,
    string? OfferedRiderId,
    string? RiderId,
    string? RiderName,
    string? DeliveryOtp,
    int RiderOffers,
    IReadOnlyList<TimelineEntry> Timeline);

public record OrderResult(string OrderId, OrderStage FinalStage, decimal AmountCharged, string Summary);

/// <summary>Pushed from the worker to the web app so screens update in realtime.</summary>
public record OrderEvent(string OrderId, OrderStage Stage, string Message, string? RestaurantId, string? RiderId, DateTime At);

/// <summary>"Customer paid" notice. Arrives from the checkout callback, the gateway webhook, or both.</summary>
public record PaymentNotice(string GatewayOrderId, string PaymentId, string Source);

public record DeliveryJob(string OrderId, string RestaurantName, string RestaurantArea, string CustomerName, string DeliveryAddress, string Items);

// ---------------- Seed data (shared by worker and web) ----------------

public static class RestaurantDirectory
{
    public static readonly IReadOnlyList<Restaurant> All =
    [
        new("RST-1", "Namma Dosa Corner", "Jayanagar", new(12.9250, 77.5838),
        [
            new("D1", "Masala Dosa", 90, true),
            new("D2", "Rava Idli (2)", 70, true),
            new("D3", "Filter Coffee", 35, true),
        ]),
        new("RST-2", "Biryani Bhavan", "Koramangala", new(12.9352, 77.6245),
        [
            new("B1", "Chicken Dum Biryani", 260, false),
            new("B2", "Veg Biryani", 190, true),
            new("B3", "Mutton Biryani", 340, false),
        ]),
        new("RST-3", "Chai & Chaat Co.", "Indiranagar", new(12.9784, 77.6408),
        [
            new("C1", "Pani Puri", 60, true),
            new("C2", "Samosa Chaat", 80, true),
            new("C3", "Masala Chai", 30, true),
        ]),
    ];

    public static Restaurant Get(string id) => All.First(r => r.Id == id);
}

public static class RiderDirectory
{
    public static readonly IReadOnlyList<RiderInfo> All =
    [
        new("RDR-11", "Arjun",   "Scooter · KA-01-EV-2211", new(12.9300, 77.5900)),
        new("RDR-12", "Fatima",  "Bike · KA-03-HM-8812",    new(12.9400, 77.6200)),
        new("RDR-13", "Prakash", "E-cycle",                  new(12.9750, 77.6350)),
        new("RDR-14", "Divya",   "Scooter · KA-05-JK-4410", new(12.9150, 77.6100)),
        new("RDR-15", "Salman",  "Bike · KA-51-AB-0098",    new(12.9600, 77.6000)),
    ];

    public static RiderInfo? Find(string id) => All.FirstOrDefault(r => r.Id == id);
}

public static class DeliveryPoints
{
    public static readonly IReadOnlyList<(string Name, GeoPoint Point)> All =
    [
        ("Prestige Tech Park, Marathahalli", new(12.9416, 77.6959)),
        ("HSR Layout Sector 2", new(12.9116, 77.6474)),
        ("BTM Layout 2nd Stage", new(12.9166, 77.6101)),
        ("MG Road Metro", new(12.9755, 77.6066)),
        ("Basavanagudi Bull Temple Rd", new(12.9422, 77.5687)),
    ];
}

public static class Geo
{
    /// <summary>Great-circle distance in km.</summary>
    public static double DistanceKm(GeoPoint a, GeoPoint b)
    {
        const double r = 6371;
        double dLat = ToRad(b.Lat - a.Lat), dLng = ToRad(b.Lng - a.Lng);
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(ToRad(a.Lat)) * Math.Cos(ToRad(b.Lat)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * r * Math.Asin(Math.Sqrt(h));
    }

    private static double ToRad(double deg) => deg * Math.PI / 180;
}

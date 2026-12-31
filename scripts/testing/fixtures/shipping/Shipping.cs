using System;
using System.IO;
using System.Text.Json;
using Geex;

namespace Shipping;

public sealed class DeliveryMode : Enumeration<DeliveryMode>
{
    public static DeliveryMode Pickup { get; } = FromNameAndValue(nameof(Pickup), "counter-pickup");
    public static DeliveryMode Courier { get; } = FromNameAndValue(nameof(Courier), "courier");
}

public sealed record Parcel(string Order, string Delivery = Enumerations.DeliveryMode.Pickup);

public static class ShippingDesk
{
    public static void Main(string[] args)
    {
        var pickup = new Parcel("A-102");
        var courier = new Parcel("B-301", Enumerations.DeliveryMode.Courier);
        var saved = args.Length == 0 ? JsonSerializer.Serialize(new[] { pickup, courier }) : File.ReadAllText(args[0]);
        var orders = JsonSerializer.Deserialize<Parcel[]>(saved);
        if (orders is not [var first, var second] || first != pickup || second != courier ||
            first.Delivery != "counter-pickup" || DeliveryMode.FromValue(first.Delivery) != DeliveryMode.Pickup ||
            second.Delivery != "courier" || DeliveryMode.FromValue(second.Delivery) != DeliveryMode.Courier)
            throw new InvalidOperationException("The shipping desk received the wrong delivery instructions.");
        Console.WriteLine(JsonSerializer.Serialize(orders));
    }
}

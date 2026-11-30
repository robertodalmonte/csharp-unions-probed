// System.Text.Json: the article's serialization samples, under the default options it uses and
// under JsonSerializerOptions.Web, which is what ASP.NET Core uses.
public static partial class Cases
{
    const string Customer = """
        public sealed record CardDetails(string Number, string Holder);
        public sealed record PayPalDetails(string Email);

        [JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
        public union CustomerPayment(CardDetails, PayPalDetails);

        """;

    const string Try = """
        static void Try(string label, Func<object?> f)
        {
            try { Console.WriteLine($"{label}: {f()}"); }
            catch (Exception e) { Console.WriteLine($"{label}: THREW {e.GetType().Name}: {e.Message.Split('\n')[0].Trim()}"); }
        }

        """;

    public static readonly Case[] Json =
    [
        new("J01", "OrderReference(int, string) serializes as the bare case and reads back by token type (default options)",
            Wrap("""
                OrderReference byId = 42;
                OrderReference byNumber = "EXT-1042";
                Console.WriteLine(JsonSerializer.Serialize(byId));
                Console.WriteLine(JsonSerializer.Serialize(byNumber));
                var fromNumber = JsonSerializer.Deserialize<OrderReference>("42");
                var fromString = JsonSerializer.Deserialize<OrderReference>("\"EXT-1042\"");
                Console.WriteLine(fromNumber.Value is int);
                Console.WriteLine(fromString.Value is string);
                """, Pay)),

        new("J02", "The same two reads under JsonSerializerOptions.Web (what an ASP.NET Core body and HttpClient use)",
            Wrap("""
                Try("42", () => JsonSerializer.Deserialize<OrderReference>("42", JsonSerializerOptions.Web).Value);
                Try("\"EXT-1042\"", () => JsonSerializer.Deserialize<OrderReference>("\"EXT-1042\"", JsonSerializerOptions.Web).Value);
                """, Pay, Try)),

        new("J03", "The structural classifier picks the case by property names; zero or several matches throw",
            Wrap("""
                Try("default, {\"Email\"}", () => JsonSerializer.Deserialize<CustomerPayment>("{\"Email\":\"john@example.com\"}").Value);
                Try("default, {\"email\"}", () => JsonSerializer.Deserialize<CustomerPayment>("{\"email\":\"john@example.com\"}").Value);
                Try("Web, {\"email\"}", () => JsonSerializer.Deserialize<CustomerPayment>("{\"email\":\"john@example.com\"}", JsonSerializerOptions.Web).Value);
                Try("Web, card", () => JsonSerializer.Deserialize<CustomerPayment>("{\"number\":\"4111\",\"holder\":\"John\"}", JsonSerializerOptions.Web).Value);
                Try("Web, {}", () => JsonSerializer.Deserialize<CustomerPayment>("{}", JsonSerializerOptions.Web).Value);
                Try("Web, both", () => JsonSerializer.Deserialize<CustomerPayment>("{\"number\":\"4111\",\"holder\":\"John\",\"email\":\"a@b.c\"}", JsonSerializerOptions.Web).Value);
                Try("Web, card with holder missing", () => JsonSerializer.Deserialize<CustomerPayment>("{\"number\":\"4111\"}", JsonSerializerOptions.Web).Value);
                Try("Web, typo emial", () => JsonSerializer.Deserialize<CustomerPayment>("{\"emial\":\"a@b.c\"}", JsonSerializerOptions.Web).Value);
                """, Customer, Try)),

        new("J04", "A closed hierarchy with InferClosedTypePolymorphism writes $type and reads it back",
            Wrap("""
                ShipmentStatus status = new InTransit("DHL", "JD014600006281234567");
                var json = JsonSerializer.Serialize(status);
                Console.WriteLine(json);
                var restored = JsonSerializer.Deserialize<ShipmentStatus>(json);
                Console.WriteLine(restored is InTransit);
                Try("no $type", () => JsonSerializer.Deserialize<ShipmentStatus>("{\"Carrier\":\"DHL\",\"TrackingNumber\":\"JD01\"}"));
                Try("$type not first", () => JsonSerializer.Deserialize<ShipmentStatus>("{\"Carrier\":\"DHL\",\"$type\":\"InTransit\",\"TrackingNumber\":\"JD01\"}"));
                """, """
                [JsonPolymorphic(InferClosedTypePolymorphism = true)]
                public closed record class ShipmentStatus;
                public record class Pending(DateTime CreatedAt) : ShipmentStatus;
                public record class Dispatched(string Carrier) : ShipmentStatus;
                public record class InTransit(string Carrier, string TrackingNumber) : ShipmentStatus;
                public record class Delivered(DateTime DeliveredAt) : ShipmentStatus;
                public record class Cancelled(string Reason) : ShipmentStatus;
                """, Try)),
    ];
}

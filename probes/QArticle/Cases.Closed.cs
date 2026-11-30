// Closed hierarchies and the closed-enum proposal.
public static partial class Cases
{
    public static readonly Case[] Closed =
    [
        new("C01", "A positional switch over the closed ShipmentStatus hierarchy is exhaustive with no default arm",
            Wrap("""
                Console.WriteLine(Describe(new InTransit("DHL", "JD01")));
                Console.WriteLine(CanCancel(new Pending(DateTime.UnixEpoch)));
                Console.WriteLine(CanCancel(new Delivered(DateTime.UnixEpoch)));
                """, Ship, """
                public static string Describe(ShipmentStatus status) => status switch
                {
                    Pending(var createdAt) => $"Pending since {createdAt:yyyy-MM-dd}",
                    Dispatched(var carrier) => $"Dispatched with {carrier}",
                    InTransit(var carrier, var trackingNumber) => $"In transit with {carrier}, tracking {trackingNumber}",
                    Delivered(var deliveredAt) => $"Delivered on {deliveredAt:yyyy-MM-dd}",
                    Cancelled(var reason) => $"Cancelled: {reason}"
                };
                public static bool CanCancel<TStatus>(TStatus status) where TStatus : ShipmentStatus => status switch
                {
                    Pending or Dispatched => true,
                    InTransit or Delivered or Cancelled => false
                };
                """)),

        new("C02", "The constrained type parameter with one case left out still warns",
            Wrap("", Ship, """
                public static bool CanCancel<TStatus>(TStatus status) where TStatus : ShipmentStatus => status switch
                {
                    Pending or Dispatched => true,
                    InTransit or Delivered => false
                };
                """)),

        new("C03", "'You can't combine closed with sealed, static or abstract (error CS9381)': one code or two?",
            Wrap("", """
                public closed sealed class A1;
                public closed static class A2;
                public closed abstract class A3;
                """)),

        new("C04", "Generic closed hierarchies; an unused type parameter is CS9383",
            Wrap("", """
                public closed record class Tree<T>;
                public record class Leaf<T>(T Value) : Tree<T>;
                public record class Branch<T>(Tree<T> Left, Tree<T> Right) : Tree<T>;
                public record class Constant<U>(U Value) : Tree<int>;
                """)),

        new("C05", "A nullable closed input with no null arm",
            Wrap("", Ship, """
                public static string DescribeOrUnknown(ShipmentStatus? status) => status switch
                {
                    Pending => "Pending",
                    Dispatched => "Dispatched",
                    InTransit => "In transit",
                    Delivered => "Delivered",
                    Cancelled => "Cancelled"
                };
                """)),

        new("C06", "'Closed enums are not part of C# 15': what the released compiler says to one",
            Wrap("""
                ShipmentPriority priority = (ShipmentPriority)10;
                Console.WriteLine(priority);
                """, """
                public closed enum ShipmentPriority
                {
                    Standard,
                    Express,
                    Overnight
                }
                """)),

        new("C07", "A case of a closed hierarchy that is not sealed can be derived from: the article's own Delivered",
            Wrap("""
                ShipmentStatus s = new Returned(DateTime.UnixEpoch, "damaged");
                Console.WriteLine(s is Delivered);
                Console.WriteLine(s.GetType().Name);
                """, Ship + """
                public record class Returned(DateTime DeliveredAt, string Why) : Delivered(DeliveredAt);
                """)),
    ];
}

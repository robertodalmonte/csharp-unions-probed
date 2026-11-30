// Declaring a union, pattern matching, null and default, union bodies.
public static partial class Cases
{
    const string NoNullArm = """
        static string Name(PaymentMethod p) => p switch
        {
            CreditCard => "card",
            PayPal => "paypal",
            BankTransfer => "bank transfer"
        };

        """;

    const string Shipping = """
        public record class FlatRate(decimal Amount);
        public record class PerKilogram(decimal PricePerKg, decimal MinimumCharge);
        public record class FreeShipping(decimal MinimumOrderTotal);

        """;

    public static readonly Case[] Language =
    [
        new("D01", "Implicit conversion from each case; Value holds the current case",
            Wrap("""
                PaymentMethod payment = new PayPal("john@example.com");
                Console.WriteLine(payment.Value);
                payment = new CreditCard("4111111111111111", "John Doe", new DateOnly(2028, 12, 1));
                Console.WriteLine(payment.Value.GetType().Name);
                OrderReference byId = 42;
                OrderReference byNumber = "EXT-1042";
                Console.WriteLine($"{byId.Value} {byNumber.Value}");
                """, Pay)),

        new("D02", "A non-case type is rejected: CS0029",
            Wrap("""
                PaymentMethod payment = "oops";
                """, Pay)),

        new("D03", "What the compiler generates: a struct with [Union], IUnion, one constructor per case, object? Value",
            Wrap("""
                var t = typeof(PaymentMethod);
                Console.WriteLine($"IsValueType {t.IsValueType}; attributes {string.Join(", ", t.GetCustomAttributes(false).Select(a => a.GetType().FullName))}");
                Console.WriteLine($"interfaces {string.Join(", ", t.GetInterfaces().Select(i => i.FullName))}");
                Console.WriteLine($"constructors {string.Join(" | ", t.GetConstructors().Select(c => c.ToString()))}");
                Console.WriteLine($"Value: {t.GetProperty("Value")!.PropertyType.Name}; fields {t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Length}");
                Option<int> some = new Some<int>(5);
                Console.WriteLine(some.Value);
                """, Pay + """
                public record class None;
                public record class Some<T>(T Value);
                public union Option<T>(None, Some<T>);
                """)),

        new("P01", "A switch over all cases needs no discard arm",
            Wrap("""
                Console.WriteLine(Describe(new CreditCard("4111111111111111", "John Doe", new DateOnly(2028, 12, 1))));
                Console.WriteLine(GetFee(new CreditCard("371111111111111", "J", new DateOnly(2028, 12, 1)), 100m));
                Console.WriteLine(GetFee(new PayPal("a@b.c"), 100m));
                """, Pay, """
                public static string Describe(PaymentMethod payment) => payment switch
                {
                    CreditCard card => $"Card ending in {card.Number[^4..]}",
                    PayPal paypal => $"PayPal account {paypal.Email}",
                    BankTransfer transfer => $"Bank transfer to {transfer.Iban}"
                };
                public static decimal GetFee(PaymentMethod payment, decimal amount) => payment switch
                {
                    CreditCard { Number: ['3', ..] } => amount * 0.035m,
                    CreditCard => amount * 0.029m,
                    PayPal => Math.Round(amount * 0.034m + 0.30m, 2),
                    BankTransfer => 0m
                };
                """)),

        new("P02", "A missing case is warning CS8509 naming 'BankTransfer'",
            Wrap("""
                PaymentMethod payment = new PayPal("a@b.c");
                var name = payment switch
                {
                    CreditCard => "card",
                    PayPal => "paypal"
                };
                Console.WriteLine(name);
                """, Pay)),

        new("P03", "A type pattern unwraps; a property pattern with no type applies to the union itself",
            Wrap("""
                PaymentMethod payment = new PayPal("john@example.com");
                Console.WriteLine(payment is PayPal { Email: "john@example.com" });
                Console.WriteLine(payment is { Value: PayPal });
                """, Pay)),

        new("P04", "payment is { Email: ... } is CS0117",
            Wrap("""
                PaymentMethod payment = new PayPal("john@example.com");
                Console.WriteLine(payment is { Email: "john@example.com" });
                """, Pay)),

        new("P05", "payment is PaymentMethod is CS8121",
            Wrap("""
                PaymentMethod payment = new PayPal("john@example.com");
                Console.WriteLine(payment is PaymentMethod);
                """, Pay)),

        new("P06", "'3 patterns don't unwrap: discard, var and not': a list pattern does not unwrap either",
            Wrap("""
                OneOrMore<int> many = new[] { 1, 2 };
                Console.WriteLine(many is [1, 2]);
                """, "public union OneOrMore<T>(T, IEnumerable<T>);\n")),

        new("N01", "The article's default sample: with a null arm it prints 'no payment method'",
            Wrap("""
                PaymentMethod empty = default;
                Console.WriteLine(empty.Value is null);
                var description = empty switch
                {
                    CreditCard => "card",
                    PayPal => "paypal",
                    BankTransfer => "bank transfer",
                    null => "no payment method"
                };
                Console.WriteLine(description);
                """, Pay)),

        new("N02", "'When the union may be empty, it asks you to handle null': the same sample with the null arm removed",
            Wrap("""
                PaymentMethod empty = default;
                try
                {
                    var description = empty switch
                    {
                        CreditCard => "card",
                        PayPal => "paypal",
                        BankTransfer => "bank transfer"
                    };
                    Console.WriteLine(description);
                }
                catch (Exception e) { Console.WriteLine($"local assigned default: THREW {e.GetType().Name}"); }

                try { Console.WriteLine(Name(new PaymentMethod())); }
                catch (Exception e) { Console.WriteLine($"new PaymentMethod(): THREW {e.GetType().Name}"); }

                var slots = new PaymentMethod[1];
                try { Console.WriteLine(Name(slots[0])); }
                catch (Exception e) { Console.WriteLine($"array slot: THREW {e.GetType().Name}"); }

                try { Console.WriteLine(Name(default)); }
                catch (Exception e) { Console.WriteLine($"default argument: THREW {e.GetType().Name}"); }
                """, Pay, NoNullArm)),

        new("N03", "PaymentMethod? with no null arm: the compiler does ask (the control for N02)",
            Wrap("""
                Console.WriteLine(Name(new PayPal("a@b.c")));
                """, Pay, """
                static string Name(PaymentMethod? p) => p switch
                {
                    CreditCard => "card",
                    PayPal => "paypal",
                    BankTransfer => "bank transfer"
                };
                """)),

        new("N04", "For PaymentMethod?, null matches both a missing union and a union with an empty Value",
            Wrap("""
                Console.WriteLine(DescribeOptional(null));
                Console.WriteLine(DescribeOptional(default(PaymentMethod)));
                Console.WriteLine(DescribeOptional(new PayPal("a@b.c")));
                """, Pay, """
                public static string DescribeOptional(PaymentMethod? payment) => payment switch
                {
                    CreditCard card => $"Card ending in {card.Number[^4..]}",
                    PayPal paypal => $"PayPal account {paypal.Email}",
                    BankTransfer transfer => $"Bank transfer to {transfer.Iban}",
                    null => "No payment method selected"
                };
                """)),

        new("B01", "The ShippingRate union body, verbatim, with its two outputs and a default rate",
            Wrap("""
                ShippingRate rate = new PerKilogram(PricePerKg: 2.5m, MinimumCharge: 5m);
                Console.WriteLine($"{rate.Name}: {rate.Calculate(weightKg: 4, orderTotal: 120m)}");
                var flat = ShippingRate.Flat(7.5m);
                Console.WriteLine($"{flat.Name}: {flat.Calculate(weightKg: 1, orderTotal: 20m)}");
                ShippingRate none = default;
                Console.WriteLine($"default: {none.Name}");
                """, Shipping + """
                public union ShippingRate(FlatRate, PerKilogram, FreeShipping)
                {
                    public decimal Calculate(decimal weightKg, decimal orderTotal) => this switch
                    {
                        FlatRate flat => flat.Amount,
                        PerKilogram perKg => Math.Max(perKg.PricePerKg * weightKg, perKg.MinimumCharge),
                        FreeShipping free when orderTotal >= free.MinimumOrderTotal => 0m,
                        FreeShipping => 9.99m,
                        _ => throw new InvalidOperationException("The shipping rate has no value.")
                    };

                    public string Name => this switch
                    {
                        FlatRate => "Flat rate",
                        PerKilogram => "Per kilogram",
                        FreeShipping => "Free shipping",
                        _ => "Unknown"
                    };

                    public static ShippingRate Flat(decimal amount) => new FlatRate(amount);
                }
                """)),

        new("B02", "The article's '_' arm with a fourth case added and not handled: no diagnostic, the new case is 'Unknown'",
            Wrap("""
                ShippingRate rate = new Pickup("Milan");
                Console.WriteLine(rate.Name);
                """, Shipping + """
                public record class Pickup(string Store);
                public union ShippingRate(FlatRate, PerKilogram, FreeShipping, Pickup)
                {
                    public string Name => this switch
                    {
                        FlatRate => "Flat rate",
                        PerKilogram => "Per kilogram",
                        FreeShipping => "Free shipping",
                        _ => "Unknown"
                    };
                }
                """)),

        new("B03", "The same body with 'null' in place of '_': the fourth case is CS8509",
            Wrap("""
                ShippingRate rate = new Pickup("Milan");
                Console.WriteLine(rate.Name);
                """, Shipping + """
                public record class Pickup(string Store);
                public union ShippingRate(FlatRate, PerKilogram, FreeShipping, Pickup)
                {
                    public string Name => this switch
                    {
                        FlatRate => "Flat rate",
                        PerKilogram => "Per kilogram",
                        FreeShipping => "Free shipping",
                        null => "Unknown"
                    };
                }
                """)),

        new("B04", "OneOrMore<T> with its AsEnumerable body, verbatim, plus a default one",
            Wrap("""
                OneOrMore<string> tag = "express";
                OneOrMore<string> tags = new[] { "fragile", "insured" };
                Console.WriteLine(string.Join(", ", tag.AsEnumerable()));
                Console.WriteLine(string.Join(", ", tags.AsEnumerable()));
                OneOrMore<string> none = default;
                Console.WriteLine(none.AsEnumerable().Count());
                """, """
                public union OneOrMore<T>(T, IEnumerable<T>)
                {
                    public IEnumerable<T> AsEnumerable() => this switch
                    {
                        T single => [single],
                        IEnumerable<T> many => many,
                        null => []
                    };
                }
                """)),

        new("B05", "Union body rules: state is CS9373, a non-delegating constructor CS9375",
            Wrap("", Shipping + """
                public union R1(FlatRate, PerKilogram) { private int _count; }
                public union R2(FlatRate, PerKilogram) { public int Count { get; set; } }
                public union R3(FlatRate, PerKilogram) { public R3(int a, int b) { } }
                """)),

        new("B06", "Union body rules: a public single-parameter constructor",
            Wrap("", Shipping + """
                public union R4(FlatRate, PerKilogram) { public R4(string text) : this(new FlatRate(0m)) { } }
                """)),
    ];
}

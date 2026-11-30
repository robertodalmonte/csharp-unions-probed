// The union-aware Result<TValue>, the non-boxing Quantity, the class-based union, IUnion at runtime.
public static partial class Cases
{
    // the article's "simplified version" and its union member provider, merged as the article describes
    const string Result = """
        public sealed record Error(string Code, string Message);
        public sealed record ShipmentResponse(string Number, int OrderId, string Carrier);

        [Union]
        public readonly record struct Result<TValue> : Result<TValue>.IUnionMembers
        {
            private Result(TValue value) => Value = value;
            private Result(Error error) => Errors = [error];
            private Result(List<Error> errors) => Errors = errors;

            public bool IsSuccess => Errors is null or [];
            public bool IsError => Errors.Count > 0;
            public List<Error> Errors { get; } = [];

            public TValue? Value
            {
                get
                {
                    if (IsError)
                    {
                        throw new InvalidOperationException("Check IsSuccess or IsError before accessing the Value.");
                    }

                    return field;
                }
            }

            public static implicit operator Result<TValue>(TValue value) => new(value);
            public static implicit operator Result<TValue>(Error error) => new(error);
            public static implicit operator Result<TValue>(List<Error> errors) => new(errors);

            public interface IUnionMembers
            {
                static Result<TValue> Create(TValue value) => new(value);

                static Result<TValue> Create(List<Error> errors) => new(errors);

                object? Value { get; }
            }

            object? IUnionMembers.Value => IsError ? Errors : Value;
        }

        """;

    const string MapResult = """
        static string Map(Result<ShipmentResponse> result) => result switch
        {
            ShipmentResponse shipment => $"200 {shipment.Number}",
            List<Error> errors => $"problem with {errors.Count} error(s)"
        };

        """;

    // the article's Quantity; the only additions are the three trace lines
    const string Quantity = """
        [Union]
        public readonly struct Quantity : IUnion
        {
            private readonly int _units;
            private readonly decimal _kilograms;
            private readonly byte _tag; // 0 = none, 1 = units, 2 = kilograms

            public Quantity(int units) { _units = units; _tag = 1; }
            public Quantity(decimal kilograms) { _kilograms = kilograms; _tag = 2; }

            public object? Value
            {
                get
                {
                    if (Trace.On) Console.WriteLine("    [Value read]");
                    return _tag switch { 1 => _units, 2 => _kilograms, _ => null };
                }
            }

            public bool HasValue { get { if (Trace.On) Console.WriteLine("    [HasValue read]"); return _tag != 0; } }

            public bool TryGetValue(out int units)
            {
                if (Trace.On) Console.WriteLine("    [TryGetValue(out int)]");
                units = _units;
                return _tag == 1;
            }

            public bool TryGetValue(out decimal kilograms)
            {
                if (Trace.On) Console.WriteLine("    [TryGetValue(out decimal)]");
                kilograms = _kilograms;
                return _tag == 2;
            }
        }
        public static class Trace { public static bool On; }

        """;

    public static readonly Case[] Custom =
    [
        new("R01", "Result<TValue> becomes a union through [Union] and a nested IUnionMembers; the two-arm switch is exhaustive",
            Wrap("""
                Result<ShipmentResponse> ok = new ShipmentResponse("SHP-00001", 1, "DHL");
                Result<ShipmentResponse> notFound = new Error("Shipment.NotFound", "not found");
                Result<ShipmentResponse> invalid = new List<Error> { new("a", "b"), new("c", "d") };
                Console.WriteLine(Map(ok));
                Console.WriteLine(Map(notFound));
                Console.WriteLine(Map(invalid));
                """, Result, MapResult)),

        new("R02", "The same type: default(Result<T>), a success holding null, ToString, and 'every union implements IUnion'",
            Wrap("""
                Result<ShipmentResponse> ok = new ShipmentResponse("SHP-00001", 1, "DHL");
                Result<ShipmentResponse> notFound = new Error("Shipment.NotFound", "not found");
                Console.WriteLine($"ok is IUnion: {(object)ok is IUnion}");
                Console.WriteLine($"interfaces: {string.Join(", ", typeof(Result<ShipmentResponse>).GetInterfaces().Select(i => i.Name))}");
                try { Console.WriteLine(Map(default)); }
                catch (Exception e) { Console.WriteLine($"default(Result<T>) in the switch: THREW {e.GetType().Name}"); }
                Result<ShipmentResponse> nullSuccess = (ShipmentResponse)null!;
                try { Console.WriteLine(Map(nullSuccess)); }
                catch (Exception e) { Console.WriteLine($"success holding null in the switch: THREW {e.GetType().Name}"); }
                Console.WriteLine($"ok.ToString(): {ok}");
                try { Console.WriteLine($"notFound.ToString(): {notFound}"); }
                catch (Exception e) { Console.WriteLine($"notFound.ToString(): THREW {e.GetType().Name}: {e.Message}"); }
                """, Result, MapResult)),

        new("R03", "'Your existing implicit operators still win over union conversions': an operator that tags its input",
            Wrap("""
                Tagged a = 5;
                Console.WriteLine(((Tagged.IUnionMembers)a).Value);
                Console.WriteLine(a is Wrapped { Via: "user-defined operator" });
                """, """
                public record class Wrapped(int N, string Via);
                [Union]
                public readonly struct Tagged : Tagged.IUnionMembers
                {
                    private readonly object? _value;
                    private Tagged(object? value, bool _) => _value = value;
                    public static implicit operator Tagged(int n) => new(new Wrapped(n, "user-defined operator"), true);
                    public interface IUnionMembers
                    {
                        static Tagged Create(int n) => new(new Wrapped(n, "union Create"), true);
                        static Tagged Create(Wrapped w) => new(w, true);
                        object? Value { get; }
                    }
                    object? IUnionMembers.Value => _value;
                }
                """)),

        new("Q01", "'The compiler uses TryGetValue for type patterns and HasValue for null checks': traced",
            Wrap("""
                Quantity units = 12;
                Quantity weight = 2.5m;
                Trace.On = true;
                Console.WriteLine("switch on 12:");
                Console.WriteLine(Describe(units));
                Console.WriteLine("switch on 2.5m:");
                Console.WriteLine(Describe(weight));
                Console.WriteLine("units is null:");
                Console.WriteLine(units is null);
                Console.WriteLine("units is not null:");
                Console.WriteLine(units is not null);
                Console.WriteLine("weight is int:");
                Console.WriteLine(weight is int);
                Console.WriteLine("units is 12:");
                Console.WriteLine(units is 12);
                Console.WriteLine("units is > 10:");
                Console.WriteLine(units is > 10);
                Console.WriteLine("units is object o:");
                Console.WriteLine(units is object o);
                Console.WriteLine("default in the switch (no null arm, no warning):");
                try { Console.WriteLine(Describe(default)); }
                catch (Exception e) { Console.WriteLine($"THREW {e.GetType().Name}"); }
                """, Quantity, """
                public static string Describe(Quantity quantity) => quantity switch
                {
                    int units => $"{units} pcs",
                    decimal kilograms => $"{kilograms} kg"
                };
                """)),

        new("Q02", "Allocations: 1,000 values created and matched, generated union against the non-boxing one",
            Wrap("""
                Console.WriteLine($"pointer size {IntPtr.Size}");
                Run1(); Run2();   // warm up
                long before = GC.GetAllocatedBytesForCurrentThread();
                decimal a = Run1();
                long mid = GC.GetAllocatedBytesForCurrentThread();
                decimal b = Run2();
                long after = GC.GetAllocatedBytesForCurrentThread();
                Console.WriteLine($"generated union: {mid - before} B; non-boxing union: {after - mid} B; sums equal {a == b}");
                """, Quantity + "public union BoxedQuantity(int, decimal);\n", """
                static decimal M(BoxedQuantity q) => q switch { int u => u, decimal k => k };
                static decimal M(Quantity q) => q switch { int u => u, decimal k => k };
                static decimal Run1()
                {
                    decimal sum = 0;
                    for (int i = 0; i < 1000; i++)
                    {
                        BoxedQuantity q;
                        if (i % 2 == 0) q = i; else q = (decimal)i;
                        sum += M(q);
                    }
                    return sum;
                }
                static decimal Run2()
                {
                    decimal sum = 0;
                    for (int i = 0; i < 1000; i++)
                    {
                        Quantity q;
                        if (i % 2 == 0) q = i; else q = (decimal)i;
                        sum += M(q);
                    }
                    return sum;
                }
                """)),

        new("K01", "A class-based union: null matches both a null reference and a null Value",
            Wrap("""
                Console.WriteLine(Describe(new ShipmentLookup(new Shipment("SHP-1", "DHL"))));
                Console.WriteLine(Describe(new ShipmentLookup(new ShipmentNotFound("SHP-404"))));
                Console.WriteLine(Describe(null));
                Console.WriteLine(Describe(new ShipmentLookup((Shipment)null!)));
                ShipmentLookup viaConversion = new Shipment("SHP-2", "UPS");
                Console.WriteLine(Describe(viaConversion));
                """, """
                public record class Shipment(string Number, string Carrier);
                public record class ShipmentNotFound(string Number);

                [Union]
                public sealed class ShipmentLookup : IUnion
                {
                    public ShipmentLookup(Shipment shipment) => Value = shipment;
                    public ShipmentLookup(ShipmentNotFound notFound) => Value = notFound;

                    public object? Value { get; }
                }
                """, """
                public static string Describe(ShipmentLookup? lookup) => lookup switch
                {
                    Shipment shipment => $"{shipment.Number} ships with {shipment.Carrier}",
                    ShipmentNotFound notFound => $"Shipment {notFound.Number} not found",
                    null => "No lookup"
                };
                """)),

        new("K02", "Detecting a union at runtime through IUnion on a boxed value",
            Wrap("""
                object boxed = (PaymentMethod)new PayPal("john@example.com");
                if (boxed is IUnion { Value: PayPal paypal })
                {
                    Console.WriteLine($"Union with PayPal {paypal.Email}");
                }
                """, Pay)),
    ];
}

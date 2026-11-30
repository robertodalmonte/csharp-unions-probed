// EF Core 11 on SQLite: the article's two options.
public static partial class Cases
{
    const string OrderModel = """
        public sealed class OrderReferenceConverter() : ValueConverter<OrderReference, string>(
            reference => ToDatabase(reference),
            value => FromDatabase(value))
        {
            private const string IdPrefix = "id:";
            private const string NumberPrefix = "ext:";

            private static string ToDatabase(OrderReference reference) => reference switch
            {
                int id => $"{IdPrefix}{id}",
                string number => $"{NumberPrefix}{number}",
                null => throw new InvalidOperationException("Order reference has no value.")
            };

            private static OrderReference FromDatabase(string value) =>
                value.StartsWith(IdPrefix, StringComparison.Ordinal)
                    ? new OrderReference(int.Parse(value[IdPrefix.Length..]))
                    : new OrderReference(value[NumberPrefix.Length..]);
        }

        public class Order
        {
            public int Id { get; set; }
            public OrderReference Reference { get; set; }
        }

        public class Db(SqliteConnection connection) : DbContext
        {
            public DbSet<Order> Orders => Set<Order>();
            protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(connection);
            protected override void OnModelCreating(ModelBuilder modelBuilder)
            {
                modelBuilder.Entity<Order>()
                    .Property(o => o.Reference)
                    .HasConversion<OrderReferenceConverter>()
                    .HasMaxLength(50);
            }
        }

        """;

    const string Rows = """
        static void Dump(SqliteConnection c, string sql)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var cells = new List<string>();
                for (int i = 0; i < r.FieldCount; i++) cells.Add($"{r.GetName(i)}={(r.IsDBNull(i) ? "NULL" : r.GetValue(i))}");
                Console.WriteLine("  row: " + string.Join(", ", cells));
            }
        }

        """;

    public static readonly Case[] Ef =
    [
        new("E01", "Option 1: a closed class hierarchy mapped as TPH with a Method discriminator",
            Wrap("""
                using var c = new SqliteConnection("Data Source=:memory:");
                c.Open();
                using (var db = new Db(c))
                {
                    db.Database.EnsureCreated();
                    db.AddRange(
                        new CardPayment { OrderId = 1, Amount = 10m, CardLast4 = "4242" },
                        new PayPalPayment { OrderId = 2, Amount = 20m, Email = "john@example.com" },
                        new BankTransferPayment { OrderId = 3, Amount = 30m, Iban = "DE89" });
                    db.SaveChanges();
                }
                Dump(c, "SELECT Id, Method, CardLast4, Email, Iban FROM Payments ORDER BY Id");
                using (var db = new Db(c))
                {
                    foreach (var p in db.Payments.OrderBy(p => p.Id).ToList()) Console.WriteLine(ToResponse(p));
                    Console.WriteLine($"OfType<PayPalPayment>: {db.Payments.OfType<PayPalPayment>().Count()}");
                    Console.WriteLine($"Where(p => p is CardPayment): {db.Payments.Where(p => p is CardPayment).Count()}");
                }
                """, """
                public closed class Payment
                {
                    public int Id { get; set; }
                    public int OrderId { get; set; }
                    public decimal Amount { get; set; }
                }

                public sealed class CardPayment : Payment
                {
                    public required string CardLast4 { get; set; }
                }

                public sealed class PayPalPayment : Payment
                {
                    public required string Email { get; set; }
                }

                public sealed class BankTransferPayment : Payment
                {
                    public required string Iban { get; set; }
                }

                public class Db(SqliteConnection connection) : DbContext
                {
                    public DbSet<Payment> Payments => Set<Payment>();
                    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(connection);
                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        modelBuilder.Entity<Payment>(builder =>
                        {
                            builder.HasDiscriminator<string>("Method")
                                .HasValue<CardPayment>("Card")
                                .HasValue<PayPalPayment>("PayPal")
                                .HasValue<BankTransferPayment>("BankTransfer");

                            builder.Property(p => p.Amount).HasPrecision(18, 2);
                        });
                    }
                }
                """, Rows + """
                private static string ToResponse(Payment payment) => payment switch
                {
                    CardPayment card => $"{card.Id} Card **** {card.CardLast4}",
                    PayPalPayment paypal => $"{paypal.Id} PayPal {paypal.Email}",
                    BankTransferPayment bank => $"{bank.Id} Bank transfer {bank.Iban}"
                };
                """)),

        new("E02", "Option 2: a value converter stores OrderReference(int, string) in one column",
            Wrap("""
                using var c = new SqliteConnection("Data Source=:memory:");
                c.Open();
                using (var db = new Db(c))
                {
                    db.Database.EnsureCreated();
                    db.AddRange(new Order { Reference = 1001 }, new Order { Reference = "EXT-1042" });
                    db.SaveChanges();
                }
                Dump(c, "SELECT Id, Reference FROM Orders ORDER BY Id");
                using (var db = new Db(c))
                {
                    var orders = db.Orders.OrderBy(o => o.Id).ToList();
                    Console.WriteLine($"read back: {string.Join(", ", orders.Select(o => $"{o.Reference.Value!.GetType().Name} {o.Reference.Value}"))}");
                    db.ChangeTracker.DetectChanges();
                    Console.WriteLine($"untouched after DetectChanges: {db.Entry(orders[0]).State}, {db.Entry(orders[1]).State}");
                    orders[0].Reference = "EXT-2";
                    db.ChangeTracker.DetectChanges();
                    Console.WriteLine($"after assigning a new reference: {db.Entry(orders[0]).State}");
                    db.SaveChanges();
                }
                Dump(c, "SELECT Id, Reference FROM Orders ORDER BY Id");
                """, Pay + OrderModel, Rows)),

        new("E03", "The same mapping: an order whose reference was never set, an external number that starts with 'id:', and rows the converter did not write",
            Wrap("""
                using var c = new SqliteConnection("Data Source=:memory:");
                c.Open();
                using (var db = new Db(c))
                {
                    db.Database.EnsureCreated();
                    try { db.Add(new Order()); db.SaveChanges(); Console.WriteLine("default reference: saved"); }
                    catch (Exception e) { Console.WriteLine($"default reference: THREW {e.GetType().Name}: {(e.InnerException ?? e).Message}"); }
                }
                using (var db = new Db(c))
                {
                    db.Add(new Order { Reference = "id:7" });
                    db.SaveChanges();
                }
                Dump(c, "SELECT Id, Reference FROM Orders ORDER BY Id");
                using (var db = new Db(c))
                {
                    try
                    {
                        var o = db.Orders.Single();
                        Console.WriteLine($"read back: {o.Reference.Value!.GetType().Name} {o.Reference.Value}");
                    }
                    catch (Exception e) { Console.WriteLine($"read back: THREW {e.GetType().Name}: {(e.InnerException ?? e).Message}"); }
                }
                foreach (var raw in new[] { "LEGACY-123", "id:12a" })
                {
                    using (var cmd = c.CreateCommand()) { cmd.CommandText = $"UPDATE Orders SET Reference = '{raw}'"; cmd.ExecuteNonQuery(); }
                    using var db = new Db(c);
                    try
                    {
                        var o = db.Orders.Single();
                        Console.WriteLine($"stored '{raw}' reads back as: {o.Reference.Value!.GetType().Name} {o.Reference.Value}");
                    }
                    catch (Exception e) { Console.WriteLine($"stored '{raw}': THREW {e.GetType().Name}: {(e.InnerException ?? e).Message}"); }
                }
                """, Pay + OrderModel, Rows)),

        new("E04", "Filtering on the converted column: Equals against a whole union value",
            Wrap("""
                using var c = new SqliteConnection("Data Source=:memory:");
                c.Open();
                using var db = new Db(c);
                db.Database.EnsureCreated();
                db.AddRange(new Order { Reference = 1001 }, new Order { Reference = "EXT-1042" });
                db.SaveChanges();
                OrderReference wanted = 1001;
                try
                {
                    var q = db.Orders.Where(o => o.Reference.Equals(wanted));
                    Console.WriteLine(q.ToQueryString().ReplaceLineEndings(" "));
                    Console.WriteLine($"matches: {q.Count()}");
                }
                catch (Exception e) { Console.WriteLine($"THREW {e.GetType().Name}: {e.Message.Split('\n')[0].Trim()}"); }
                """, Pay + OrderModel)),

        new("E05", "Filtering with ==: a union has no equality operator",
            Wrap("""
                using var c = new SqliteConnection("Data Source=:memory:");
                using var db = new Db(c);
                OrderReference wanted = 1001;
                Console.WriteLine(db.Orders.Where(o => o.Reference == wanted).Count());
                """, Pay + OrderModel)),

        new("E06", "'Expression trees can't contain switch expressions': the conversion written inline",
            Wrap("", Pay + """
                public sealed class InlineConverter() : ValueConverter<OrderReference, string>(
                    reference => reference switch { int id => "id:" + id, string number => "ext:" + number, null => "" },
                    value => new OrderReference(value));
                """)),

        new("E07", "Pattern matching on the converted union inside a query",
            Wrap("""
                using var c = new SqliteConnection("Data Source=:memory:");
                c.Open();
                using var db = new Db(c);
                db.Database.EnsureCreated();
                try { Console.WriteLine(db.Orders.Where(o => o.Reference.Value is int).Count()); }
                catch (Exception e)
                {
                    var m = string.Join(" ", e.Message.Split('\n').Select(l => l.Trim()));
                    Console.WriteLine($"THREW {e.GetType().Name}: {m[..Math.Min(m.Length, 150)]}");
                }
                """, Pay + OrderModel)),
    ];
}

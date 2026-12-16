// What a union may do inside an expression tree, and what EF Core makes of it (page 13).
// The default build holds the forms that compile. Each define adds one form that does not:
//   IS_CASE IS_PROPERTY IS_NULL IS_NULLABLE VALUE_IS_PROPERTY VALUE_IS_NULL CONVERSION
//   CAST_UNION AS_UNION EQUALS_NULL PLAIN_IS_PROPERTY (the last one is the control: no union)
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

static void Show<T>(Expression<Func<Invoice, T>> e) => Console.WriteLine($"  {e.Body}   [{e.Body.NodeType}]");

Console.WriteLine($"runtime {Environment.Version}");
Console.WriteLine("Compiles in an expression tree:");
Show(x => x.Payment.Value is Card);
Show(x => ((Card)x.Payment.Value!).Last4 == "1234");
Show(x => (x.Payment.Value as Cash)!.Amount > 50m);
Show(x => x.Payment.Value == null);
Show(x => x.Maybe!.Value.Value is Card);

#if IS_CASE
Show(x => x.Payment is Card);
#endif
#if IS_PROPERTY
Show(x => x.Payment is Card { Last4: "1234" });
#endif
#if IS_NULL
Show(x => x.Payment is null);
#endif
#if IS_NULLABLE
Show(x => x.Maybe is Card);
#endif
#if VALUE_IS_PROPERTY
Show(x => x.Payment.Value is Card { Last4: "1234" });
#endif
#if VALUE_IS_NULL
Show(x => x.Payment.Value is null);
#endif
#if CONVERSION
Show(x => (Payment)new Card("9"));
#endif
#if CAST_UNION
Show(x => (Card)x.Payment);
#endif
#if AS_UNION
Show(x => x.Payment as Card);
#endif
#if EQUALS_NULL
Show(x => x.Payment == null);
#endif
#if PLAIN_IS_PROPERTY
Show(x => x.Name is { Length: 3 });
#endif

Console.WriteLine("In memory, the same trees compiled, on a union holding Cash:");
var cash = new Invoice { Payment = new Cash(10) };
Try("((Card)x.Payment.Value!).Last4 != \"1234\"", () => Compile(x => ((Card)x.Payment.Value!).Last4 != "1234")(cash));
Try("(x.Payment.Value as Card)!.Last4 != \"1234\"", () => Compile(x => (x.Payment.Value as Card)!.Last4 != "1234")(cash));

Console.WriteLine("EF Core:");
Try("union property mapped by convention", () => { using var c = new Ctx(false); return c.Model.GetEntityTypes().Count(); });
Try("ignored, Where(x => x.Payment.Value is Card)", () => { using var c = new Ctx(true); return c.Set<Invoice>().Where(x => x.Payment.Value is Card).ToQueryString(); });

static Func<Invoice, bool> Compile(Expression<Func<Invoice, bool>> e) => e.Compile();
static void Try(string name, Func<object?> f)
{
    try { Console.WriteLine($"  {name} => {f()}"); }
    catch (Exception e) { Console.WriteLine($"  {name} => {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}"); }
}

public record Card(string Last4);
public record Cash(decimal Amount);
public union Payment(Card, Cash);
public class Invoice
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Payment Payment { get; set; }
    public Payment? Maybe { get; set; }
}

public class Ctx(bool ignore) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder b) =>
        b.UseSqlite("Data Source=:memory:").EnableServiceProviderCaching(false);   // one model per flag
    protected override void OnModelCreating(ModelBuilder b)
    {
        var e = b.Entity<Invoice>();
        e.Ignore(x => x.Maybe);
        if (ignore) e.Ignore(x => x.Payment);
    }
}

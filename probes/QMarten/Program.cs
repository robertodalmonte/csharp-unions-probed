// C# unions stored and queried by Marten on PostgreSQL (page 13). Needs a THROWAWAY database: the
// probe removes everything Marten owns in the schema "qmarten". Connection string from PROBE_PG, else
//   docker run --rm -e POSTGRES_PASSWORD=postgres -p 127.0.0.1:55433:5432 postgres:16
using System.Text.Json.Serialization;
using JasperFx;
using JasperFx.Events.Projections;
using Marten;

var cs = Environment.GetEnvironmentVariable("PROBE_PG")
    ?? "Host=127.0.0.1;Port=55433;Username=postgres;Password=postgres;Database=postgres";

DocumentStore Store(Action<StoreOptions>? more = null) => DocumentStore.For(o =>
{
    o.Connection(cs);
    o.DatabaseSchemaName = "qmarten";
    o.AutoCreateSchemaObjects = AutoCreate.All;
    o.Projections.Snapshot<Account>(SnapshotLifecycle.Inline);
    more?.Invoke(o);
});

using var store = Store();
await store.Advanced.Clean.CompletelyRemoveAllAsync();
Console.WriteLine($"runtime {Environment.Version}; Marten {typeof(DocumentStore).Assembly.GetName().Version}");

Console.WriteLine("\n== documents");
await Save(store,
    new Invoice { Name = "card1234", Payment = new Card("1234"), Maybe = new Card("1"), Lines = [new(new Card("1"))] },
    new Invoice { Name = "card9", Payment = new Card("9") },
    new Invoice { Name = "cash10", Payment = new Cash(10) },
    new Invoice { Name = "cash99", Payment = new Cash(99) },
    new Invoice { Name = "none" });
await using var q = store.QuerySession();
await Try("stored JSON", async () => string.Join(" | ", await q.AdvancedSql.QueryAsync<string>(
    "select (data->>'Name') || ' ' || coalesce(data->>'Payment', '<null>') from qmarten.mt_doc_invoice order by 1", CancellationToken.None)));
await Query("Value is Card", i => i.Where(x => x.Payment.Value is Card));
await Query("!(Value is Card)", i => i.Where(x => !(x.Payment.Value is Card)));
await Query("((Card)Value).Last4 == \"1234\"", i => i.Where(x => ((Card)x.Payment.Value!).Last4 == "1234"));
await Query("((Card)Value).Last4 != \"1234\"", i => i.Where(x => ((Card)x.Payment.Value!).Last4 != "1234"));
await Query("!(((Card)Value).Last4 == \"1234\")", i => i.Where(x => !(((Card)x.Payment.Value!).Last4 == "1234")));
await Query("(Value as Cash).Amount > 50", i => i.Where(x => (x.Payment.Value as Cash)!.Amount > 50m));
await Query("Value == null", i => i.Where(x => x.Payment.Value == null));
await Query("Maybe.Value.Value is Card", i => i.Where(x => x.Maybe!.Value.Value is Card));
await Try("cash, ordered by Amount descending", async () => string.Join(",", await q.Query<Invoice>()
    .Where(x => x.Payment.Value is Cash).OrderByDescending(x => ((Cash)x.Payment.Value!).Amount).Select(x => x.Name).ToListAsync()));

Console.WriteLine("\n== refused");
await Query("Value is string (not a case)", i => i.Where(x => x.Payment.Value is string));
await Query("Lines.Any(l => l.Payment.Value is Card)", i => i.Where(x => x.Lines.Any(l => l.Payment.Value is Card)));
await Try("GroupBy(Payment)", async () => (await q.Query<Invoice>().GroupBy(x => x.Payment).Select(g => g.Count()).ToListAsync()).Count);

Console.WriteLine("\n== overlapping shapes: Deposited(Amount), Withdrawn(Amount, Reason)");
await Try("no classifier: write", async () => await Save(store, new Ledger { Move = new Withdrawn(5, "fee") }));
await Try("no classifier: read", async () => (await q.Query<Ledger>().ToListAsync()).Count);
await Try("structural classifier: write", async () => await Save(store, new CheckedLedger { Move = new Withdrawn(5, "fee") }));

Console.WriteLine("\n== two data-less cases");
await Try("write", async () => await Save(store, new Request { Approval = new NotRequired() }));
await Try("Value is NotRequired", async () => await q.Query<Request>().CountAsync(x => x.Approval.Value is NotRequired));

Console.WriteLine("\n== a case gains a property: V1 writes Card(Last4), later versions read the same table");
using (var v1 = Store(o => o.Schema.For<V1.Doc>().DocumentAlias("evolved")))
    await Save(v1, new V1.Doc { Name = "old card", Payment = new V1.Card("1234") }, new V1.Doc { Name = "old cash", Payment = new Cash(1) });
using (var v2 = Store(o => o.Schema.For<V2.Doc>().DocumentAlias("evolved")))
{
    await Save(v2, new V2.Doc { Name = "new card", Payment = new V2.Card("1234", "bob") });
    await using var s = v2.QuerySession();
    await Try("V2 Card(Last4, string Holder), loaded and tested in memory", async () => Names((await s.Query<V2.Doc>().ToListAsync()).Where(x => x.Payment is V2.Card).Select(x => x.Name)));
    await Try("V2, in SQL: Value is Card", async () => Names(await s.Query<V2.Doc>().Where(x => x.Payment.Value is V2.Card).Select(x => x.Name).ToListAsync()));
    await Try("V2, in SQL: !(Value is Card)", async () => Names(await s.Query<V2.Doc>().Where(x => !(x.Payment.Value is V2.Card)).Select(x => x.Name).ToListAsync()));
    await Try("V2, in SQL: Last4 == \"1234\"", async () => Names(await s.Query<V2.Doc>().Where(x => ((V2.Card)x.Payment.Value!).Last4 == "1234").Select(x => x.Name).ToListAsync()));
    await Try("V2, the SQL", async () => s.Query<V2.Doc>().Where(x => x.Payment.Value is V2.Card).ToCommand().CommandText);
}
using (var v3 = Store(o => o.Schema.For<V3.Doc>().DocumentAlias("evolved")))
{
    await using var s = v3.QuerySession();
    await Try("V3 Card(Last4, string? Holder), in SQL: Value is Card", async () => Names(await s.Query<V3.Doc>().Where(x => x.Payment.Value is V3.Card).Select(x => x.Name).ToListAsync()));
    await Try("V3, the SQL", async () => s.Query<V3.Doc>().Where(x => x.Payment.Value is V3.Card).ToCommand().CommandText);
}
using (var v4 = Store(o => { o.Schema.For<V3.Doc>().DocumentAlias("evolved"); o.UseSystemTextJsonForSerialization(configure: j => j.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull); }))
{
    await using var s = v4.QuerySession();
    await Try("V3 with nulls left out of the JSON, in SQL: Value is Card", async () => Names(await s.Query<V3.Doc>().Where(x => x.Payment.Value is V3.Card).Select(x => x.Name).ToListAsync()));
}

Console.WriteLine("\n== events: the same overlapping shapes");
var id = Guid.NewGuid();
await Try("append", async () =>
{
    await using var s = store.LightweightSession();
    s.Events.StartStream<Account>(id, new Opened("bob"), new Movement(new Deposited(10)), new Movement(new Withdrawn(1, "fee")), new Withdrawn(2, "bare"));
    await s.SaveChangesAsync();
    return "ok";
});
await Try("stream", async () => string.Join(" | ", (await q.Events.FetchStreamAsync(id)).Select(e => $"{e.EventTypeName}: {e.Data}")));
await Try("aggregate through Apply(Movement)", async () => { var a = await q.LoadAsync<Account>(id); return $"{a!.Owner}, balance {a.Balance}, withdrawals {a.Withdrawals}"; });
await Try("append default(Movement)", async () => { await using var s = store.LightweightSession(); s.Events.Append(id, default(Movement)); await s.SaveChangesAsync(); return "ok"; });

Task Query(string name, Func<IQueryable<Invoice>, IQueryable<Invoice>> f) =>
    Try(name, async () => Names(await f(q.Query<Invoice>()).Select(x => x.Name).ToListAsync()));
static string Names(IEnumerable<string> names) => "[" + string.Join(", ", names.Order()) + "]";
static async Task<string> Save<T>(IDocumentStore to, params T[] docs) where T : notnull
{
    await using var s = to.LightweightSession();
    s.Store(docs);
    await s.SaveChangesAsync();
    return "written";
}
static async Task Try(string name, Func<Task<object?>> f)
{
    try { Console.WriteLine($"{name} => {await f()}"); }
    catch (Exception e) { Console.WriteLine($"{name} => {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}"); }
}

public record Card(string Last4);
public record Cash(decimal Amount);
[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
public union Payment(Card, Cash);
public record Line(Payment Payment);
public class Invoice
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Payment Payment { get; set; }
    public Payment? Maybe { get; set; }
    public List<Line> Lines { get; set; } = [];
}

public record Deposited(decimal Amount);
public record Withdrawn(decimal Amount, string Reason);
public union Movement(Deposited, Withdrawn);
[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
public union CheckedMovement(Deposited, Withdrawn);
public class Ledger { public Guid Id { get; set; } public Movement Move { get; set; } }
public class CheckedLedger { public Guid Id { get; set; } public CheckedMovement Move { get; set; } }

public record NotRequired;
public record Pending;
public union Approval(NotRequired, Pending);
public class Request { public Guid Id { get; set; } public Approval Approval { get; set; } }

public record Opened(string Owner);
public partial class Account
{
    public Guid Id { get; set; }
    public string Owner { get; set; } = "";
    public decimal Balance { get; set; }
    public int Withdrawals { get; set; }
    public static Account Create(Opened e) => new() { Owner = e.Owner };
    public void Apply(Movement e)
    {
        switch (e)
        {
            case Deposited d: Balance += d.Amount; break;
            case Withdrawn w: Balance -= w.Amount; Withdrawals++; break;
        }
    }
}

namespace V1
{
    public record Card(string Last4);
    [JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
    public union Payment(Card, Cash);
    public class Doc { public Guid Id { get; set; } public string Name { get; set; } = ""; public Payment Payment { get; set; } }
}
namespace V2
{
    public record Card(string Last4, string Holder);
    [JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
    public union Payment(Card, Cash);
    public class Doc { public Guid Id { get; set; } public string Name { get; set; } = ""; public Payment Payment { get; set; } }
}
namespace V3
{
    public record Card(string Last4, string? Holder);
    [JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
    public union Payment(Card, Cash);
    public class Doc { public Guid Id { get; set; } public string Name { get; set; } = ""; public Payment Payment { get; set; } }
}

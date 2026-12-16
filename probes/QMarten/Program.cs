// C# unions stored and queried by the three Critter Stack stores (page 13). One file, three projects:
// QMarten (PostgreSQL), QPolecat (SQL Server 2025) and QFisher (SQLite) compile it with MARTEN,
// POLECAT or FISHER defined. Use a THROWAWAY database: the probe wipes what the store owns in it.
//   QMarten   PROBE_PG, else 127.0.0.1:55433, postgres/postgres:
//             docker run --rm -e POSTGRES_PASSWORD=postgres -p 127.0.0.1:55433:5432 postgres:16
//   QPolecat  PROBE_SQL, else database "qpolecat" on (localdb)\MSSQLLocalDB, which must be a 2025 instance
//   QFisher   a SQLite file, qfisher.db, in the output folder
using System.Text.Json;
using System.Text.Json.Serialization;
using JasperFx;
using JasperFx.Events;
using JasperFx.Events.Projections;
using Weasel.Core;
#if MARTEN
using Marten;
using Marten.Events.Aggregation;
using Marten.Events.Projections;
using Marten.Newtonsoft;
using Marten.Patching;
using ProjectionSession = Marten.IDocumentOperations;
#elif POLECAT
using Polecat;
using Polecat.Linq;
using Polecat.Patching;
using Polecat.Projections;
using ProjectionSession = Polecat.IDocumentSession;
#else
using Fisher;
using Fisher.Linq;
using Fisher.Patching;
using Fisher.Projections;
using ProjectionSession = Fisher.IDocumentSession;
#endif

Out.Say($".NET {Environment.Version}, {typeof(DocumentStore).Assembly.GetName().Name} {typeof(DocumentStore).Assembly.GetName().Version}");
Console.SetOut(TextWriter.Null);   // Polecat and Fisher echo their DDL to the console; Out keeps the real one
#if MARTEN
var cs = Environment.GetEnvironmentVariable("PROBE_PG")
    ?? "Host=127.0.0.1;Port=55433;Username=postgres;Password=postgres;Database=postgres";
#elif POLECAT
var cs = Environment.GetEnvironmentVariable("PROBE_SQL")
    ?? @"Server=(localdb)\MSSQLLocalDB;Database=qpolecat;Integrated Security=true;TrustServerCertificate=true";
#else
var file = Path.Combine(AppContext.BaseDirectory, "qfisher.db");
foreach (var old in Directory.GetFiles(AppContext.BaseDirectory, "qfisher.db*")) File.Delete(old);
var cs = $"Data Source={file}";
#endif

DocumentStore Store(Action<StoreOptions>? more = null, string schema = "qprobe") => DocumentStore.For(o =>
{
    o.Connection(cs);
    o.AutoCreateSchemaObjects = AutoCreate.All;
#if !FISHER
    o.DatabaseSchemaName = schema;
#endif
    more?.Invoke(o);
});
static async Task Clean(DocumentStore s)
{
#if MARTEN
    await s.Advanced.Clean.CompletelyRemoveAllAsync();
#elif POLECAT
    await s.Advanced.CompletelyRemoveAllAsync();
#else
    await s.Advanced.ResetAllDataAsync();   // SQLite has no schemas: one file, emptied
#endif
}
static void Json(StoreOptions o, EnumStorage enums, Action<JsonSerializerOptions>? configure = null)
{
#if MARTEN
    o.UseSystemTextJsonForSerialization(enums, configure: configure);
#else
    o.ConfigureSerialization(enumStorage: enums, configure: configure);
#endif
}

using var store = Store(o => o.Projections.Snapshot<Account>(SnapshotLifecycle.Inline));
await Clean(store);

Out.Say("\n== documents");
await Save(store,
    new Invoice { Name = "card1234", Payment = new Card("1234"), Maybe = new Card("1"), Box = new() { Payment = new Card("1") }, Lines = [new(new Card("1"))] },
    new Invoice { Name = "card9", Payment = new Card("9") },
    new Invoice { Name = "cash10", Payment = new Cash(10) },
    new Invoice { Name = "cash99", Payment = new Cash(99) },
    new Invoice { Name = "none" });
await using var q = store.QuerySession();
await Try("stored JSON", () => Raw(q, "invoice"));
await Try("SQL, Value is Card", async () => Sql(q, q.Query<Invoice>().Where(x => x.Payment.Value is Card)));
await Query("Value is Card", i => i.Where(x => x.Payment.Value is Card));
await Query("!(Value is Card)", i => i.Where(x => !(x.Payment.Value is Card)));
await Query("((Card)Value).Last4 == \"1234\"", i => i.Where(x => ((Card)x.Payment.Value!).Last4 == "1234"));
await Query("((Card)Value).Last4 != \"1234\"", i => i.Where(x => ((Card)x.Payment.Value!).Last4 != "1234"));
await Query("!(((Card)Value).Last4 == \"1234\")", i => i.Where(x => !(((Card)x.Payment.Value!).Last4 == "1234")));
await Query("(Value as Cash).Amount > 50", i => i.Where(x => (x.Payment.Value as Cash)!.Amount > 50m));
await Query("((Cash)Value).Amount > 50", i => i.Where(x => ((Cash)x.Payment.Value!).Amount > 50m));
await Query("Value == null", i => i.Where(x => x.Payment.Value == null));
await Query("Maybe.Value.Value is Card", i => i.Where(x => x.Maybe!.Value.Value is Card));
await Query("Box.Payment.Value is Card", i => i.Where(x => x.Box.Payment.Value is Card));
await Try("cash, ordered by Amount descending", async () => string.Join(",", await q.Query<Invoice>()
    .Where(x => x.Payment.Value is Cash).OrderByDescending(x => ((Cash)x.Payment.Value!).Amount).Select(x => x.Name).ToListAsync()));

Out.Say("\n== refused");
await Query("Value is string (not a case)", i => i.Where(x => x.Payment.Value is string));
await Query("Lines.Any(l => l.Payment.Value is Card)", i => i.Where(x => x.Lines.Any(l => l.Payment.Value is Card)));
await Try("GroupBy(Payment)", async () => (await q.Query<Invoice>().GroupBy(x => x.Payment).Select(g => g.Count()).ToListAsync()).Count);

Out.Say("\n== overlapping shapes: Deposited(Amount), Withdrawn(Amount, Reason)");
await Try("no classifier: write", async () => await Save(store, new Ledger { Move = new Withdrawn(5, "fee") }));
await Try("no classifier: read", async () => (await q.Query<Ledger>().ToListAsync()).Count);
await Try("structural classifier: write", async () => await Save(store, new CheckedLedger { Move = new Withdrawn(5, "fee") }));

Out.Say("\n== two data-less cases");
await Try("write", async () => await Save(store, new Request { Approval = new NotRequired() }));
await Try("Value is NotRequired", async () => await q.Query<Request>().CountAsync(x => x.Approval.Value is NotRequired));

Out.Say("\n== a case gains a property: V1.Doc writes Card(Last4); V2.Doc and V3.Doc map to the same table");
using (var v1 = Store())
    await Save(v1, new V1.Doc { Name = "old card", Payment = new V1.Card("1234") }, new V1.Doc { Name = "old cash", Payment = new Cash(1) });
using (var v2 = Store())
{
    await Save(v2, new V2.Doc { Name = "new card", Payment = new V2.Card("1234", "bob") });
    await using var s = v2.QuerySession();
    await Try("V2 Card(Last4, string Holder), loaded and tested in memory", async () => Names((await s.Query<V2.Doc>().ToListAsync()).Where(x => x.Payment is V2.Card).Select(x => x.Name)));
    await Try("V2, in SQL: Value is Card", async () => Names(await s.Query<V2.Doc>().Where(x => x.Payment.Value is V2.Card).Select(x => x.Name).ToListAsync()));
    await Try("V2, in SQL: !(Value is Card)", async () => Names(await s.Query<V2.Doc>().Where(x => !(x.Payment.Value is V2.Card)).Select(x => x.Name).ToListAsync()));
    await Try("V2, in SQL: Last4 == \"1234\"", async () => Names(await s.Query<V2.Doc>().Where(x => ((V2.Card)x.Payment.Value!).Last4 == "1234").Select(x => x.Name).ToListAsync()));
    await Try("V2, the SQL", async () => Sql(s, s.Query<V2.Doc>().Where(x => x.Payment.Value is V2.Card)));
}
using (var v3 = Store())
{
    await using var s = v3.QuerySession();
    await Save(v3, new V3.Doc { Name = "no holder", Payment = new V3.Card("1234", null) });
    await Try("V3, all rows as stored", () => Raw(s, "doc"));
    await Try("V3 Card(Last4, string? Holder), in SQL: Value is Card", async () => Names(await s.Query<V3.Doc>().Where(x => x.Payment.Value is V3.Card).Select(x => x.Name).ToListAsync()));
    await Try("V3, the SQL", async () => Sql(s, s.Query<V3.Doc>().Where(x => x.Payment.Value is V3.Card)));
}
using (var v4 = Store(o => Json(o, EnumStorage.AsInteger, j => j.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)))
{
    await using var s = v4.QuerySession();
    await Try("V3 with nulls left out of the JSON, in SQL: Value is Card", async () => Names(await s.Query<V3.Doc>().Where(x => x.Payment.Value is V3.Card).Select(x => x.Name).ToListAsync()));
}

Out.Say("\n== primitive cases: Code(int, string), no classifier");
await Try("write 2, 7, \"7\", default", async () => await Save(store, new Coded { Name = "two", Code = 2 }, new Coded { Name = "seven", Code = 7 }, new Coded { Name = "text7", Code = "7" }, new Coded { Name = "none" }));
await Try("read back", async () => string.Join(", ", (await q.Query<Coded>().ToListAsync()).OrderBy(x => x.Name).Select(x => $"{x.Name}:{x.Code.Value?.GetType().Name ?? "null"}")));
await Codes("Value is int", i => i.Where(x => x.Code.Value is int));
await Codes("Value is string", i => i.Where(x => x.Code.Value is string));
await Codes("(int)Value > 3", i => i.Where(x => (int)x.Code.Value! > 3));
await Codes("(string)Value == \"7\"", i => i.Where(x => (string)x.Code.Value! == "7"));
await Codes("(int)Value != 7", i => i.Where(x => (int)x.Code.Value! != 7));
await Codes("!((int)Value == 7)", i => i.Where(x => !((int)x.Code.Value! == 7)));
await Try("(int, long): Value is int", async () => await q.Query<Numbered>().CountAsync(x => x.Number.Value is int));
await Try("(Guid, string): write", async () => await Save(store, new Keyed { Key = Guid.Empty }, new Keyed { Key = "text" }));
await Try("(Guid, string): Value is Guid", async () => await q.Query<Keyed>().CountAsync(x => x.Key.Value is Guid));

foreach (var enums in new[] { EnumStorage.AsInteger, EnumStorage.AsString })
{
    Out.Say($"\n== enum cases, EnumStorage.{enums}");
    using var es = Store(o => Json(o, enums), "qprobe_" + enums);
    await Clean(es);
    await using var s = es.QuerySession();
    await Try("(Stage, Card): write", async () => await Save(es, new Staged { Name = "shipped", State = Stage.Shipped }, new Staged { Name = "card", State = new Card("1") }));
    await Try("(Stage, Card): read back", async () => string.Join(", ", (await s.Query<Staged>().ToListAsync()).OrderBy(x => x.Name).Select(x => $"{x.Name}:{x.State.Value}")));
    await Try("(Stage, Card): Value is Stage", async () => Names(await s.Query<Staged>().Where(x => x.State.Value is Stage).Select(x => x.Name).ToListAsync()));
    await Try("(Stage, Card): (Stage)Value == Shipped", async () => Names(await s.Query<Staged>().Where(x => (Stage)x.State.Value! == Stage.Shipped).Select(x => x.Name).ToListAsync()));
    await Try("(Stage, string): write", async () => await Save(es, new Labelled { Name = "shipped", Label = Stage.Shipped }, new Labelled { Name = "text", Label = "Shipped" }));
    await Try("(Stage, string): read back", async () => string.Join(", ", (await s.Query<Labelled>().ToListAsync()).OrderBy(x => x.Name).Select(x => $"{x.Name}:{x.Label.Value!.GetType().Name}")));
    await Try("(Stage, string): Value is Stage", async () => Names(await s.Query<Labelled>().Where(x => x.Label.Value is Stage).Select(x => x.Name).ToListAsync()));
}

Out.Say("\n== a case that is itself a union: Settlement(Payment, string)");
await Try("write", async () => await Save(store, new Settled { Name = "card", How = (Payment)new Card("1") }, new Settled { Name = "text", How = "waived" }));
await Try("read back", async () => string.Join(", ", (await q.Query<Settled>().ToListAsync()).OrderBy(x => x.Name).Select(x => $"{x.Name}:{x.How.Value!.GetType().Name}")));
await Try("Value is Payment", async () => Names(await q.Query<Settled>().Where(x => x.How.Value is Payment).Select(x => x.Name).ToListAsync()));
await Try("Value is string", async () => Names(await q.Query<Settled>().Where(x => x.How.Value is string).Select(x => x.Name).ToListAsync()));

Out.Say("\n== patching");
var target = new Invoice { Id = Guid.NewGuid(), Name = "patched", Payment = new Card("1111") };
await Save(store, target);
async Task<object?> Patched(Action<IDocumentSession> patch)
{
    await using (var s = store.LightweightSession()) { patch(s); await s.SaveChangesAsync(); }
    await using var r = store.QuerySession();
    return $"{(await r.LoadAsync<Invoice>(target.Id))!.Payment.Value}; stored {await Raw(r, "invoice", target.Id)}";
}
await Try("Set(x => x.Payment, (Payment)new Cash(7))", () => Patched(s => s.Patch<Invoice>(target.Id).Set(x => x.Payment, (Payment)new Cash(7))));
await Try("Set(x => x.Payment, (Payment)new Card(\"2222\"))", () => Patched(s => s.Patch<Invoice>(target.Id).Set(x => x.Payment, (Payment)new Card("2222"))));
await Try("Set(x => ((Card)x.Payment.Value!).Last4, \"3333\")", () => Patched(s => s.Patch<Invoice>(target.Id).Set(x => ((Card)x.Payment.Value!).Last4, "3333")));
await Try("Set(x => x.Payment.Value, new Cash(8))", () => Patched(s => s.Patch<Invoice>(target.Id).Set(x => x.Payment.Value, new Cash(8))));

#if MARTEN
Out.Say("\n== Newtonsoft");
using (var ns = Store(o => { o.UseNewtonsoftForSerialization(); o.Schema.For<Invoice>().DocumentAlias("newton"); }))
{
    await using var s = ns.QuerySession();
    await Try("write", async () => await Save(ns, new Invoice { Name = "card", Payment = new Card("1") }));
    await Try("stored", async () => string.Join(" | ", await s.AdvancedSql.QueryAsync<string>("select data->>'Payment' from qprobe.mt_doc_newton", CancellationToken.None)));
    await Try("read", async () => (await s.Query<Invoice>().ToListAsync()).Single().Payment.Value?.ToString() ?? "a default union");
    await Try("load, change Name only, save: stored", async () =>
    {
        await using (var w = ns.LightweightSession()) { var d = (await w.Query<Invoice>().ToListAsync()).Single(); d.Name = "renamed"; w.Store(d); await w.SaveChangesAsync(); }
        return string.Join(" | ", await s.AdvancedSql.QueryAsync<string>("select data->>'Payment' from qprobe.mt_doc_newton", CancellationToken.None));
    });
    await Try("Value is Card", async () => Names(await s.Query<Invoice>().Where(x => x.Payment.Value is Card).Select(x => x.Name).ToListAsync()));
    await Try("Value == null", async () => Names(await s.Query<Invoice>().Where(x => x.Payment.Value == null).Select(x => x.Name).ToListAsync()));
}
#endif

Out.Say("\n== events: the same overlapping shapes");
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

Out.Say("\n== projection methods that take the union");
await Try("Apply(Movement) and Apply(Withdrawn) together", async () =>
{
    using var both = Store(o => o.Projections.Snapshot<BothAccount>(SnapshotLifecycle.Inline));
    var key = Guid.NewGuid();
    await using (var s = both.LightweightSession()) { s.Events.StartStream<BothAccount>(key, new Opened("bob"), new Deposited(10), new Withdrawn(1, "fee")); await s.SaveChangesAsync(); }
    await using var r = both.QuerySession();
    return string.Join(", ", (await r.LoadAsync<BothAccount>(key))!.Calls);
});
await Built("Apply(IEvent<Movement>)", o => o.Projections.Snapshot<EnvelopeAccount>(SnapshotLifecycle.Inline));
await Built("Create(Movement)", o => o.Projections.Snapshot<CreateAccount>(SnapshotLifecycle.Inline));
await Built("ShouldDelete(Movement)", o => o.Projections.Snapshot<DeleteAccount>(SnapshotLifecycle.Inline));
await Built("EventProjection.Project(Movement)", o => o.Projections.Add(new MovementProjection(), ProjectionLifecycle.Inline));
await Built("control: EventProjection.Project(Deposited)", o => o.Projections.Add(new DepositProjection(), ProjectionLifecycle.Inline));

Task Built(string name, Action<StoreOptions> configure) => Try(name, async () => { using var s = Store(configure); return "store built"; });
Task Codes(string name, Func<IQueryable<Coded>, IQueryable<Coded>> f) =>
    Try(name, async () => Names(await f(q.Query<Coded>()).Select(x => x.Name).ToListAsync()));
async Task<object?> Raw(IQuerySession s, string table, Guid? id = null)
{
#if MARTEN
    var sql = $"select data::text from qprobe.mt_doc_{table}";
#elif POLECAT
    var sql = $"select cast(data as nvarchar(max)) from qprobe.pc_doc_{table}";
#else
    var sql = $"select json(data) from fi_doc_{table}";
#endif
    var rows = (await s.AdvancedSql.QueryAsync<string>(sql, CancellationToken.None)).Select(x => JsonDocument.Parse(x).RootElement);
    string Member(JsonElement e, string name) => e.EnumerateObject().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => p.Value.GetRawText().Replace(" ", "")).SingleOrDefault() ?? "<absent>";
    return string.Join(" | ", rows.Where(e => id is null || Member(e, "id") == $"\"{id}\"").Select(e => $"{Member(e, "name")} {Member(e, "payment")}").Order());
}
static string Sql<T>(IQuerySession s, IQueryable<T> query) where T : class =>
#if MARTEN
    query.ToCommand().CommandText;
#else
    s.ToSql(query);
#endif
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
    try { Out.Say($"{name} => {await f()}"); }
    catch (Exception e) { Out.Say($"{name} => {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}"); }
}

static class Out
{
    static readonly TextWriter Writer = Console.Out;
    public static void Say(string line) => Writer.WriteLine(line);
}

public record Card(string Last4);
public record Cash(decimal Amount);
[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
public union Payment(Card, Cash);
public record Line(Payment Payment);
public class Box { public Payment Payment { get; set; } }
public class Invoice
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Payment Payment { get; set; }
    public Payment? Maybe { get; set; }
    public Box Box { get; set; } = new();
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

public union Code(int, string);
public union Number(int, long);
public union Key(Guid, string);
public class Coded { public Guid Id { get; set; } public string Name { get; set; } = ""; public Code Code { get; set; } }
public class Numbered { public Guid Id { get; set; } public Number Number { get; set; } }
public class Keyed { public Guid Id { get; set; } public Key Key { get; set; } }
public enum Stage { Draft, Shipped }
public union State(Stage, Card);
public union Label(Stage, string);
public class Staged { public Guid Id { get; set; } public string Name { get; set; } = ""; public State State { get; set; } }
public class Labelled { public Guid Id { get; set; } public string Name { get; set; } = ""; public Label Label { get; set; } }
public union Settlement(Payment, string);
public class Settled { public Guid Id { get; set; } public string Name { get; set; } = ""; public Settlement How { get; set; } }

public partial class BothAccount
{
    public Guid Id { get; set; }
    public List<string> Calls { get; set; } = [];
    public static BothAccount Create(Opened e) => new();
    public void Apply(Movement e) => Calls.Add($"Movement({e.Value!.GetType().Name})");
    public void Apply(Withdrawn e) => Calls.Add("Withdrawn");
}
public partial class EnvelopeAccount
{
    public Guid Id { get; set; }
    public static EnvelopeAccount Create(Opened e) => new();
    public void Apply(IEvent<Movement> e) { }
}
public partial class CreateAccount
{
    public Guid Id { get; set; }
    public static CreateAccount Create(Movement e) => new();
    public void Apply(Opened e) { }
}
public partial class DeleteAccount
{
    public Guid Id { get; set; }
    public static DeleteAccount Create(Opened e) => new();
    public bool ShouldDelete(Movement e) => true;
}
public partial class MovementProjection : EventProjection { public void Project(Movement e, ProjectionSession ops) { } }
public partial class DepositProjection : EventProjection { public void Project(Deposited e, ProjectionSession ops) { } }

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

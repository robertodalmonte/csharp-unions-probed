# 13. Unions in LINQ queries: Marten, Polecat, Fisher

*Verified on SDK `11.0.101` / runtime `11.0.1`, EF Core `11.0.1`, Marten `10.3.0` on PostgreSQL 16,
Polecat `6.2.0` on SQL Server 2025 and Fisher `2.1.0` on SQLite, 2026-12-16. Probes: `QLinq` (no
database; [output](../probes/QLinq/output.txt)), and one source file run against the three stores:
`QMarten` ([output](../probes/QMarten/output.txt)), `QPolecat`
([output](../probes/QPolecat/output.txt)), `QFisher` ([output](../probes/QFisher/output.txt)).
Prompted by Jeremy Miller,
["C# Union Types in Marten LINQ"](https://jeremydmiller.com/2026/12/15/c-union-types-in-marten-linq/),
2026-12-15.*

A union pattern does not compile inside an expression tree, so every LINQ provider has to be
reached through `.Value`. Past that point the three stores mostly do what the article says, and
refuse loudly what they cannot translate. Four things go wrong **with no exception**:

| Silent failure | Store |
|---|---|
| [Giving a case a new property hides the rows already stored](#the-trap-a-case-gains-a-property-and-its-old-rows-vanish) | Marten, Polecat |
| [The Newtonsoft serializer stores a union and reads back an empty one; the next save erases it](#newtonsoft-loses-the-union) | Marten |
| [A patch through `.Value` writes a stray property and leaves the union unchanged](#patching) | Polecat |
| [`!(a == b)` returns different rows on different stores](#what-the-stores-translate) | Fisher against the other two |

The first three are reported: JasperFx/marten#6329 and JasperFx/polecat#1235, JasperFx/marten#6328,
JasperFx/polecat#1234 ([10](10-documentation-and-upstream.md)).

```csharp
public record Card(string Last4);
public record Cash(decimal Amount);
[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
public union Payment(Card, Cash);
```

## What compiles in an expression tree

| In `Expression<Func<Invoice, …>>` | Result |
|---|---|
| `x.Payment.Value is Card` | compiles, `TypeIs` |
| `((Card)x.Payment.Value!).Last4 == "1234"` | compiles |
| `(x.Payment.Value as Cash)!.Amount > 50m` | compiles |
| `x.Payment.Value == null` | compiles |
| `x.Maybe!.Value.Value is Card` (a `Payment?`) | compiles |
| `x.Payment is Card`, `is Card { … }`, `is null`; `x.Maybe is Card` | `CS8122`: *An expression tree may not contain an 'is' pattern-matching operator* |
| `x.Payment.Value is Card { Last4: "1234" }`, `x.Payment.Value is null` | `CS8122` as well |
| `(Payment)new Card("9")` | `CS9369`: *An expression tree may not contain a union conversion* |
| `(Card)x.Payment` / `x.Payment as Card` / `x.Payment == null` | `CS0030` / `CS0039` / `CS0019`, in a tree or out of it |

`CS8122` is not about unions: `x.Name is { Length: 3 }` on a plain `string` gets it too
(`PLAIN_IS_PROPERTY`, the control). What is particular to a union is that even the bare `is Card`
counts as a pattern, because it has to unwrap ([03](03-pattern-matching.md)). `.Value` is an
`object?`, so `.Value is Card` is the old type test that trees have always allowed. It rescues the
type test only, not property patterns. A `switch` expression is `CS8514` ([12](12-a-union-tutorial-checked.md)).

## EF Core

Compiling is not translating. A mapped union property fails when the model is built: *"The type
'Payment' cannot be mapped because union types are not supported"*, pointing at
dotnet/efcore#36375. With the property ignored, `Where(x => x.Payment.Value is Card)` throws
*"could not be translated"*. The bridge on page [08](08-ef-core.md) is still the way.

## What the stores translate

All three store the union as System.Text.Json writes it, the bare case
([04](04-system-text-json.md)), and recognize a case by its shape. `x.Payment.Value is Card` is,
with the syntax reduced to what is tested:

| Store | Test for `Card` |
|---|---|
| Marten, Polecat | `Payment` is an object, **has `Last4`**, and has no `Amount` |
| Fisher | `Payment` is an object and has no `Amount` |

Five rows: two cards (`1234`, `9`), two cash (10, 99), one `default` union, stored as `null`.

| Query | Marten, Polecat | Fisher |
|---|---|---|
| `Value is Card` | both cards | same |
| `!(Value is Card)` | both cash, and the `default` | same |
| `((Card)Value).Last4 == "1234"` | card 1234 | same |
| `((Card)Value).Last4 != "1234"` | card 9 | same |
| `!(((Card)Value).Last4 == "1234")` | card 9, **both cash and the `default`** | **card 9** |
| `((Cash)Value).Amount > 50` | cash 99 | same |
| `(Value as Cash).Amount > 50` | cash 99 | `BadLinqExpressionException`; write the cast |
| `Value == null` | the `default` | same |
| `is Card` on a `Payment?`, and on a union inside a nested object | the one row that has it | same |

**On Marten and Polecat `a != b` and `!(a == b)` return different rows**, because the case test is
part of the comparison and `!` negates it too. On Fisher they return the same ones. In-memory C# agrees
with neither: on a row holding `Cash`, the cast throws `InvalidCastException` and the `as` form
`NullReferenceException`. Write the case test explicitly when negating:
`x.Payment.Value is Card && …`.

### Primitive and enum cases

`Code(int, string)` needs no classifier and reads back on every store. `Value is int`,
`(int)Value > 3` and `(string)Value == "7"` return the right rows, and the number `7` is never
confused with the text `"7"`. `!((int)Value == 7)` splits the stores exactly as above.

| Union | Result on all three, unless noted |
|---|---|
| `(int, long)` | query refused: *both written as a JSON Number* |
| `(Guid, string)` | written; query refused: *both written as a JSON String* |
| `(Stage, Card)`, `Stage` an enum | round-trips; `Value is Stage` works |
| the same, `(Stage)Value == Stage.Shipped` | **Marten refuses it**; Polecat and Fisher translate it |
| `(Stage, string)`, enums stored as integers | round-trips and can be queried |
| `(Stage, string)`, **enums stored as strings** | written, then `JsonException` on read; query refused |

The last pair is the one to notice: a serializer setting made for readability turns a working union
into documents that cannot be read.

## The trap: a case gains a property and its old rows vanish

Version 1 of an application writes `Card(string Last4)`. Version 2 reads the same table with
`Card(string Last4, string Holder)`. One card was written by each, both with `Last4` = `1234`:

| Version 2 | Marten, Polecat | Fisher |
|---|---|---|
| loaded, then `x.Payment is Card` in memory | new card, **old card** | same |
| in SQL, `Value is Card` | new card | new card, old card |
| in SQL, `((Card)Value).Last4 == "1234"` | new card | new card, old card |
| in SQL, `!(Value is Card)` | old cash, **old card** | old cash |

On Marten and Polecat the generated SQL now also demands `Holder`, which the old JSON does not
have. The old card is missing from the cards, and is returned among the rows that are not cards.
Nothing throws: the stores refuse cases they can see are ambiguous from the types, but the age of
a stored row is not in the types. Deserialization is more lenient: a missing positional record
parameter is not an error, so the old row is a `Card` with `Holder` set to `null`. Fisher tests only
that the other case's property is absent, so it keeps finding the row.

Declaring the new property nullable fixes it only where the serializer may leave a `null` out:

| Version 2 declares | Marten's default | Marten with `WhenWritingNull` | Polecat's default |
|---|---|---|---|
| `string Holder` | old card lost | not run | old card lost |
| `string? Holder` | **old card lost** | found | found |

Marten writes `"Holder": null` by default, so it counts the property as always present; Polecat
omits it. On Marten, set `DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull`. The other
way out is to rewrite the stored rows when the case changes. Either way, count the rows of the case
before and after the deployment: no exception will tell you.

## Newtonsoft loses the union

Marten with `UseNewtonsoftForSerialization()`:

| Step | Result |
|---|---|
| write a `Payment` holding `Card("1")` | succeeds; stored as `{"Value": {"$type": "Card, QMarten", "Last4": "1"}}` |
| read it back | **a `default` union, no exception** |
| load, change only `Name`, save | stored as `{"Value": null}`: **the card is gone** |
| any query on the union | `BadLinqExpressionException`, naming the serializer |

Json.NET sees a struct with one read-only property: it can write it and cannot set it. The article
says Marten refuses this serializer. It refuses the *queries*; nothing stops the writes. The Polecat and
Fisher packages offer no Newtonsoft option.

## Patching

| `Patch<Invoice>(id).Set(…)` | Marten | Polecat | Fisher |
|---|---|---|---|
| `x => x.Payment, (Payment)new Cash(7)` | replaced | replaced | **refused** |
| `x => ((Card)x.Payment.Value!).Last4, "3333"` | refused | `NotSupportedException` | refused |
| `x => x.Payment.Value, new Cash(8)` | refused | **accepted, wrong** | refused |

The wrong one leaves `{"last4":"2222","value":{"amount":8}}` in the database. The save succeeds and
the union still reads as the old `Card`. `.Value` is how every query is spelled, so this is an easy
line to write: patch the whole member. On Fisher, load the document, change it and store it.

## What the stores refuse

Each is a `BadLinqExpressionException` on all three:

- `Value is string` when `string` is not a case.
- A union inside a child collection predicate (`x.Lines.Any(l => l.Payment.Value is Card)`).
- `GroupBy(x => x.Payment)`.
- **Two data-less cases**, `Approval(NotRequired, Pending)`: *a stored Pending can look exactly like
  a NotRequired* (Marten's words). Writing the document succeeds first; only the query complains. This
  is the state union of page [04](04-system-text-json.md), and the answer there stands: a `closed`
  hierarchy with `$type`.
- **A case that is itself a union**, `Settlement(Payment, string)`: both `Value is Payment` and
  `Value is string`. This too is written without complaint, and then cannot be read: `JsonException`,
  *JSON token type 'StartObject' is not supported for union type 'Settlement'*.

## Overlapping shapes: refused as a document, fine as an event

`Movement(Deposited(Amount), Withdrawn(Amount, Reason))` is a subset shape. The three stores agree.

| As | Result |
|---|---|
| a document member, no classifier | **written, then unreadable**: `JsonException`, *JSON value type 'Object' is ambiguous* |
| a document member, structural classifier | `NotSupportedException` on write |
| an event | works |

An appended union is stored as its active case under that case's own event type name
(`deposited`, `withdrawn`), so the name is the discriminator the JSON lacks, and one
`Apply(Movement)` with a `switch` receives every case. `default(Movement)` is refused on append:
*Union 'Movement' has no active case*. An event union is the one persisted use of a bare union on
these pages that does not depend on the shape of its cases.

| Projection method | Result on all three |
|---|---|
| `Apply(Movement)` | called for every case |
| `Apply(Movement)` and `Apply(Withdrawn)` in one class | `Withdrawn` goes to the second only |
| `Apply(IEvent<Movement>)`, `Create(Movement)`, `ShouldDelete(Movement)`, `EventProjection.Project(Movement)` | `InvalidProjectionException` when the store is built |

## Not tested

Unions as duplicated fields or indexes, compiled queries, the async daemon, `AddEventType<TUnion>()`,
multi-tenancy, and what happens to stored rows when a property of a case is renamed or removed.

## How to re-run

```
dotnet run --project probes/QLinq
dotnet build probes/QLinq --no-incremental -p:DefineConstants=IS_CASE     # names at the top of Program.cs

docker run --rm -e POSTGRES_PASSWORD=postgres -p 127.0.0.1:55433:5432 postgres:16
dotnet run --project probes/QMarten        # or set PROBE_PG

# SQL Server 2025 (LocalDB will do), after: create database qpolecat
dotnet run --project probes/QPolecat       # or set PROBE_SQL

dotnet run --project probes/QFisher        # a SQLite file in the output folder
```

The server probes wipe what the store owns in the schemas `qprobe*`. Use a throwaway database.

# 13. Unions in LINQ queries, and Marten

*Verified on SDK `11.0.101` / runtime `11.0.1`, EF Core `11.0.1`, Marten `10.3.0` and
PostgreSQL 16, 2026-12-16. Probes: `QLinq` (no database; [output](../probes/QLinq/output.txt)) and
`QMarten` ([output](../probes/QMarten/output.txt)). Prompted by Jeremy Miller,
["C# Union Types in Marten LINQ"](https://jeremydmiller.com/2026/12/15/c-union-types-in-marten-linq/),
2026-12-15.*

Two findings. A union pattern does not compile inside an expression tree, so every LINQ provider
has to be reached through `.Value`. And where the provider recognizes a case by its JSON
properties, **giving a case a new property makes the rows already stored disappear from queries,
with no error**, although the same rows still load correctly.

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

## Marten: what it translates

Marten 10 stores the union as System.Text.Json writes it, the bare case
([04](04-system-text-json.md)), and recognizes a case by its shape. `x.Payment.Value is Card` becomes:

```sql
jsonb_typeof(d.data -> 'Payment') = 'object'
and (d.data -> 'Payment' -> 'Last4')  is not null
and (d.data -> 'Payment' -> 'Amount') is null
```

Five rows: two cards (`1234`, `9`), two cash (10, 99), one `default` union (`data->>'Payment'` is null).

| Query | Rows |
|---|---|
| `Value is Card` | both cards |
| `!(Value is Card)` | both cash, and the `default` |
| `((Card)Value).Last4 == "1234"` | card 1234 |
| `((Card)Value).Last4 != "1234"` | card 9 |
| `!(((Card)Value).Last4 == "1234")` | card 9, **both cash and the `default`** |
| `(Value as Cash).Amount > 50` | cash 99 |
| `Value == null` | the `default` |
| `is Card` on a `Payment?` | the one row that has it |

**`a != b` and `!(a == b)` return different rows.** The case test is part of the comparison, so
`!` negates the test as well. Nor does in-memory C# agree with either: on a row holding `Cash`,
the cast throws `InvalidCastException` and the `as` form `NullReferenceException`. Write the case
test explicitly when negating: `x.Payment.Value is Card && …`.

## The trap: a case gains a property and its old rows vanish

Version 1 of an application writes `Card(string Last4)`. Version 2 reads the same table with
`Card(string Last4, string Holder)`. One row was written by each:

| Version 2 | Rows |
|---|---|
| loaded, then `x.Payment is Card` in memory | new card, **old card** |
| in SQL, `Value is Card` | new card |
| in SQL, `((Card)Value).Last4 == "1234"` (both rows match) | new card |
| in SQL, `!(Value is Card)` | old cash, **old card** |

The generated SQL now also demands `'Holder' is not null`, which the old JSON does not have. The
old card is missing from the cards, and is returned among the rows that are not cards. Nothing
throws: Marten refuses cases it can see are ambiguous from the types, but the age of a stored row
is not in the types. Deserialization is more lenient: a missing positional record parameter is not an
error, so the old row is a `Card` with `Holder` set to `null`.

Making the property nullable is not enough by itself:

| Version 2 declares | Serializer | Old card found in SQL |
|---|---|---|
| `string Holder` | Marten's default | no |
| `string? Holder` | Marten's default | **no** |
| `string? Holder` | `DefaultIgnoreCondition = WhenWritingNull` | yes |

Under the default settings a `null` is written out as `"Holder": null`, so Marten counts the
property as always present. Only when the serializer may omit it does the test stop demanding it.
The other way out is to rewrite the stored rows when the case changes. Either way, count the rows
of the case before and after the deployment: no exception will tell you.

## What Marten refuses

All `BadLinqExpressionException`, with a message that says what to do instead:

- `Value is string`: *string is not a case of Payment, whose cases are Card, Cash*.
- A union inside a child collection predicate (`x.Lines.Any(l => l.Payment.Value is Card)`).
- `GroupBy(x => x.Payment)`.
- **Two data-less cases**, `Approval(NotRequired, Pending)`: *a stored Pending can look exactly like
  a NotRequired*. Writing the document succeeds first; only the query complains. This is the
  state union of page [04](04-system-text-json.md), and the answer there stands: a `closed`
  hierarchy with `$type`.

## Overlapping shapes: refused as a document, fine as an event

`Movement(Deposited(Amount), Withdrawn(Amount, Reason))` is a subset shape.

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

## Not tested

Polecat and Fisher (the article says they behave the same), primitive and enum cases, nested
unions, unions on nested objects, patching, the Newtonsoft serializer, `IEvent<TUnion>` and the
`Create` / `ShouldDelete` refusals.

## How to re-run

```
dotnet run --project probes/QLinq
dotnet build probes/QLinq --no-incremental -p:DefineConstants=IS_CASE     # names at the top of Program.cs

docker run --rm -e POSTGRES_PASSWORD=postgres -p 127.0.0.1:55433:5432 postgres:16
dotnet run --project probes/QMarten        # or set PROBE_PG; removes everything Marten owns in the schema "qmarten"
```

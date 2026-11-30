# 12. A published union tutorial, checked claim by claim

*Compiled and run on SDK `11.0.100` (Roslyn `5.12.0.0`, runtime `11.0.0`, EF Core SQLite `11.0.0`)
on 2026-11-30, at the default language version. Probe: `QArticle`, 44 cases, full output in
[`probes/QArticle/output-ga.txt`](../probes/QArticle/output-ga.txt).*

The article is *Union Types in C# 15: The Most Awaited Feature in 6 Years* (antondevtips.com,
2026-11-17), a tutorial that walks from the `union` keyword through closed hierarchies,
System.Text.Json, ASP.NET Core, a union-aware `Result<T>`, a non-boxing custom union and EF Core.
It was read in full. Every claim a compiler or a run can settle became a case in `QArticle`, built
from the article's own code and completed only where the article leaves a type out. Ids: `D`
declaring, `P` patterns, `N` null and default, `B` union bodies, `C` closed hierarchies, `J`
System.Text.Json, `R` the `Result<T>` provider, `Q` the non-boxing union, `K` class-based and
`IUnion`, `E` EF Core.

**Result: the article is right on almost every compiler fact it states. Seven statements are wrong
or wider than what the build does, and its own `Result<T>` has three failure modes it does not
mention.** The wrong ones first.

## Where the article is wrong or imprecise on GA

1. **"The compiler tracks this for you. When the union may be empty, it asks you to handle null."
   It does not (`N02`).** The article's own sample, `PaymentMethod empty = default;` followed by
   the switch, compiles with **no warning** once the `null` arm is removed, and throws
   `SwitchExpressionException` at run time. The same holds for `new PaymentMethod()`, an array
   slot and a `default` argument. The compiler asks only when the input is `PaymentMethod?`
   (`N03`, `CS8655`), when a case type is itself nullable, or after an `is null` test in the same
   method ([02](02-the-null-valued-union.md)). The `null` arm in the article's sample is correct;
   the sentence that says the build will demand it is not.
2. **The `_` arms in the union body give up the guarantee the article is selling (`B01`-`B03`).**
   `ShippingRate.Calculate` ends in `_ => throw` and `Name` in `_ => "Unknown"`, explained as
   "the `_` arm handles a default union". It does, and it also swallows every future case: with a
   fourth case added and not handled, `Name` compiles with no diagnostic and returns `Unknown`
   (`B02`). With `null` in place of `_` the same body gets `CS8509 … the pattern 'Pickup' is not
   covered` (`B03`). The article's own `OneOrMore<T>.AsEnumerable` uses `null => []`, which is
   the right arm.
3. **"3 patterns don't unwrap: the discard, the `var` pattern and the `not` pattern."** Five do
   not. A property pattern with no type does not either, as the article shows two paragraphs
   earlier (`P04`, `CS0117`), and neither does a list pattern: `many is [1, 2]` on
   `OneOrMore<int>` is `CS8985` plus `CS0021`, although the `IEnumerable<T>` case would support
   one (`P06`).
4. **"You can't combine `closed` with `sealed`, `static` or `abstract` (error `CS9381`)."** Two
   codes (`C03`): `sealed` and `static` are `CS9381`; `abstract` is `CS9384`, *a closed type
   cannot be marked abstract because it is always implicitly abstract*.
5. **"Every union implements `IUnion`, so you can also detect unions at runtime."** The article's
   own union-aware `Result<TValue>` does not (`R02`): `(object)result is IUnion` is `False`, and
   its interfaces are `IUnionMembers` and `IEquatable<T>`. The keyword always emits `IUnion`
   (`D03`); a hand-written union has it only if its author writes it. Runtime code that looks for
   `IUnion` misses every provider-pattern union. `[Union]` is the marker all of them carry.
6. **"A number becomes the `int` case and a string becomes the `string` case", then "because
   ASP.NET Core uses System.Text.Json, unions work everywhere JSON is used."** The first is true
   under `JsonSerializerOptions.Default` (`J01`). ASP.NET Core and `HttpClient`'s JSON helpers use
   `JsonSerializerOptions.Web`, and under it `"EXT-1042"` is a `JsonException`: *JSON value type
   'String' is ambiguous for union type 'OrderReference'* (`J02`). The article only **returns**
   `OrderReference` from an endpoint, which works; a client that reads that response with
   `GetFromJsonAsync<OrderReference>`, or an endpoint that takes it as a body, fails on every
   string. Why, the ruling that it stays, and the three fixes are in [05](05-aspnet-core.md).
7. **"Route values, query strings, headers and form fields can't bind to a union."** They bind
   once the union implements `IParsable<T>` (`QParsable`, [05](05-aspnet-core.md)). And without
   it "can't bind" is four different behaviours, one of them silent: a Minimal API `[FromForm]`
   union parameter returns 200 with a null-valued `default`. Not re-run with the article's types.

## What the article's `Result<TValue>` does that it does not say

The type compiles and works exactly as described for the three paths the article shows (`R01`):
a value, one `Error` through the existing implicit operator, a list of errors. The claim "your
existing implicit operators still win over union conversions" holds (`R03`, and page
[01](01-what-the-compiler-generates.md)). A `record struct` provider does not have the stack
overflow a `record class` provider has ([07](07-hand-written-unions.md)). But "there's no
`IsError` check to forget, and no `Value` access that can throw" is too strong (`R02`):

- **`default(Result<T>)` in the two-arm switch throws `NullReferenceException`.** The
  `Errors { get; } = []` initializer does not run for `default`, so `IsError` dereferences
  `null`. No warning.
- **A success holding `null` throws `SwitchExpressionException`.** `Result<T> r = (T)null!`
  builds a union whose `Value` is `null`, the switch has no `null` arm, and the compiler does not
  ask for one (item 1).
- **`ToString()` on a failed result throws.** It is a `record struct`, so the synthesized
  `ToString` reads every public property, `Value` included, and `Value` throws
  `InvalidOperationException` when `IsError`. Logging `{result}` on the failure path is enough.
  This one is not a union matter; it was there before `[Union]` was added.

## The EF Core value converter, run

Both options work as written on EF Core `11.0.0` / SQLite. The closed hierarchy maps as TPH
with the `Method` discriminator, reads back into the exhaustive switch, and `OfType<T>` and
`p is CardPayment` translate (`E01`). The converter stores `id:1001` and `ext:EXT-1042`, reads
them back as the right cases, leaves untouched entities `Unchanged` and marks a reassigned one
`Modified` (`E02`). What the article leaves out (`E03`-`E07`):

- **An order whose reference was never set fails at `SaveChanges`**, as `DbUpdateException`
  wrapping the converter's *Order reference has no value*. That is the `null` arm doing its job,
  and it is the right arm.
- **A row the converter did not write is read without complaint.** `FromDatabase` treats anything
  that does not start with `id:` as an external number and cuts four characters off it: a stored
  `LEGACY-123` comes back as the `string` case `CY-123`. A stored `id:12a` is a `FormatException`.
  The prefix scheme itself is sound (an external number `id:7` is stored as `ext:id:7` and comes
  back intact); the hole is the missing check for the `ext:` prefix.
- **Filtering on the whole value does translate.** "EF Core can't translate pattern matching on a
  converted union" is true (`E07`, *could not be translated*), and `==` does not compile because
  a union has no equality operator (`E05`, `CS0019`). But
  `Where(o => o.Reference.Equals(wanted))` becomes `WHERE "o"."Reference" = @wanted` with the
  parameter converted to `'id:1001'` (`E04`).
- "Expression trees can't contain switch expressions" is `CS8514` (`E06`).

The mutable-state defect that makes TPH lose on page [08](08-ef-core.md) is about a row whose
case changes after it is written. A payment does not change method, so it does not apply to the
article's example.

## New here: the non-boxing access pattern, observed

Page [07](07-hand-written-unions.md) recorded that the compiler is documented to prefer
`TryGetValue` over `Value` and that the call had not been observed. `Q01` traces the article's
`Quantity` with a line printed from each member:

| Pattern on a `Quantity` | Members called |
|---|---|
| `switch { int … , decimal … }` holding an `int` | `TryGetValue(out int)` |
| the same switch holding a `decimal` | `TryGetValue(out int)`, then `TryGetValue(out decimal)` |
| `is null`, `is not null` | `HasValue` |
| `is int`, `is 12`, `is > 10` | `TryGetValue(out int)` |
| `is object o` | `HasValue`, then `Value` (this one boxes) |
| the switch on `default(Quantity)` | both `TryGetValue` overloads, then `SwitchExpressionException`; no warning |

`Value` is never read by a type, constant or relational pattern. `Q02` reproduces the article's
allocation figure: 1,000 values created and matched, half `int` and half `decimal`, allocate
**28,000 B** through `union BoxedQuantity(int, decimal)` and **0 B** through `Quantity`
(`GC.GetAllocatedBytesForCurrentThread`, x64). The timings were not measured.

## Confirmed on GA

| Claim | Case | Result |
|---|---|---|
| Implicit conversion from each case; `Value` holds it | `D01` | `PayPal { Email = john@example.com }`, `CreditCard` |
| A non-case type is `CS0029` | `D02` | *Cannot implicitly convert type 'string' to 'PaymentMethod'* |
| A struct with `[Union]`, `IUnion`, one constructor per case, one `object?` field | `D03` | as stated; `Option<T>` compiles |
| No discard arm needed; property and list patterns on the case | `P01` | no diagnostics |
| A missing case is `CS8509` naming it | `P02` | *the pattern 'BankTransfer' is not covered* |
| `is PayPal { … }` unwraps, `is { Value: PayPal }` does not | `P03` | `True`, `True` |
| `is PaymentMethod` | `P05` | `CS8121` |
| For `PaymentMethod?`, `null` matches a missing union and a null-valued one | `N04` | both print *No payment method selected* |
| The `ShippingRate` body and its outputs | `B01` | `Per kilogram: 10.0`, `Flat rate: 7.5` |
| `OneOrMore<T>` and its outputs | `B04` | `express`; `fragile, insured`; `default` gives an empty sequence |
| Body rules | `B05`, `B06` | `CS9373` for a field and an auto-property, `CS9375`, `CS9374` |
| Positional switch over the closed hierarchy; a type parameter constrained to it | `C01` | no diagnostics |
| One case left out of the constrained switch | `C02` | `CS8509`, but it names `'TStatus'`, not the missing `Cancelled` |
| `Constant<U> : Tree<int>` | `C04` | `CS9383`, message as quoted |
| Nullable closed input with no `null` arm | `C05` | `CS8655` |
| Closed enums are not in C# 15 | `C06` | `CS0106: The modifier 'closed' is not valid for this item`. csharplang#9011 is the open proposal, milestone Working Set (read 2026-11-30) |
| A case that is not sealed can be derived from | `C07` | `Returned : Delivered` compiles and `is Delivered` |
| The structural classifier | `J03` | `{"Email":…}` under `Default` and `{"email":…}` under `Web` give `PayPalDetails`; `{}`, both cases' properties, a typo and camelCase under `Default` are `JsonException`. `{"number":"4111"}` with no holder is accepted as `CardDetails` with a `null` `Holder` |
| `InferClosedTypePolymorphism` on the closed base | `J04` | `{"$type":"InTransit",…}` round-trips; no `$type`, or `$type` not first, is `NotSupportedException` (a 500 in ASP.NET Core, [05](05-aspnet-core.md)) |
| Class-based union: `null` matches a null reference and a null `Value` | `K01` | both print *No lookup* |
| `boxed is IUnion { Value: PayPal }` on a keyword union | `K02` | matches |

## Not tested

- The article's HTTP endpoints, OpenAPI document, SignalR and Blazor statements. The same shapes
  are on page [05](05-aspnet-core.md) (`anyOf` with `"type":"object"`, document version `3.2.0`,
  a returned union is always 200); they were not re-run with the article's types.
- The cross-assembly error for deriving from a closed class. The article gives a paraphrase;
  the compiler's text is `CS9382` on page [06](06-closed-hierarchies.md).
- The benchmark timings (5.4 µs against 3.6 µs).
- The history: the 2017 proposal date and "the biggest change since records".

## How to re-run

```
dotnet build probes/QArticle
dotnet run --no-build --project probes/QArticle            # all cases
dotnet run --no-build --project probes/QArticle -- N       # ids starting with N
```

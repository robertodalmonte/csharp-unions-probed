# 3. Pattern matching: which patterns unwrap to `Value`

*GA re-run on SDK `11.0.100`, 2026-11-11: unchanged from RC 3. `QLang` and
`QLang2` produce the same pattern results; `QIface`'s sealed/open interface checks
and the `RC1_IS_UNION_TYPE` builds still produce `CS8121` where documented.
[GA results](../probes/results/ga/README.md).*

*Verified on SDK `11.0.100-rc.1.26425.128`, 2026-09-11. Probes: `QLang`, `QLang2`.*
*One rule changed after RC 1's compiler was cut; that row is marked and was re-run on RC 2. Re-run on SDK
`11.0.100-rc.3.26522.148` (.NET 11 RC 3) on 2026-10-26: unchanged, `is <union type>` is still `CS8121` and `QIface` output is identical.*
*The switch statement section: `QSwitch`, SDK `11.0.101` / runtime `11.0.1`, 2026-12-25
([output](../probes/QSwitch/output.txt)).*

Most patterns applied to a union test its `Value`, which is what makes `approval is Rejected r`
read naturally. But it is decided pattern by pattern, and the exceptions are not intuitive.

| Pattern | Applies to |
|---|---|
| **Type / declaration** (`is Rejected r`) | `Value`. On RC 1 the union instance is tested first, then `Value` (see below). Under the current spec, `Value` only |
| Constant (`is null`, `is 10`), relational (`is > 9`) | `Value` |
| **Property / positional *without* a type** (`is { Name: … }`) | **the union itself, no unwrap** |
| Property / positional *with* a type (`is Rejected { … }`) | `Value` |
| `var`, discard `_`, list patterns | the union itself |
| `not` | passes its input through, so it never narrows |

```csharp
approval is Rejected r                // Value: the ordinary case
approval is { Rejector: … }           // CS0117: no type portion, so applied to the union itself
approval is Rejected { Rejector: … }  // OK: type portion present, unwraps to Value
if (GetApproval() is var a)           // `a` is the union, not the unwrapped case
GetApproval() switch
{
    not null and var v => …,          // `v` is still the union: `not null` returned its input
}
```

As compiled on RC 1:

- `is null` and `is not null` test `Value`.
- `is > 10` and `is 15` unwrap.
- `is { Approver: _ }` is `CS0117: 'FourEyesApproval' does not contain a definition for 'Approver'`.
- `is var` and `not null and var x` both capture the union itself.
- A discard compiles against a union and matches it (`u switch { _ => … }`).
- **A list pattern does not unwrap.** On `union OneOrMore<T>(T, IEnumerable<T>)`, `o is [1, 2]` is
  `CS8985: List patterns may not be used for a value of type 'OneOrMore<int>'` (plus `CS0021`),
  even though the `IEnumerable<T>` case would support one.

## A switch statement never names the missing case

`CS8509`, the warning that names the uncovered case ([02](02-the-null-valued-union.md)), belongs to the
switch **expression**. A switch **statement** over the same union never gives it. `QSwitch`, on
`union Gift(Book, Album, Clothes)`:

| Switch statement | Compiler | At run time |
|---|---|---|
| returns nothing, `Clothes` missing | **no diagnostic** | `Clothes` and `default` match no arm; nothing runs |
| every arm returns, all three cases, no `case null` | `CS0161: not all code paths return a value` | |
| every arm returns, all three cases and `case null` | compiles | every value is handled |
| every arm returns, `case null` present, `Clothes` missing | the same `CS0161`, which does not name `Clothes` | |
| every arm returns, `Clothes` missing, `default:` present | **no diagnostic** | `Clothes` lands in `default` |

So the two forms fail in opposite directions. The expression names a missing case and says nothing about
null. The returning statement refuses to compile without `case null`, and reports a missing case and a
missing null arm with the same words. `CS0161` is an error, not a warning, but the usual way to silence
it, a `default:` arm, turns the check off for good, exactly like `_ => throw` in an expression.

A closed class behaves the same way: with `Square` missing, a statement that returns nothing draws no
diagnostic; with both cases covered, one that returns is `CS0161` until `case null` is there, even when
the parameter is declared as the non-nullable `Shape`.

Moving a `switch` statement from a marker interface to a union therefore gains nothing by itself. Turn it
into an expression, or give it a value to return.

## `is <the union's own type>`: always true on RC 1, `CS8121` from RC 2

- **RC 1** implements the "Try-Both" rule: a type pattern tests the union instance first and
  `Value` second. `real is FourEyesApproval` and `default(FourEyesApproval) is FourEyesApproval`
  are both `true`, and the compiler says so: `warning CS0183: The given expression is always of the
  provided ('FourEyesApproval') type`.
- **The design changed after RC 1's compiler was cut.** LDM 2026-08-12 dropped Try-Both. The spec
  (dotnet/csharplang#10302) and the compiler (dotnet/roslyn#84897) both landed on `main` on
  2026-08-18. A type pattern on a union now tests **only `Value`**, and it is an error when no case
  type is pattern-compatible with the pattern's type.
- **RC 2 (`11.0.100-rc.2.26504.105`, 2026-10-14) carries the change.** Compiled: `real is
  FourEyesApproval` and `pet is Pet` are both `error CS8121: An expression of type 'Pet' cannot be
  handled by a pattern of type 'Pet'`. `QLang` and `QRepro3` no longer build as written; their
  `is <union type>` lines now sit behind `#if RC1_IS_UNION_TYPE`, which reproduces RC 1 only on
  an RC 1 SDK.

Either way, `is <union type>` is useless as a has-a-value test. Use `approval.Value is not null`
(or `approval is not null`, since `is null` tests `Value`). `is IUnion { Value: null }` works as a
generic runtime check only on an `object` or unconstrained `T` input, where it is an ordinary type
test. On a union-typed input it falls under the new rule and does not compile unless a case type
implements `IUnion`.

The same shift applies to **interfaces declared on the union**. A union that declares
`union GenUnion<T>(T, string) : IMarker` made `u is IMarker` always true on RC 1 (`CS0183` again,
because the instance is tested first). On RC 2 the union's own interfaces no longer count: the
pattern is true only when the held case implements `IMarker`. `QLang2`'s `GenUnion<T>` probe now
prints `g is IMarker: False`. The case where no case type can implement the interface is an error,
as the spec says (`QIface`, RC 2):

| Union | Interface pattern | RC 2 |
|---|---|---|
| `Pet(Cat, Bird)`, both cases implement `IPet` | `p is IPet` | compiles; `True` for a held case, `False` for `default` |
| `GenUnion<T>(T, string) : IMarker`, open `T` | `g is IMarker` | compiles; `True` only when `T` implements `IMarker` |
| `GenUnion<int>`, same union closed over `int` | `g is IMarker` | **`CS8121`**: no case type can implement it |
| `SealedU(SealedA, SealedB)`, sealed cases, no `IPet` | `u is IPet` | **`CS8121`** |
| `Plant(Fern, Moss)`, unsealed cases, no `IPet` | `u is IPet` | **compiles**: a subtype of `Fern` could implement it |

So the rule is about whether some type that could be held can implement the interface, not about
whether one does.

**Historical: corrected upstream on 2026-10-22** (dotnet/docs#56457; the reference now
says `CS8121`). **The language reference was wrong under both rules.** It said *"a pattern like `pet is Pet`
typically doesn't match"*. On RC 1 it always matched; on RC 2 it does not compile.
Code that relies on RC 1's `true` fails as a **build error** on RC 2, not as a silent behaviour
change. Reported as part of dotnet/docs#55951 ([10](10-documentation-and-upstream.md)).

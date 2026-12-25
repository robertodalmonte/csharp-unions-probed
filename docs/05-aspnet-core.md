# 5. ASP.NET Core: binding, validation, and the Web defaults

*GA re-run on SDK `11.0.100`, `Microsoft.AspNetCore.App 11.0.0` and OpenAPI `11.0.0`,
2026-11-11. MVC now validates the active union case: `QVal`'s invalid union body returns
400 with `errors.Value.Role`, matching the plain-record canary. Minimal API validation
continues to return 400; a missing `[Required]` union property still returns 200.
The RC results below are retained as history. [GA output](../probes/results/ga/QVal-run.txt).*

*Verified on `Microsoft.AspNetCore.App 11.0.0-rc.1.26425.128` and `Microsoft.AspNetCore.OpenApi`
of the same version, 2026-09-11 and 2026-09-15, one Kestrel host per probe, and re-run on
`11.0.0-rc.2.26504.105` on 2026-10-14 and on `11.0.0-rc.3.26522.148` on 2026-10-26 (every probe
identical to RC 2). Two findings changed on RC 2 (a union-level
`[JsonNumberHandling]` and Minimal API validation); every other result on this page that was
re-run reproduced unchanged. Probes: `UnionWeb`, `Probe2`, `RdgNoString`, `QOa`, `QVal`,
`QParsable`, `QFormCtor`.*

*Mapping the cases to status codes: `QMapped`, SDK `11.0.101`, `Microsoft.AspNetCore.App 11.0.1` and OpenAPI
`11.0.1`, 2026-12-25 ([output](../probes/QMapped/output.txt)).*

Microsoft's own account is *C# Unions and Closed Hierarchies in ASP.NET Core* (Dmitrii Korolev,
.NET Blog, 2026-09-10). Unions and closed hierarchies work anywhere ASP.NET Core hands the payload
to System.Text.Json: Minimal API bodies and results on both the reflection and the Request Delegate
Generator (RDG) paths, MVC formatters including `Task<T>`/`ValueTask<T>`, SignalR's
`JsonHubProtocol`, Blazor JS interop and persisted state. In the article's words, *"binding sources
that don't route through STJ don't support unions"*: query, route, header, form, and Blazor's
`[SupplyParameterFromQuery]`/`[SupplyParameterFromForm]`. The article does not say what "don't
support" does. Probed, it is four different behaviours, and one of them is silent.

## The headline type rejects every string in a body

ASP.NET Core deserializes with `JsonSerializerDefaults.Web`, which sets
`NumberHandling = AllowReadingFromString`. The `int` case can therefore claim a JSON String token,
so every string is ambiguous:

| Body posted to `union UnionIntString(int, string)` | Minimal API | MVC `[ApiController]` |
|---|---|---|
| `42` | 200 `42` | 200 `42` |
| `"hello"` | **400**: `JSON value type 'String' is ambiguous for union type 'UnionIntString'` | **400** ProblemDetails, same message under `errors.$` |

Any `JsonSerializerOptions.Web` consumer hits the same thing. It reproduces directly against
`JsonSerializer`, and `HttpClient.GetFromJsonAsync<UnionIntString>` against an endpoint returning
`"hello"` throws the same `JsonException`.

**This is by design and will not change.** The System.Text.Json area owner ruled so on
dotnet/runtime#133668 (2026-09-11). The proposed alternative, an exact token-kind match winning
before number-from-string coercion is considered, was rejected. Under the Web defaults a union
whose cases are distinct JSON kinds under `Default` is ambiguous, and `(int, string)` needs one of
the fixes below in any ASP.NET Core app.

SignalR is the exception the article mentions. The reason is its options, not special union
handling: `JsonHubProtocolOptions.PayloadSerializerOptions` uses `NumberHandling = Strict`,
camelCase naming and case-insensitive matching, and under those `"hello"` deserializes as the
`string` case.

### The fixes, as tested

- **Works, app-wide:** `builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict)`.
  `"hello"` then binds as the `string` case (200), and the OpenAPI schema is corrected with it.
  The cost: every numeric property in every Minimal API stops accepting `"42"`, a contract change
  of its own.
  - **MVC is not covered by it.** With only `ConfigureHttpJsonOptions` set, the same body posted to
    a controller is still 400. MVC also needs
    `AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.Strict)`.
- **Works on RC 2; did nothing on RC 1:** `[JsonNumberHandling(JsonNumberHandling.Strict)]` on
  the union type. On RC 1 it was still 400, because the cases' number handling was not taken from
  the union's attribute. The area owner called that "unexpected and should be fixed"
  (dotnet/runtime#133668, labelled `bug`, milestone `11.0.0`). It was fixed on `main` 2026-09-15 by
  dotnet/runtime#133673 (the union converter, the structural classifier, the schema exporter and
  the STJ source generator all read the union-level attribute). **RC 2 carries it**: `QRepro1`
  now deserializes `"hello"` into `IntOrStringStrict` under `JsonSerializerOptions.Web` without
  throwing, and `UnionWeb`'s `POST /int-string-strict "hello"` returns 200. It is the per-type fix
  that changes nothing app-wide. The unattributed `IntOrString` is unchanged and still ambiguous
  under `Web`. `QSrcGen` confirms the same behavior through a `JsonSerializerContext` on
  RC 2, RC 3 and GA: the attributed union accepts strings, while the plain union stays ambiguous.
- **Works, per type:** a custom classifier that decides by token kind.

  ```csharp
  public class StringFirstClassifier : JsonTypeClassifierFactory
  {
      public override bool CanClassify(JsonTypeClassifierContext context) => true;

      public override JsonTypeClassifier CreateJsonClassifier(
          JsonTypeClassifierContext context, JsonSerializerOptions options) =>
          static (ref Utf8JsonReader r) => r.TokenType switch
          {
              JsonTokenType.String => typeof(string),
              JsonTokenType.Number => typeof(int),
              _ => null,
          };
  }

  [JsonUnion(TypeClassifier = typeof(StringFirstClassifier))]
  public union IntOrString(int, string);
  ```

  Under `JsonSerializerOptions.Web`: `"hello"` → `string`, `"42"` → `string`, `42` → `int`. Note
  the second result: the classifier now decides that a quoted number is text.

### `Guid`, `DateTime` and `string` are the same trap, and `Strict` does not fix them

Probed in `QGuid` on RC 2. The `(int, string)` fixes above are specific to numbers. Two cases that
both read a JSON String token cannot be separated by token kind under **any** options:

| Union | `Default` | `Web` | `Web` + `NumberHandling.Strict` |
|---|---|---|---|
| `(Guid, string)`, guid text or `"hello"` | ambiguous | ambiguous | ambiguous |
| `(DateTime, string)`, ISO date or `"hello"` | ambiguous | ambiguous | ambiguous |
| `(Guid, int)` | guid text → `Guid`, `42` → `int`, `"42"` → exception | guid text **ambiguous**, `"42"` ambiguous | as `Default` |

The only fix is a custom classifier, and it has to read the text: `r.TryGetGuid(out _) ? typeof(Guid)
: typeof(string)`. That works (`guid text → Guid`, `"hello" → string`, `"" → string`, a number → the
classifier's `null`, a `JsonException`), but it is a content heuristic. A `string` case that
happens to hold guid text serializes as `"6f1c…"` and comes back as the `Guid` case.

### A union returned from an endpoint carries no status code

Probed in `QStatus`. `CreateOrderResult(OrderCreated, InvalidOrder, ProductNotFound)` returned from
a Minimal API (sync, async, inside `TypedResults.Ok`), an MVC action (`T`, `Task<T>`,
`ActionResult<T>`) answers **200 with the bare case** for every case, `{"message":"…"}` for the
invalid one and `{"productCode":"P404"}` for the missing one. `default(CreateOrderResult)` is
**200 `null`**. OpenAPI publishes one 200 response whose schema is
`{"type":"object","anyOf":[OrderCreated, InvalidOrder, ProductNotFound]}`. Mapping each case to
201, 400 or 404 is therefore the caller's job, as in the syncfusion article's controller, and the
`null` arm of that mapping switch is the only thing standing between `default` and a 500 (page 02).

### Mapping the cases to status codes: the wire is right, the document may not be

The usual shape is a service that returns a union and a Minimal API whose switch expression turns each
case into a result, as in Johan Smarius's
[Christmas article](https://www.johansmarius.dev/2026/12/the-why-of-unions-in-c-christmas-edition.html)
(2026-12-24). `QMapped` runs one mapping, 201, 404, 422 and 409, under each way of declaring what the
handler returns:

| The handler returns | On the wire | OpenAPI document |
|---|---|---|
| `Results.…` in every arm, nothing declared | right | **one `200` with no schema**, a status the endpoint never sends |
| the same, plus `.Produces<T>(…)` and `.ProducesProblem(…)` | right | all four, kept in step with the arms by hand |
| `Results<Created<…>, NotFound<…>, …>`, `TypedResults.…` arms | right | all four, with schemas |
| the same, with `ProblemHttpResult` for 422 and 409 | right | **201 and 404 only** |
| a union of typed results, as it is | **200 for every case**, body `{"value":{"listId":"L1"},"statusCode":404}` | one `200` with the union's schema |
| that union, implementing `IResult` and `IEndpointMetadataProvider` | right | every case, with schemas |

- **`Results<…>` stops at six types.** A seventh is `CS0305`. The last row has no such limit: `GiftHttp`
  in the probe has seven cases.
- **`TypedResults` arms need the declared return type.** Without it the build fails with `CS1678` and
  `CS1661`, which complain about `HttpContext` and `RequestDelegate` and never mention the return type.
- The bare union of results is a known defect: dotnet/aspnetcore#70454, open, milestone
  `.NET 12 Planning`, with a fix proposed in PR #70901 (both checked 2026-12-25).

The union that carries its own HTTP behaviour needs one line to execute and one per case for the document:

```csharp
public union GiftHttp(Created<GiftAdded>, NotFound<ListNotFound>, /* … */ Conflict<AlreadyOnList>)
    : IResult, IEndpointMetadataProvider
{
    public Task ExecuteAsync(HttpContext context) => ((IResult)Value!).ExecuteAsync(context);

    public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder)
    {
        Add<Created<GiftAdded>>(method, builder);   // one line per case; nothing checks that the list is complete
        // …
    }

    static void Add<T>(MethodInfo method, EndpointBuilder builder) where T : IEndpointMetadataProvider
        => T.PopulateMetadata(method, builder);
}
```

**It does not compile under the Request Delegate Generator.** The generated handler tests
`if (result == null)`, and a union is a struct: `CS0019: Operator '==' cannot be applied to operands of
type 'GiftHttp' and '<null>'`. The cause is not the union: a plain struct that implements `IResult` fails
with the same error. A file-based web app (`dotnet run app.cs`) hits it with no setting at all, because the
generator is on there by default. Reported as
[dotnet/aspnetcore#71353](https://github.com/dotnet/aspnetcore/issues/71353) (filed 2026-12-25). Three
changes, run with the generator on:

| Change | Result |
|---|---|
| give the union `operator ==(GiftHttp, object?)` and its pair | compiles; wire and document identical to the reflection build |
| declare the handler's return type as `IResult` | compiles; wire right, document back to one `200` with no schema |
| declare it as `GiftHttp?` | compiles, and is **wrong on both paths**: 200 for every case, the result object as the body |

Not tested: an MVC action returning such a union, and a published AOT build.

### The OpenAPI document is wrong in the same place

Under the default Web options, the `int` arm is published as
`{"type":["integer","string"],"pattern":"^-?(?:0|[1-9]\\d*)$","format":"int32"}` next to a
`{"type":"string"}` arm. The document declares the overlap and then advertises a string arm the
server rejects with 400. With `NumberHandling = Strict` in `ConfigureHttpJsonOptions`, the schema
becomes `{"anyOf":[{"type":"integer","format":"int32"},{"type":"string"}]}`, which matches the
server.

## Non-body binding sources

A union that does **not** implement `IParsable<T>`, by source; the last row is one that does:

| Binding | Compile time | Minimal, reflection | Minimal, RDG | MVC |
|---|---|---|---|---|
| `[FromQuery]`, `[FromHeader]` | **`ASP0020`, an error by default** | (if suppressed) 500 at first request: *"must have a valid TryParse method"* | (if suppressed) **200, and `?v=42` arrives as the `string` case `"42"`**; a union with **no** `string` case fails the build with `CS0029` in the generated file | 500 for both: *"Could not create an instance of type 'UnionIntString'. Model bound complex types must not be abstract or value types…"* |
| route `{v}` | **`ASP0020`** | (if suppressed) 500: *"Body was inferred but the method does not allow inferred body parameters"* | 400: *"Implicit body inferred…"* | `[ApiController]` infers `[FromBody]`, so **415** on a GET |
| `[FromForm]` | **nothing**: no `ASP0020`; RDG emits only `RDG003` and falls back to reflection | **200, and the handler receives `default(TUnion)` with `Value == null`** | same | **500**, the same message as `[FromQuery]` |
| `[AsParameters]` record with a union property | nothing | 500, body inferred | 400, body inferred | n/a |
| **any of the above, union implements `IParsable<TUnion>`** | nothing; `ASP0020` does not fire | **200, the case `TryParse` chose**, from query, header, route and form | same; the generated file reports `IsParsable = True` | **200**, same, `[ApiController]` included |

### `IParsable<T>` on the union is the whole fix

A union body may carry an interface list and methods:

```csharp
public union IntOrString(int, string) : IParsable<IntOrString>
{
    public static IntOrString Parse(string s, IFormatProvider? provider) =>
        TryParse(s, provider, out var r) ? r : throw new FormatException();

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out IntOrString result)
    {
        if (s is null) { result = default; return false; }
        result = int.TryParse(s, NumberStyles.Integer, provider, out var i) ? i : s;
        return true;
    }
}
```

Verified (`QParsable`): `?v=42` → `int 42`, `?v=abc` → `string abc`, a missing value → 400,
identically from `[FromQuery]`, `[FromHeader]`, route and `[FromForm]`, on reflection, RDG and MVC.
`ASP0020`'s own message names this fix. Which case wins for an input both cases could take (`"42"`)
is application policy, and `TryParse` is the right place for it. Non-body union binding is not a
missing feature; a diagnostic for the unparsable case is (dotnet/aspnetcore#66648).

### The `[FromForm]` silence is not union code

Probed with plain structs of the shape a union lowers to (`object? Value` plus constructors):

- `struct Opaque1 { Opaque1(int value); }` binds `value=42` by parameter name (200 `42`) and
  `default` for any other key. That is the ordinary missing-field rule.
- `struct Opaque2 { Opaque2(int value); Opaque2(string value); }` binds `default` with 200 for
  **every** key.

Union-free confirmation (`QFormCtor`): a `struct` or `class` with two public constructors binds
`default` / `null` with 200 for every key; with one constructor it binds by parameter name. MVC
refuses the same types at request time with a 500 whose message says why (`Could not create an
instance of type 'TwoCtorStruct'. Model bound complex types must not be abstract or value types
and must have a parameterless constructor…`). Minimal API says nothing, at any stage.

Why, from `dotnet/aspnetcore` `main` (read 2026-09-15):

1. `FormDataMetadataFactory.GetOrCreateMetadataFor` returns `null` when
   `type.GetConstructors().Length > 1` ("We can't select the constructor when there are multiple
   of them"), logged at `Debug`.
2. `ComplexTypeConverterFactory.CanConvert` is therefore `false`, and
   `FormDataMapperOptions.CreateConverter` throws `No converter registered for type …`.
3. `FormDataMapper.Map<T>` catches that, logs `CannotResolveConverter` at `Warning`, and returns
   `default`.
4. `RequestDelegateFactory` builds its options with `new FormDataMapperOptions()`, which uses
   `NullLoggerFactory.Instance`. Both log lines are discarded. The generated binding catches only
   `FormDataMappingException`, which this path never throws, so the handler runs.

A union lowers to one public constructor per case, so any union with two or more cases takes
step 1. dotnet/aspnetcore#51379 (open since 2023) is the same path for a class with a primary and
a parameterless constructor. dotnet/aspnetcore#69322, union-free and filed at the area owner's
request, asks for the mapper to refuse the type when the delegate is built (see
[page 10](10-documentation-and-upstream.md)).

### Three rules

1. **Never suppress `ASP0020` to get a union parameter to compile.** Behind it the two Minimal
   API paths disagree. Reflection throws per request. RDG passes the raw text through the union's
   implicit conversion from `string` (the generated line is `global::UnionIntString v_local =
   v_temp!;`) and returns 200, so an `int` sent as `?v=42` is silently the wrong case. For a
   union with no `string` case that generated line does not compile: `error CS0029: Cannot
   implicitly convert type 'string' to 'IntOrBool'`, reported against a generated file, while the
   reflection build of the same source succeeds.
2. **Minimal API `[FromForm]` on a non-parsable union has no guard at all.** No analyzer, no
   exception, no 400, and no log line even at `Debug` (the mapper logs to a null logger). A
   null-valued union reaches the handler and blows up in its first `switch`,
   or, if nothing switches on it, the handler serializes `null`. Implement `IParsable<TUnion>` on
   any union bound from a non-body source; failing that, bind the field as `string` and convert.
   MVC never binds a non-parsable union silently: it fails every non-body binding with a 500 from
   `ComplexObjectModelBinder`.
3. **MVC's ApiExplorer documents a parameter that cannot bind.** A `[FromQuery]` union appears
   in OpenAPI as a query parameter named `Value` with an empty schema: the struct's own property,
   decomposed.

## OpenAPI reflects the shape, not whether the union can be deserialized

`union UnionPet(Cat, Dog)` produces
`{"type":"object","anyOf":[{"$ref":"#/components/schemas/Cat"},{"$ref":"#/components/schemas/Dog"}]}`
identically with and without a classifier. A union the server cannot deserialize at all is
published as accepting either case. A `closed` hierarchy under `InferClosedTypePolymorphism` gets
`anyOf` plus `"discriminator":{"propertyName":"$type","mapping":{…}}` and `"required":["$type"]`.
Both use `anyOf`, not `oneOf`. The document version emitted is `3.2.0`.

## A closed hierarchy's discriminator failures are 500s

In Minimal API and MVC alike, in `Production` as well as `Development`. A body with no `$type`, or
with `$type` not first, throws `NotSupportedException: The JSON payload for polymorphic interface
or abstract type 'PaymentEvent' must specify a type discriminator`. That is HTTP 500 for a client
error.

In the out-of-order case the message is also wrong: the payload did specify one, but STJ reads
metadata only at the start of the object. `AllowOutOfOrderMetadataProperties = true`, set on both
option objects, fixes that case (200 in both stacks); a missing `$type` is still a 500. An unknown
`$type` is a `JsonException`, hence 400. If a closed hierarchy is a public request body, map that
`NotSupportedException` to 400 yourself.

## An unclassifiable union takes the whole route table down

*Filed as [dotnet/aspnetcore#69826](https://github.com/dotnet/aspnetcore/issues/69826) on
2026-10-14: should the failure be scoped to the endpoint that uses the union? Answered 2026-10-16
([comment](https://github.com/dotnet/aspnetcore/issues/69826#issuecomment-6199377701)): no product
change in .NET 11. Isolation would need a general treatment of endpoint-construction failures, and
building every endpoint at startup would change when user code runs and miss endpoints added later.
Better diagnostics, opt-in early validation and per-endpoint isolation are open for after .NET 11.
Milestone `.NET 12 Planning` (checked 2026-11-11); GA (`11.0.100`) reproduces both failures.*

The structural classifier's contract-time refusal ([04](04-system-text-json.md)) is thrown when
the endpoint's JSON contract is built, and *when* that happens depends on unrelated services:

- With authorization registered, the authorization middleware's policy cache enumerates endpoints
  inside `StartAsync`, and **the app fails to start**. `AddAuthorization()` alone is enough.
  `AddControllers()` registers authorization, so it has the same effect; `AddOpenApi()` does not.
- Without authorization, the endpoint builds lazily, and then **every request to every endpoint
  is a 500**, not just requests to the bad one. `GET /ok` (a plain string endpoint) and
  `/openapi/v1.json` both return the classifier's `NotSupportedException`, even when `/ok` is the
  first request the host ever sees. The stack shows why: `RouteEndpointDataSource.get_Endpoints`
  builds every Minimal API endpoint, called from `CompositeEndpointDataSource`, which merges all
  sources into one route table. **MVC routes go down with it**: `GET /mvc/ok` returns 500 beside
  the bad Minimal API endpoint. Same on reflection and RDG, and inside a `MapGroup`.
- **Endpoint-construction failure is not specific to unions.** On the reflection path, `QOa`'s
  non-union control (a GET whose record parameter is inferred as a body) takes the table down
  the same way. With RDG enabled on GA, that control leaves `/ok` working (200), while the
  unclassifiable-union endpoint still makes `/ok` return 500. This contrast is path-specific;
  [reflection](../probes/results/ga/QOa-run.txt) and [RDG](../probes/results/ga/QOa-rdg-run.txt)
  output are captured separately.

The reverse is contained. The same union on an **MVC action** fails only that action (500 on its
POST), because MVC resolves a body's JSON contract only when the action runs. A union that is
ambiguous only at *read* time (no classifier, so no contract-time refusal) poisons nothing: 400
on its own endpoint, 200 everywhere else.

## Validation reaches union cases: Minimal APIs from RC 2, MVC on GA

**GA (`11.0.100` / ASP.NET Core `11.0.0`, `QVal`, 2026-11-11): MVC is fixed.**
`POST /mvc/union` with the invalid admin payload returns **400** with
`errors.Value.Role`, as does the canary's `/mvc/admin` with `errors.Role`. The handler
does not run. This is the behavior tracked by #69834 and its #69929 backport.
Minimal API invalid record and class cases still return 400 with `Value.Role` or
`Value.Age`, and the wrapper reports `User.Value.Role`. A missing `[Required]` union
property still returns **200**: the property is a struct, so `[Required]` cannot
detect its null-valued default. [GA output](../probes/results/ga/QVal-run.txt).

dotnet/aspnetcore#68268 was closed as fixed for RC 2 by PR #68846 (*Support validation for C#
union cases*). **Re-run on RC 2 (`QVal`, 2026-10-14):**

- Minimal API, `AddValidation()`: a union of records and a union of classes, bad admin or bad
  customer, now return **400**, with the errors keyed under the union's `Value`
  (`errors.Value.Role`, `errors.Value.Age`). A class holding the union as a property reports
  `errors.User.Value.Role`.
- Still **200**: a class whose `[Required]` union property is missing from the payload. A union is
  a struct, so `[Required]` on it is always satisfied.
- **MVC is not fixed.** The `[ApiController]` action with the union body still returns 200 with
  `ModelState.IsValid == true`, while the canary record body returns 400. Asked on the umbrella,
  [dotnet/aspnetcore#64599](https://github.com/dotnet/aspnetcore/issues/64599#issuecomment-6160610105).
  A maintainer replied the same day that a fix is in progress, [PR #69834](https://github.com/dotnet/aspnetcore/pull/69834)
  (*Validate active union cases in MVC*), with a net11 backport undecided
  ([comment](https://github.com/dotnet/aspnetcore/issues/64599#issuecomment-6171437285)).
- **RC 3 (`11.0.100-rc.3.26522.148`, `QVal`, 2026-10-26): still not fixed.** `/mvc/union` returns 200 with
  `ModelState.IsValid == true`; the canary still returns 400. #69834 merged to `main` on 2026-10-19 and its
  backport to `release/11.0` ([PR #69929](https://github.com/dotnet/aspnetcore/pull/69929)) merged the same day,
  so the fix is not in the RC 3 shared framework (`Microsoft.AspNetCore.App 11.0.0-rc.3.26522.148`).
  The GA result above supersedes this limitation.

What follows is the RC 1 behaviour, kept because it is what an RC 1 application does. On RC 1, with `builder.Services.AddValidation()` (the
generator ships with the SDK; a `Microsoft.Extensions.Validation` package reference is redundant
and draws `NU1510`), the canaries fail correctly: a record with `[MaxLength(10)]` on a constructor
parameter and a class with it on a property both return 400 with `errors.Role`. Against that
baseline:

- The same types used as union cases return **200**, for a union of records and a union of
  classes alike.
- So does a class whose `[Required] public UserCls User { get; set; }` is missing from the
  payload. A union is a struct, so `[Required]` on it is always satisfied.
- The generated `ValidatableInfoResolver` lists some union types, but case types reachable only
  through a union are not in it at all.
- `Validator.TryValidateObject(u.Value, …)` in the handler does see property attributes on class
  cases.
- MVC is no different: an `[ApiController]` action with the union body returns 200 with
  `ModelState.IsValid == true`, while the canary record body returns 400.

On GA, both Minimal API validation (`AddValidation()`) and MVC (`[ApiController]`) validate
the active case. Keep invariants in the case types' constructors where appropriate, and guard
the null-valued default explicitly: `[Required]` on a union property does not catch it.
On RC 1, validate `Value` explicitly; on RC 2 and RC 3, MVC still needs that workaround.

## The article's design rule, sharpened

The article says: choose a union when you must preserve an established discriminator-free
contract, or when the cases cannot derive from one base class; otherwise a closed hierarchy. That
holds, with one precondition the article leaves out: a discriminator-free union contract works only
if the reader can tell the cases apart from the payload alone. That means one of:

- every case is a **distinct JSON value kind under the host's options**;
- the cases are objects whose property sets the structural classifier accepts (no payload-less
  case beside a case without required members);
- a custom classifier decides.

Under ASP.NET Core's defaults, `int` and `string` fail the first test, and a state union with
payload-less cases fails the second.

**Not probed:** Blazor, and a trimmed `PublishAot` build. SignalR was checked at the level of its
payload options, not with a hub round-trip.

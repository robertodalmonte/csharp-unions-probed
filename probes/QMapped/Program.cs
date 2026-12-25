// A service returns a union, a Minimal API maps each case to a status code: what goes on the wire and what
// the OpenAPI document says, for each way of declaring the handler's return type (page 05).
// Fail by design: SEVEN_RESULTS (CS0305), NO_RETURN_TYPE (TypedResults arms with no declared return type).
// With the Request Delegate Generator the default build fails too (CS0019 on GiftHttp), and so does the
// control STRUCT_CONTROL, a plain struct. WITH_OPERATOR, AS_IRESULT and NULLABLE_RESULT build with it.
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;

var b = WebApplication.CreateBuilder(args);
b.WebHost.UseUrls("http://127.0.0.1:5595");
b.Logging.ClearProviders();
b.Services.AddOpenApi();
await using var app = b.Build();
app.MapOpenApi();

// Every arm is an IResult.
app.MapGet("/iresult/{kind}", (string kind) => Make(kind) switch
{
    GiftAdded g => Results.Created($"/gifts/{g.Id}", g),
    ListNotFound e => Results.NotFound(e),
    PriceTooHigh e => Results.Problem(statusCode: 422, detail: $"max {e.Max}"),
    AlreadyOnList e => Results.Conflict(e),
});

// The same handler, with the responses declared by hand.
app.MapGet("/produces/{kind}", (string kind) => Make(kind) switch
{
    GiftAdded g => Results.Created($"/gifts/{g.Id}", g),
    ListNotFound e => Results.NotFound(e),
    PriceTooHigh e => Results.Problem(statusCode: 422, detail: $"max {e.Max}"),
    AlreadyOnList e => Results.Conflict(e),
}).Produces<GiftAdded>(201).Produces<ListNotFound>(404).ProducesProblem(422).Produces<AlreadyOnList>(409);

// The return type is declared, the arms are TypedResults.
app.MapGet("/results/{kind}", Results<Created<GiftAdded>, NotFound<ListNotFound>, UnprocessableEntity<PriceTooHigh>, Conflict<AlreadyOnList>> (string kind) => Make(kind) switch
{
    GiftAdded g => TypedResults.Created($"/gifts/{g.Id}", g),
    ListNotFound e => TypedResults.NotFound(e),
    PriceTooHigh e => TypedResults.UnprocessableEntity(e),
    AlreadyOnList e => TypedResults.Conflict(e),
});

// The same, with problem details for two of the cases.
app.MapGet("/problem/{kind}", Results<Created<GiftAdded>, NotFound<ListNotFound>, ProblemHttpResult> (string kind) => Make(kind) switch
{
    GiftAdded g => TypedResults.Created($"/gifts/{g.Id}", g),
    ListNotFound e => TypedResults.NotFound(e),
    PriceTooHigh e => TypedResults.Problem(statusCode: 422, detail: $"max {e.Max}"),
    AlreadyOnList => TypedResults.Problem(statusCode: 409),
});

// A union of typed results, returned as it is.
app.MapGet("/bare/{kind}", BareHttp (string kind) => Make(kind) switch
{
    GiftAdded g => TypedResults.Created($"/gifts/{g.Id}", g),
    ListNotFound e => TypedResults.NotFound(e),
    PriceTooHigh e => TypedResults.UnprocessableEntity(e),
    AlreadyOnList e => TypedResults.Conflict(e),
});

// A union of typed results that is itself an IResult and an IEndpointMetadataProvider. Seven cases.
#if AS_IRESULT
app.MapGet("/union/{kind}", IResult (string kind) => MakeHttp(kind));
#elif NULLABLE_RESULT
app.MapGet("/union/{kind}", GiftHttp? (string kind) => MakeHttp(kind));
#elif STRUCT_CONTROL
app.MapGet("/union/{kind}", PlainResult (string kind) => new PlainResult());
#else
app.MapGet("/union/{kind}", GiftHttp (string kind) => MakeHttp(kind));
#endif

#if SEVEN_RESULTS
app.MapGet("/seven", Results<Ok, NotFound, Conflict, UnprocessableEntity, BadRequest, NoContent, UnauthorizedHttpResult> () => TypedResults.Ok());
#endif
#if NO_RETURN_TYPE
app.MapGet("/inferred/{kind}", (string kind) => Make(kind) switch
{
    GiftAdded g => TypedResults.Created($"/gifts/{g.Id}", g),
    ListNotFound e => TypedResults.NotFound(e),
    PriceTooHigh e => TypedResults.UnprocessableEntity(e),
    AlreadyOnList e => TypedResults.Conflict(e),
});
#endif

await app.StartAsync();
Console.WriteLine($"runtime {Environment.Version}");
using var h = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5595") };
string[] four = ["added", "nolist", "price", "dup", "default"];
(string Route, string[] Kinds)[] routes =
[
    ("iresult", four), ("produces", four), ("results", four), ("problem", four), ("bare", four),
    ("union", ["added", "same", "queued", "invalid", "nolist", "price", "dup", "default"]),
];
foreach (var (route, kinds) in routes)
    foreach (var kind in kinds)
    {
        var r = await h.GetAsync($"/{route}/{kind}");
        Console.WriteLine($"GET {$"/{route}/{kind}",-18} -> {(int)r.StatusCode} {(await r.Content.ReadAsStringAsync()).ReplaceLineEndings(" ")}".TrimEnd());
    }

var doc = JsonNode.Parse(await h.GetStringAsync("/openapi/v1.json"))!;
foreach (var (route, _) in routes)
{
    Console.WriteLine($"OpenAPI /{route}");
    foreach (var (status, response) in doc["paths"]![$"/{route}/{{kind}}"]!["get"]!["responses"]!.AsObject())
    {
        var content = response!["content"]?.AsObject().First();
        Console.WriteLine($"  {status} {(content is { } c ? $"{c.Key} {c.Value!["schema"]!.ToJsonString()}" : "no content, no schema")}");
    }
}
await app.StopAsync();

static AddGiftResult Make(string kind) => kind switch
{
    "added" => new GiftAdded(7),
    "nolist" => new ListNotFound("L1"),
    "price" => new PriceTooHigh(50m),
    "dup" => new AlreadyOnList("Lego"),
    _ => default,
};

#if !STRUCT_CONTROL
static GiftHttp MakeHttp(string kind) => kind switch
{
    "added" => TypedResults.Created("/gifts/7", new GiftAdded(7)),
    "same" => TypedResults.Ok(new GiftAdded(7)),
    "queued" => TypedResults.Accepted("/queue/1", new Queued(1)),
    "invalid" => TypedResults.BadRequest(new Invalid("MinimumAge")),
    "nolist" => TypedResults.NotFound(new ListNotFound("L1")),
    "price" => TypedResults.UnprocessableEntity(new PriceTooHigh(50m)),
    "dup" => TypedResults.Conflict(new AlreadyOnList("Lego")),
    _ => default,
};
#endif

public sealed record GiftAdded(int Id);
public sealed record ListNotFound(string ListId);
public sealed record PriceTooHigh(decimal Max);
public sealed record AlreadyOnList(string Name);
public sealed record Queued(int Position);
public sealed record Invalid(string Field);
public union AddGiftResult(GiftAdded, ListNotFound, PriceTooHigh, AlreadyOnList);

public union BareHttp(Created<GiftAdded>, NotFound<ListNotFound>, UnprocessableEntity<PriceTooHigh>, Conflict<AlreadyOnList>);

public union GiftHttp(Created<GiftAdded>, Ok<GiftAdded>, Accepted<Queued>, BadRequest<Invalid>, NotFound<ListNotFound>,
    UnprocessableEntity<PriceTooHigh>, Conflict<AlreadyOnList>) : IResult, IEndpointMetadataProvider
{
    public Task ExecuteAsync(HttpContext context) => ((IResult)Value!).ExecuteAsync(context);

    public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder)
    {
        Add<Created<GiftAdded>>(method, builder);
        Add<Ok<GiftAdded>>(method, builder);
        Add<Accepted<Queued>>(method, builder);
        Add<BadRequest<Invalid>>(method, builder);
        Add<NotFound<ListNotFound>>(method, builder);
        Add<UnprocessableEntity<PriceTooHigh>>(method, builder);
        Add<Conflict<AlreadyOnList>>(method, builder);
    }

    static void Add<T>(MethodInfo method, EndpointBuilder builder) where T : IEndpointMetadataProvider => T.PopulateMetadata(method, builder);

#if WITH_OPERATOR
    // Only so that the generated `result == null` compiles.
    public static bool operator ==(GiftHttp left, object? right) => Equals(left.Value, right);
    public static bool operator !=(GiftHttp left, object? right) => !Equals(left.Value, right);
    public override bool Equals(object? obj) => obj is GiftHttp other ? Equals(Value, other.Value) : Equals(Value, obj);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
#endif
}

#if STRUCT_CONTROL
public struct PlainResult : IResult
{
    public Task ExecuteAsync(HttpContext context) => TypedResults.NotFound().ExecuteAsync(context);
}
#endif

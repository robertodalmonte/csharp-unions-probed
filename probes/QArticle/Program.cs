// The QCsharp15 harness, pointed at a published article on C# 15 union types (page 12): every case
// is a complete C# source string, compiled in-process by the SDK's own Roslyn at the DEFAULT
// language version. A case that compiles is emitted, loaded and its P.Run() invoked with
// Console.Out captured; a case that does not compile prints its diagnostics with the offending
// source line. The code under test is the article's own, completed only where the article leaves a
// type out; each case names the claim it checks.
//
//   dotnet run --no-build               all cases
//   dotnet run --no-build -- N          only ids starting with "N"
//   dotnet run --no-build -- Q01        one case
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;   // the article prints 10.0 and 7.5
var filter = args.FirstOrDefault();
var defaultVersion = LanguageVersion.Default.MapSpecifiedToEffectiveVersion();
Console.WriteLine($"Microsoft.CodeAnalysis {typeof(Compilation).Assembly.GetName().Version}; LanguageVersion.Default = {defaultVersion}; runtime {Environment.Version}");
Console.WriteLine();

var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
    .Split(Path.PathSeparator).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();

IEnumerable<Case> all = [.. Cases.Language, .. Cases.Closed, .. Cases.Json, .. Cases.Custom, .. Cases.Ef];
foreach (var c in all.Where(c => filter is null || c.Id.StartsWith(filter, StringComparison.Ordinal)))
{
    Console.WriteLine($"=== {c.Id}  {c.Claim}");
    var tree = CSharpSyntaxTree.ParseText(c.Source, new CSharpParseOptions(LanguageVersion.Default));
    var comp = CSharpCompilation.Create("P_" + c.Id, [tree], refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
            optimizationLevel: OptimizationLevel.Release,
            // Microsoft.Data.Sqlite references System.Data.Common 10.0.0.0; the unification notice is noise here
            specificDiagnosticOptions: [new("CS1701", ReportDiagnostic.Suppress), new("CS1702", ReportDiagnostic.Suppress)]));
    var diags = comp.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ToList();
    foreach (var d in diags)
    {
        var line = d.Location.GetLineSpan().StartLinePosition.Line;
        var text = tree.GetText().Lines[line].ToString().Trim();
        Console.WriteLine($"  {(d.Severity == DiagnosticSeverity.Error ? "error" : "warning")} {d.Id}: {d.GetMessage()}   <<  {text}");
    }
    if (diags.Any(d => d.Severity == DiagnosticSeverity.Error)) { Console.WriteLine(); continue; }
    if (diags.Count == 0) Console.WriteLine("  no warnings, no errors");

    using var ms = new MemoryStream();
    var emit = comp.Emit(ms);
    if (!emit.Success)
    {
        foreach (var d in emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)) Console.WriteLine($"  emit error {d.Id}: {d.GetMessage()}");
        Console.WriteLine();
        continue;
    }
    ms.Position = 0;
    var alc = new AssemblyLoadContext(c.Id);   // not collectible: EF Core builds models over these types
    var asm = alc.LoadFromStream(ms);
    var run = asm.GetType("P")?.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
    if (run is null) { Console.WriteLine("  compiles; no P.Run()"); Console.WriteLine(); continue; }
    var original = Console.Out;
    var sw = new StringWriter();
    Console.SetOut(sw);
    string? thrown = null;
    try { run.Invoke(null, null); }
    catch (TargetInvocationException e) { thrown = $"{e.InnerException!.GetType().Name}: {e.InnerException.Message}"; }
    finally { Console.SetOut(original); }
    Console.WriteLine("  runs:");
    foreach (var l in sw.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n').Where(l => l.Length > 0)) Console.WriteLine($"    {l}");
    if (thrown is not null) Console.WriteLine($"    THREW {thrown}");
    Console.WriteLine();
}

public sealed record Case(string Id, string Claim, string Source);

public static partial class Cases
{
    const string Hdr = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Runtime.CompilerServices;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.Data.Sqlite;
        using Microsoft.EntityFrameworkCore;
        using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

        """;

    // the article's payment types, verbatim
    const string Pay = """
        public record class CreditCard(string Number, string Holder, DateOnly Expiry);
        public record class PayPal(string Email);
        public record class BankTransfer(string Iban, string Bic);
        public union PaymentMethod(CreditCard, PayPal, BankTransfer);
        public union OrderReference(int, string);

        """;

    // the article's shipment hierarchy, verbatim
    const string Ship = """
        public closed record class ShipmentStatus;
        public record class Pending(DateTime CreatedAt) : ShipmentStatus;
        public record class Dispatched(string Carrier) : ShipmentStatus;
        public record class InTransit(string Carrier, string TrackingNumber) : ShipmentStatus;
        public record class Delivered(DateTime DeliveredAt) : ShipmentStatus;
        public record class Cancelled(string Reason) : ShipmentStatus;

        """;

    // body goes inside static void Run(); types are top-level declarations; members sit beside Run in class P
    public static string Wrap(string body, string types = "", string members = "") =>
        Hdr + types + "\npublic static class P\n{\n" + members + "\npublic static void Run()\n{\n" + body + "\n}\n}\n";
}

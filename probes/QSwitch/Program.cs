// A switch STATEMENT over a union and over a closed hierarchy (page 03).
// The default build compiles. EXPRESSION_MISSING is the control and builds with CS8509.
// These four fail by design with CS0161: ALL_CASES_NO_NULL MISSING_CASE MISSING_CASE_WITH_NULL CLOSED_NO_NULL
Console.WriteLine($"runtime {Environment.Version}");

Gift[] gifts = [new Book("b"), new Album("a", "x"), new Clothes("c"), default];
foreach (var g in gifts)
    Console.WriteLine($"{g.Value?.GetType().Name ?? "null",-8} void, Clothes missing: {T.Void(g),-14} returning, every case and null: {T.WithNull(g),-9} returning, Clothes missing, default: {T.WithDefault(g)}");

foreach (var s in new Shape?[] { new Circle(), new Square(), null })
    Console.WriteLine($"{s?.GetType().Name ?? "null",-8} closed class, every case and null: {T.Closed(s),-9} void, Square missing: {T.ClosedVoid(s)}");

#if EXPRESSION_MISSING
try { Console.WriteLine(T.Expression(new Clothes("c"))); }
catch (Exception e) { Console.WriteLine($"Clothes  switch expression, Clothes missing: {e.GetType().Name}"); }
#endif

static class T
{
    // Clothes and null are both missing. No diagnostic.
    public static string Void(Gift g)
    {
        var printed = "(nothing ran)";
        switch (g)
        {
            case Book: printed = "Book"; break;
            case Album: printed = "Album"; break;
        }
        return printed;
    }

    public static string WithNull(Gift g)
    {
        switch (g)
        {
            case Book: return "Book";
            case Album: return "Album";
            case Clothes: return "Clothes";
            case null: return "null arm";
        }
    }

    // Clothes is missing. The default arm satisfies the compiler and hides it.
    public static string WithDefault(Gift g)
    {
        switch (g)
        {
            case Book: return "Book";
            case Album: return "Album";
            default: return "default arm";
        }
    }

    // Square and null are both missing. No diagnostic.
    public static string ClosedVoid(Shape? s)
    {
        var printed = "(nothing ran)";
        switch (s)
        {
            case Circle: printed = "Circle"; break;
        }
        return printed;
    }

    public static string Closed(Shape? s)
    {
        switch (s)
        {
            case Circle: return "Circle";
            case Square: return "Square";
            case null: return "null arm";
        }
    }

#if ALL_CASES_NO_NULL
    public static string AllCasesNoNull(Gift g)
    {
        switch (g)
        {
            case Book: return "Book";
            case Album: return "Album";
            case Clothes: return "Clothes";
        }
    }
#endif
#if MISSING_CASE
    public static string MissingCase(Gift g)
    {
        switch (g)
        {
            case Book: return "Book";
            case Album: return "Album";
        }
    }
#endif
#if MISSING_CASE_WITH_NULL
    public static string MissingCaseWithNull(Gift g)
    {
        switch (g)
        {
            case Book: return "Book";
            case Album: return "Album";
            case null: return "null arm";
        }
    }
#endif
#if CLOSED_NO_NULL
    // The parameter is not nullable, and null is still required.
    public static string ClosedNoNull(Shape s)
    {
        switch (s)
        {
            case Circle: return "Circle";
            case Square: return "Square";
        }
    }
#endif
#if EXPRESSION_MISSING
    public static string Expression(Gift g) => g switch { Book => "Book", Album => "Album" };
#endif
}

public record Book(string Name);
public record Album(string Name, string Artist);
public record Clothes(string Name);
public union Gift(Book, Album, Clothes);

public closed class Shape;
public sealed class Circle : Shape;
public sealed class Square : Shape;

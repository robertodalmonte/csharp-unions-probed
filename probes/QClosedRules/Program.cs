// Build once per symbol: dotnet build -p:DefineConstants=SEALED | STATIC | ABSTRACT | TPARAM | TPARAM_OK
// Expected on GA 11.0.100 (2026-11-23): SEALED, STATIC = CS9381; ABSTRACT = CS9384; TPARAM = CS9383; TPARAM_OK and no symbol = clean.
System.Console.WriteLine("ok");
public closed class A1;
#if SEALED
public closed sealed class A2;
#endif
#if STATIC
public closed static class A3;
#endif
#if ABSTRACT
public closed abstract class A4;
#endif
#if TPARAM
public closed class Tree<T>;
public class Constant<U> : Tree<int>;
#endif
#if TPARAM_OK
public closed class Tree2<T>;
public class Constant2<U> : Tree2<U>;
#endif

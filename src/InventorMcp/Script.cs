using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using static InventorMcp.Com;

namespace InventorMcp;

/// <summary>Compiles and runs a C# snippet against the live Inventor API (late-bound, cm and radians).</summary>
public static class Script
{
    const string Prefix = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using static System.Math;

        public static class __Script
        {
            static double mm(double v) => v / 10.0;
            static double deg(double v) => v * PI / 180.0;
            static List<dynamic> items(object coll)
            {
                dynamic c = coll;
                var list = new List<dynamic>();
                int n = (int)c.Count;
                for (int i = 1; i <= n; i++) list.Add(Item(c, i));
                return list;
            }
            static dynamic Item(dynamic coll, object key)
            {
                try { return coll.Item(key); }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return coll[key]; }
            }

            public static object __Run(dynamic app, dynamic doc, dynamic cd, dynamic tg, dynamic to,
                                       IReadOnlyDictionary<string, int> K, IReadOnlyDictionary<string, object> refs,
                                       Func<string, object> resolve, Action<object> print)
            {
        #line 1 "script"

        """;
    const string Suffix = """

        #line default
                return null;
            }
        }
        """;

    static readonly CSharpCompilationOptions Options = new(OutputKind.DynamicallyLinkedLibrary,
        optimizationLevel: OptimizationLevel.Debug, nullableContextOptions: NullableContextOptions.Disable);

    /// <summary>Compile a snippet; throws InventorError with line-numbered messages if it does not compile.</summary>
    public static (MemoryStream Pe, MemoryStream Pdb) Compile(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new InventorError("code is empty");
        var tree = CSharpSyntaxTree.ParseText(Prefix + code + Suffix, path: "wrapper.cs", encoding: Encoding.UTF8);
        var compilation = CSharpCompilation.Create($"script{Guid.NewGuid():N}", [tree],
            Basic.Reference.Assemblies.Net80.References.All, Options);
        var pe = new MemoryStream();
        var pdb = new MemoryStream();
        var emitted = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        if (!emitted.Success)
        {
            var errors = emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(10).Select(d =>
            {
                var line = d.Location.GetMappedLineSpan();
                var where = line.Path == "script" ? $"line {line.StartLinePosition.Line + 1}" : "wrapper";
                return $"{where}: {d.GetMessage()}";
            });
            throw new InventorError("The script did not compile:\n" + string.Join("\n", errors));
        }
        pe.Position = 0;
        pdb.Position = 0;
        return (pe, pdb);
    }

    public static Obj Run(Session s, string code, bool readOnly)
    {
        var (pe, pdb) = Compile(code);
        using var peStream = pe;
        using var pdbStream = pdb;
        var source = code.Split('\n');
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            var method = context.LoadFromStream(pe, pdb).GetType("__Script")!.GetMethod("__Run")!;
            var printed = new StringBuilder();
            var app = s.App!;
            var doc = (object?)app.ActiveDocument;
            var cd = doc is null ? null : Try(() => (object?)((dynamic)doc).ComponentDefinition);
            Func<string, object> resolve = r => Ops.Resolve(s, r).Obj;
            Action<object> print = o => printed.AppendLine(o?.ToString());
            object?[] args = [app, doc, cd, (object)app.TransientGeometry, (object)app.TransientObjects, s.K.All,
                              s.Refs.Objects(), resolve, print];

            object? result;
            try
            {
                result = readOnly ? method.Invoke(null, args)
                    : Ops.InTransaction(s, "script", () => method.Invoke(null, args));
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                var inner = e.InnerException;
                var what = inner is InventorError ? inner.Message : Failed(inner) ? Errors.Describe(inner) : $"{inner.GetType().Name}: {inner.Message}";
                var frame = new System.Diagnostics.StackTrace(inner, true).GetFrames()
                    .FirstOrDefault(f => f.GetFileName() == "script");
                var at = frame is null ? "" : $"\nat line {frame.GetFileLineNumber()}: {source.ElementAtOrDefault(frame.GetFileLineNumber() - 1)?.Trim()}";
                var output = printed.Length > 0 ? $"\nprinted before the error:\n{Tail(printed.ToString(), 2000)}" : "";
                throw new InventorError($"Script failed{(readOnly ? "" : " and its changes were rolled back")}.\n{what}{at}{output}");
            }
            var outp = new Obj { ["ok"] = true, ["result"] = Jsonable(result), ["printed"] = Head(printed.ToString().TrimEnd(), 12000) };
            if (!readOnly)
            {
                s.Refs.GeometryChanged();
                TryDo(() => ((dynamic)app.ActiveDocument).Update());
                outp["note"] = "Ran as one undo step. Face/edge refs issued before this call are stale.";
            }
            return outp;
        }
        finally { context.Unload(); }
    }

    static string Head(string text, int max) => text.Length <= max ? text : text[..max] + "\n... (truncated)";
    static string Tail(string text, int max) => text.Length <= max ? text : text[^max..];

    /// <summary>Turn whatever a script returned into something JSON can carry.</summary>
    public static object? Jsonable(object? value, int depth = 0)
    {
        switch (value)
        {
            case null or bool or string: return value;
            case double or float or decimal or int or long or short or byte or uint or ulong: return value;
            case Enum e: return e.ToString();
        }
        if (depth > 6) return value.ToString();
        if (value is System.Collections.IDictionary dict)
            return dict.Keys.Cast<object>().Take(500).ToDictionary(k => k.ToString()!, k => Jsonable(dict[k], depth + 1));
        if (value is System.Collections.IEnumerable seq)
            return seq.Cast<object?>().Take(500).Select(v => Jsonable(v, depth + 1)).ToList();
        if (value.GetType().Namespace is null && value.GetType().Name.Contains("AnonymousType"))
            return value.GetType().GetProperties().ToDictionary(p => p.Name, p => Jsonable(p.GetValue(value), depth + 1));
        if (Has(value, "X") && Has(value, "Y") && Has(value, "Z")) { var p = Xyz(value); return new[] { p.X, p.Y, p.Z }; }
        foreach (var member in new[] { "Name", "DisplayName" })
            if (Try(() => Get(value, member)) is string name) return $"<Inventor object '{name}'>";
        var text = value.ToString() ?? "";
        return text.Length > 200 ? text[..200] : text;
    }
}

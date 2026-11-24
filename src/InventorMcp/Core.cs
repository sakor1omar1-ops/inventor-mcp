global using Obj = System.Collections.Generic.Dictionary<string, object?>;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace InventorMcp;

/// <summary>A failure worth showing to the model verbatim: what happened and what to do next.</summary>
public sealed class InventorError(string message) : Exception(message);

/// <summary>3D vector in Inventor's internal unit (cm).</summary>
public readonly record struct V3(double X, double Y, double Z)
{
    public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Dot(V3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public V3 Cross(V3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    public double this[int i] => i == 0 ? X : i == 1 ? Y : Z;

    public V3 Unit()
    {
        var n = Length;
        if (n < 1e-12) throw new InventorError("a direction vector has zero length");
        return this * (1.0 / n);
    }

    public static readonly V3 AxisX = new(1, 0, 0), AxisY = new(0, 1, 0), AxisZ = new(0, 0, 1);
}

/// <summary>Helpers for late-bound COM (dynamic). Inventor collections are 1-based.</summary>
public static class Com
{
    /// <summary>COM failures as .NET surfaces them: E_INVALIDARG arrives as ArgumentException, E_NOTIMPL as NotImplementedException.</summary>
    public static bool Failed(Exception e) =>
        e is COMException or ArgumentException or NotImplementedException or InvalidCastException
          or RuntimeBinderException or NullReferenceException;

    public static object Item(object coll, object key)
    {
        dynamic c = coll, k = key;   // dynamic key: bind on its runtime type (int index or string name)
        try { return c.Item(k); }
        catch (RuntimeBinderException) { return c[k]; }
    }

    public static int Count(object coll) => (int)((dynamic)coll).Count;

    public static IEnumerable<object> Items(object coll)
    {
        int n = Count(coll);
        for (int i = 1; i <= n; i++) yield return Item(coll, i);
    }

    public static List<object> First(object coll, int limit)
    {
        var list = new List<object>();
        int n = Math.Min(Count(coll), limit);
        for (int i = 1; i <= n; i++) list.Add(Item(coll, i));
        return list;
    }

    public static T? Try<T>(Func<T> get)
    {
        try { return get(); }
        catch (Exception e) when (Failed(e)) { return default; }
    }

    public static bool TryDo(Action act)
    {
        try { act(); return true; }
        catch (Exception e) when (Failed(e)) { return false; }
    }

    /// <summary>Read a member by name, as late-bound code would (works for COM and plain .NET objects).</summary>
    public static object? Get(object o, string name)
    {
        var binder = Binder.GetMember(CSharpBinderFlags.None, name, typeof(Com),
            [CSharpArgumentInfo.Create(CSharpArgumentInfoFlags.None, null)]);
        var site = CallSite<Func<CallSite, object, object?>>.Create(binder);
        return site.Target(site, o);
    }

    public static bool Has(object o, string name)
    {
        try { Get(o, name); return true; }
        catch (Exception e) when (Failed(e)) { return false; }
    }

    public static V3 Xyz(object p)
    {
        dynamic d = p;
        return new V3((double)d.X, (double)d.Y, (double)d.Z);
    }

    public static string BaseName(string? path) =>
        string.IsNullOrEmpty(path) ? "" : path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}

public static class Errors
{
    static readonly Dictionary<uint, string> Hints = new()
    {
        [0x80004005] = "E_FAIL, Inventor's generic 'could not build this'. Usual causes: profile not closed, extent reaches " +
                       "no material, entity from the wrong context, value in mm instead of cm.",
        [0x80070057] = "E_INVALIDARG. Usual causes: a part entity where an assembly proxy is needed (or the reverse), a wrong " +
                       "enum value, mm passed where the API wants cm, an out-of-range index.",
        [0x8000FFFF] = "E_UNEXPECTED. The object is probably stale (the model changed) or in the wrong state.",
        [0x80020003] = "Member not found on this object. Check the exact name with inventor_api_lookup.",
        [0x80020006] = "Unknown name on this object. Check the exact name with inventor_api_lookup.",
        [0x80020005] = "Type mismatch in an argument.",
        [0x8002000E] = "Wrong number of arguments.",
    };
    static readonly HashSet<uint> Busy = [0x80010001, 0x8001010A];
    public static readonly HashSet<uint> Gone = [0x800706BA, 0x800706BE, 0x80010108, 0x80010012, 0x800401FD];

    public static uint HResult(Exception e) => unchecked((uint)e.HResult);

    public static string Describe(Exception e)
    {
        if (e is RuntimeBinderException)
            return $"{e.Message} [the object has no such member; check the name with inventor_api_lookup]";
        var hr = HResult(e);
        if (Busy.Contains(hr))
            return $"Inventor is busy (0x{hr:X8}): a dialog is open or a command is running. Ask the user to finish or " +
                   "cancel it in Inventor, then retry.";
        if (Gone.Contains(hr))
            return $"Lost the connection to Inventor (0x{hr:X8}); it was closed or restarted. Call inventor_status to reconnect.";
        var text = e.Message.Trim();
        return Hints.TryGetValue(hr, out var hint) ? $"COM error 0x{hr:X8}: {text} [{hint}]" : $"COM error 0x{hr:X8}: {text}";
    }

    public static string Timeout(double seconds) =>
        $"Inventor did not answer within {seconds:0} s. It is usually showing a dialog and waiting for the user; ask them to " +
        "check the Inventor window. The operation may still complete, so call inventor_status before retrying.";
}

/// <summary>Inventor enum constants by name, read from the installed type library.</summary>
public sealed class Constants
{
    public Dictionary<string, Dictionary<string, int>> Enums { get; }
    readonly Dictionary<string, int> flat = new();

    public Constants(Dictionary<string, Dictionary<string, int>> enums)
    {
        Enums = enums;
        foreach (var members in enums.Values)
            foreach (var (name, value) in members)
                flat.TryAdd(name, value);
    }

    public int Count => flat.Count;
    public IReadOnlyDictionary<string, int> All => flat;
    public bool Contains(string name) => flat.ContainsKey(name);

    public int this[string name] => flat.TryGetValue(name, out var v) ? v
        : throw new InventorError($"unknown Inventor constant '{name}'" + Near(name));

    string Near(string name)
    {
        var near = flat.Keys.Where(k => k.Contains(name.TrimStart('k'), StringComparison.OrdinalIgnoreCase)).Take(5).ToList();
        return near.Count > 0 ? $"; did you mean {string.Join(", ", near)}?" : "";
    }

    public string? NameOf(string enumName, int value) =>
        Enums.TryGetValue(enumName, out var members) ? members.FirstOrDefault(kv => kv.Value == value).Key : null;

    public List<string> Search(string text, int limit = 25) =>
        Enums.SelectMany(e => e.Value.Where(kv => kv.Key.Contains(text, StringComparison.OrdinalIgnoreCase)
                                                  || e.Key.Equals(text, StringComparison.OrdinalIgnoreCase))
                                     .Select(kv => $"{e.Key}.{kv.Key} = {kv.Value}"))
             .Take(limit).ToList();

    /// <summary>Used only when the type library cannot be read; the live library is the source of truth.</summary>
    public static Dictionary<string, Dictionary<string, int>> Fallback() => new()
    {
        ["DocumentTypeEnum"] = new() { ["kUnknownDocumentObject"] = 12289, ["kPartDocumentObject"] = 12290,
            ["kAssemblyDocumentObject"] = 12291, ["kDrawingDocumentObject"] = 12292, ["kPresentationDocumentObject"] = 12293 },
        ["PartFeatureOperationEnum"] = new() { ["kJoinOperation"] = 20481, ["kCutOperation"] = 20482,
            ["kIntersectOperation"] = 20483, ["kSurfaceOperation"] = 20484, ["kNewBodyOperation"] = 20485 },
        ["PartFeatureExtentDirectionEnum"] = new() { ["kPositiveExtentDirection"] = 20993,
            ["kNegativeExtentDirection"] = 20994, ["kSymmetricExtentDirection"] = 20995 },
        ["SurfaceTypeEnum"] = new() { ["kPlaneSurface"] = 5890, ["kCylinderSurface"] = 5891 },
        ["ViewOrientationTypeEnum"] = new() { ["kTopViewOrientation"] = 10754, ["kRightViewOrientation"] = 10755,
            ["kBackViewOrientation"] = 10756, ["kBottomViewOrientation"] = 10757, ["kLeftViewOrientation"] = 10758,
            ["kIsoTopRightViewOrientation"] = 10759, ["kIsoTopLeftViewOrientation"] = 10760, ["kFrontViewOrientation"] = 10764 },
    };
}

/// <summary>A live COM object handed to the model under a short id.</summary>
public sealed record Ref(object Obj, object? Cdef, bool Brep, int Gen);

/// <summary>ids -> COM objects. Face/edge/vertex ids go stale whenever geometry changes.</summary>
public sealed class Refs
{
    const int Limit = 3000;
    readonly Dictionary<string, Ref> items = new();
    readonly LinkedList<string> order = new();
    int n;
    public int Gen { get; private set; }

    public string Put(object obj, object? cdef = null, bool brep = false, string? key = null)
    {
        key ??= $"r{++n}";
        if (items.ContainsKey(key)) order.Remove(key);
        items[key] = new Ref(obj, cdef, brep, Gen);
        order.AddLast(key);
        while (items.Count > Limit) { items.Remove(order.First!.Value); order.RemoveFirst(); }
        return key;
    }

    public Ref? Get(string key) => items.GetValueOrDefault(key);

    public void ClearSelection()
    {
        foreach (var key in items.Keys.Where(k => k.StartsWith("sel")).ToList()) { items.Remove(key); order.Remove(key); }
    }

    public void GeometryChanged() => Gen++;

    public IReadOnlyDictionary<string, object> Objects() => items.ToDictionary(kv => kv.Key, kv => kv.Value.Obj);
}

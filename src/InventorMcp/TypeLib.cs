using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace InventorMcp;

/// <summary>One API member as read from the type library (property get/put already merged).</summary>
public sealed record Member(string Name, bool IsMethod, bool Settable, IReadOnlyList<string> Params, string Returns, string Doc)
{
    public string Signature()
    {
        var doc = string.Join(' ', Doc.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        doc = doc.Length > 0 ? $"  -- {doc[..Math.Min(doc.Length, 160)]}" : "";
        if (IsMethod)
            return $"{Name}({string.Join(", ", Params)})" + (Returns == "void" ? "" : $" -> {Returns}") + doc;
        var index = Params.Count > 0 ? $"({string.Join(", ", Params)})" : "";
        return $"{Name}{index}: {Returns}" + (Settable ? "" : "  [read-only]") + doc;
    }
}

/// <summary>The installed Inventor's API, indexed once per connection.</summary>
public sealed class ApiIndex(Dictionary<string, List<Member>> types, Dictionary<string, Dictionary<string, int>> enums)
{
    readonly Dictionary<string, string> byLower = types.Keys.Concat(enums.Keys)
        .GroupBy(k => k.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
    Dictionary<string, SortedSet<string>>? owners;

    public Obj Lookup(string query, int limit, Constants k)
    {
        query = query.Trim();
        if (query.Length == 0)
            throw new InventorError("query is empty; try a type ('PlanarSketch'), 'Type.Member', an enum or a keyword");
        limit = Math.Clamp(limit, 5, 200);
        var dot = query.IndexOf('.');
        var typePart = dot < 0 ? query : query[..dot];
        var member = dot < 0 ? "" : query[(dot + 1)..].ToLowerInvariant();
        if (byLower.TryGetValue(typePart.ToLowerInvariant(), out var name))
        {
            if (enums.TryGetValue(name, out var constants))
                return new Obj { ["enum"] = name, ["constants"] = constants.Take(limit * 3).ToDictionary(kv => kv.Key, kv => kv.Value) };
            var lines = types[name].Where(m => member.Length == 0 || m.Name.Contains(member, StringComparison.OrdinalIgnoreCase))
                                   .OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => m.Signature()).ToList();
            var outp = new Obj { ["type"] = name, ["members"] = lines.Take(limit).ToList() };
            if (lines.Count > limit) outp["note"] = $"{lines.Count} members; showing {limit}. Narrow with '{name}.<text>'.";
            if (lines.Count == 0) outp["note"] = $"no member of {name} contains '{member}'";
            return outp;
        }
        owners ??= types.SelectMany(t => t.Value.Select(m => (m.Name, Type: t.Key)))
                        .GroupBy(x => x.Name).ToDictionary(g => g.Key, g => new SortedSet<string>(g.Select(x => x.Type), StringComparer.Ordinal));
        var word = query.ToLowerInvariant();
        return new Obj
        {
            ["query"] = query,
            ["types"] = byLower.Where(kv => kv.Key.Contains(word)).Select(kv => kv.Value).Take(limit).ToList(),
            ["members"] = owners.Where(kv => kv.Key.Contains(word, StringComparison.OrdinalIgnoreCase))
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key}: on {string.Join(", ", kv.Value.Take(8))}" + (kv.Value.Count > 8 ? " ..." : ""))
                .Take(limit).ToList(),
            ["constants"] = k.Search(word),
            ["next"] = "Look up one type for full signatures, e.g. inventor_api_lookup('ExtrudeFeatures').",
        };
    }
}

/// <summary>Reads Inventor's type library through IDispatch: enum values and member signatures of the
/// installed version, with no interop DLL and no generated wrappers.</summary>
public static class TypeLib
{
    [ComImport, Guid("00020400-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDispatchInfo
    {
        [PreserveSig] int GetTypeInfoCount(out uint count);
        [PreserveSig] int GetTypeInfo(uint index, uint lcid, out ComTypes.ITypeInfo? info);
    }

    static ComTypes.ITypeLib Library(object app)
    {
        if (((IDispatchInfo)app).GetTypeInfo(0, 0, out var info) != 0 || info is null)
            throw new InventorError("Inventor did not expose its type library");
        info.GetContainingTypeLib(out var lib, out _);
        return lib;
    }

    public static Constants LoadConstants(object app)
    {
        var enums = Constants.Fallback();
        if (!OperatingSystem.IsWindows()) return new Constants(enums);
        try
        {
            var lib = Library(app);
            for (int i = 0; i < lib.GetTypeInfoCount(); i++)
            {
                try
                {
                    lib.GetTypeInfoType(i, out var kind);
                    if (kind != ComTypes.TYPEKIND.TKIND_ENUM) continue;
                    lib.GetTypeInfo(i, out var info);
                    lib.GetDocumentation(i, out var enumName, out _, out _, out _);
                    var members = enums.TryGetValue(enumName, out var known) ? known : enums[enumName] = new();
                    WithAttr(info, attr =>
                    {
                        for (int v = 0; v < attr.cVars; v++)
                        {
                            info.GetVarDesc(v, out var p);
                            try
                            {
                                var desc = Marshal.PtrToStructure<ComTypes.VARDESC>(p);
                                var names = new string[1];
                                info.GetNames(desc.memid, names, 1, out _);
                                members[names[0]] = Convert.ToInt32(Marshal.GetObjectForNativeVariant(desc.desc.lpvarValue));
                            }
                            finally { info.ReleaseVarDesc(p); }
                        }
                    });
                }
                catch (Exception e) when (Com.Failed(e) || e is OverflowException) { } // one odd enum must not lose the rest
            }
        }
        catch (Exception e) when (Com.Failed(e)) { }
        return new Constants(enums);
    }

    public static ApiIndex BuildIndex(object app, Constants k)
    {
        var lib = Library(app);
        var types = new Dictionary<string, List<Member>>();
        for (int i = 0; i < lib.GetTypeInfoCount(); i++)
        {
            try
            {
                lib.GetTypeInfoType(i, out var kind);
                if (kind is not (ComTypes.TYPEKIND.TKIND_DISPATCH or ComTypes.TYPEKIND.TKIND_INTERFACE or ComTypes.TYPEKIND.TKIND_COCLASS))
                    continue;
                lib.GetDocumentation(i, out var name, out _, out _, out _);
                lib.GetTypeInfo(i, out var info);
                if (kind == ComTypes.TYPEKIND.TKIND_COCLASS)
                {
                    info.GetRefTypeOfImplType(0, out var href);
                    info.GetRefTypeInfo(href, out info);
                }
                types.TryAdd(name.TrimStart('_'), Members(info));
            }
            catch (Exception e) when (Com.Failed(e)) { }
        }
        return new ApiIndex(types, k.Enums);
    }

    static void WithAttr(ComTypes.ITypeInfo info, Action<ComTypes.TYPEATTR> use)
    {
        info.GetTypeAttr(out var p);
        try { use(Marshal.PtrToStructure<ComTypes.TYPEATTR>(p)); }
        finally { info.ReleaseTypeAttr(p); }
    }

    static List<Member> Members(ComTypes.ITypeInfo info)
    {
        var merged = new Dictionary<string, (HashSet<ComTypes.INVOKEKIND> Kinds, List<string>? Params, string Returns, string Doc)>();
        WithAttr(info, attr =>
        {
            for (int f = 0; f < attr.cFuncs; f++)
            {
                info.GetFuncDesc(f, out var p);
                try
                {
                    var fd = Marshal.PtrToStructure<ComTypes.FUNCDESC>(p);
                    if ((fd.wFuncFlags & 1) != 0) continue; // restricted: IUnknown / IDispatch plumbing
                    var names = new string[fd.cParams + 1];
                    info.GetNames(fd.memid, names, names.Length, out _);
                    var entry = merged.TryGetValue(names[0], out var e) ? e : (new HashSet<ComTypes.INVOKEKIND>(), null, "void", "");
                    entry.Kinds.Add(fd.invkind);
                    if (fd.invkind is ComTypes.INVOKEKIND.INVOKE_FUNC or ComTypes.INVOKEKIND.INVOKE_PROPERTYGET || entry.Params is null)
                    {
                        var size = Marshal.SizeOf<ComTypes.ELEMDESC>();
                        var parms = new List<string>();
                        for (int a = 0; a < fd.cParams; a++)
                        {
                            var ed = Marshal.PtrToStructure<ComTypes.ELEMDESC>(fd.lprgelemdescParam + a * size);
                            var flags = ed.desc.paramdesc.wParamFlags;
                            var text = $"{names[a + 1] ?? $"arg{a + 1}"}: {TypeText(info, ed.tdesc)}";
                            if (flags.HasFlag(ComTypes.PARAMFLAG.PARAMFLAG_FOUT) && !flags.HasFlag(ComTypes.PARAMFLAG.PARAMFLAG_FIN)) text += " (out)";
                            parms.Add(flags.HasFlag(ComTypes.PARAMFLAG.PARAMFLAG_FOPT) ? $"[{text}]" : text);
                        }
                        entry.Params = parms;
                        entry.Returns = TypeText(info, fd.elemdescFunc.tdesc);
                    }
                    if (entry.Doc.Length == 0)
                    {
                        info.GetDocumentation(fd.memid, out _, out var doc, out _, out _);
                        entry.Doc = doc ?? "";
                    }
                    merged[names[0]] = entry;
                }
                catch (Exception e) when (Com.Failed(e)) { }
                finally { info.ReleaseFuncDesc(p); }
            }
        });
        return merged.Select(kv => new Member(kv.Key, kv.Value.Kinds.Contains(ComTypes.INVOKEKIND.INVOKE_FUNC),
            kv.Value.Kinds.Contains(ComTypes.INVOKEKIND.INVOKE_PROPERTYPUT) || kv.Value.Kinds.Contains(ComTypes.INVOKEKIND.INVOKE_PROPERTYPUTREF),
            kv.Value.Params ?? [], kv.Value.Returns, kv.Value.Doc)).ToList();
    }

    static readonly Dictionary<int, string> Vt = new()
    {
        [2] = "Integer", [3] = "Long", [4] = "Single", [5] = "Double", [8] = "String", [9] = "Object", [11] = "Boolean",
        [12] = "Variant", [13] = "Object", [16] = "Byte", [17] = "Byte", [18] = "Integer", [19] = "Long", [20] = "Long",
        [21] = "Long", [22] = "Long", [23] = "Long", [24] = "void", [25] = "Long",
    };

    static string TypeText(ComTypes.ITypeInfo info, ComTypes.TYPEDESC t)
    {
        switch (t.vt)
        {
            case 26: return TypeText(info, Marshal.PtrToStructure<ComTypes.TYPEDESC>(t.lpValue));          // pointer
            case 27: return TypeText(info, Marshal.PtrToStructure<ComTypes.TYPEDESC>(t.lpValue)) + "[]";   // SAFEARRAY
            case 29:                                                                                     // user-defined
                try
                {
                    info.GetRefTypeInfo(t.lpValue.ToInt32(), out var other);
                    other.GetDocumentation(-1, out var name, out _, out _, out _);
                    return name.TrimStart('_');
                }
                catch (Exception e) when (Com.Failed(e)) { return "Object"; }
            default:
                return (Vt.TryGetValue(t.vt & 0xFFF, out var s) ? s : "Variant") + ((t.vt & 0x2000) != 0 ? "[]" : "");
        }
    }
}

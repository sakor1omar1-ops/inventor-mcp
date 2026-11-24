using System.Text.Json.Serialization;
using static InventorMcp.Com;

namespace InventorMcp;

/// <summary>A closed 2D shape in a face's local frame, in mm.</summary>
public sealed class Shape
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("center")] public double[]? Center { get; set; }
    [JsonPropertyName("diameter")] public double? Diameter { get; set; }
    [JsonPropertyName("width")] public double? Width { get; set; }
    [JsonPropertyName("height")] public double? Height { get; set; }
    [JsonPropertyName("length")] public double? Length { get; set; }
    [JsonPropertyName("angle")] public double? Angle { get; set; }
    [JsonPropertyName("points")] public double[][]? Points { get; set; }
}

/// <summary>obj: usable in the active context (a proxy inside an assembly). Native: the entity in its part.</summary>
public sealed record Resolved(object Obj, object Native, object? Occ, object? Cdef, string Kind);

/// <summary>
/// Every Inventor operation. Each runs on the Session's STA thread.
/// The outside world speaks millimetres and degrees; Inventor's API speaks centimetres and radians.
/// Nothing here looks an Inventor object up by an English display name (origin planes are 'XY 平面' on a
/// zh-CN install); origin features go by index.
/// </summary>
public static partial class Ops
{
    static readonly HashSet<string> OkHealth = ["UpToDate", "OutOfDate", "Suppressed", "BeyondStopNode", "NewlyAdded", "unknown"];
    static readonly Dictionary<string, (string Coll, int Index)> Origin = new(StringComparer.OrdinalIgnoreCase)
    {
        ["YZ"] = ("WorkPlanes", 1), ["XZ"] = ("WorkPlanes", 2), ["XY"] = ("WorkPlanes", 3),
        ["X"] = ("WorkAxes", 1), ["Y"] = ("WorkAxes", 2), ["Z"] = ("WorkAxes", 3), ["ORIGIN"] = ("WorkPoints", 1),
    };
    static readonly Dictionary<string, V3> Axes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["X"] = V3.AxisX, ["Y"] = V3.AxisY, ["Z"] = V3.AxisZ,
    };

    // ------------------------------------------------------------------------- small helpers

    public static double R(double x, int n = 3) => Math.Round(x, n) + 0.0;
    public static double[] Mm(V3 p) => [R(p.X * 10), R(p.Y * 10), R(p.Z * 10)];
    public static double[] Vec(V3 v) => [R(v.X, 5), R(v.Y, 5), R(v.Z, 5)];
    static V3 Project(V3 p, V3 root, V3 n) => p - n * (p - root).Dot(n);

    static string Label(Session s, string enumName, object? value, string strip = "")
    {
        if (value is null) return "unknown";
        var name = s.K.NameOf(enumName, Convert.ToInt32(value));
        if (name is null) return "unknown";
        name = name[1..];
        return strip.Length > 0 && name.EndsWith(strip) ? name[..^strip.Length] : name;
    }

    public static string TypeName(Session s, object obj)
    {
        var type = Try(() => (object?)((dynamic)obj).Type);
        var name = type is null ? null : s.K.NameOf("ObjectTypeEnum", Convert.ToInt32(type));
        if (name is not null) return name.EndsWith("Object") ? name[1..^6] : name[1..];
        var proxy = Has(obj, "NativeObject") && Has(obj, "ContainingOccurrence") ? "Proxy" : "";
        foreach (var (member, kind) in new[] { ("SurfaceType", "Face"), ("GeometryType", "Edge"), ("Grounded", "ComponentOccurrence"),
                                               ("Plane", "WorkPlane"), ("Line", "WorkAxis") })
            if (Has(obj, member)) return kind + proxy;
        if (Has(obj, "Point")) return (Has(obj, "Faces") ? "Vertex" : "WorkPoint") + proxy;
        return "Unknown";
    }

    public static string Health(Session s, object obj) =>
        Label(s, "HealthStatusEnum", Try(() => (object?)((dynamic)obj).HealthStatus), "Health");

    public static string DocKind(Session s, object doc) =>
        Label(s, "DocumentTypeEnum", ((dynamic)doc).DocumentType, "DocumentObject").ToLowerInvariant();

    static Obj DocSummary(Session s, dynamic doc) => new()
    {
        ["name"] = (string)doc.DisplayName,
        ["kind"] = DocKind(s, (object)doc),
        ["path"] = string.IsNullOrEmpty((string)doc.FullFileName) ? null : (string)doc.FullFileName,
        ["unsaved_changes"] = (bool)doc.Dirty,
    };

    /// <summary>Suppress Inventor dialogs for one operation, then restore the user's setting.</summary>
    public static T Silent<T>(Session s, Func<T> body)
    {
        var app = s.App!;
        bool? before = Try(() => (bool?)app.SilentOperation);
        TryDo(() => app.SilentOperation = true);
        try { return body(); }
        finally { if (before is bool b) TryDo(() => app.SilentOperation = b); }
    }

    /// <summary>One undo step in Inventor; rolled back if the body throws.</summary>
    public static T InTransaction<T>(Session s, string name, Func<T> body, object? document = null)
    {
        var app = s.App!;
        dynamic? txn = Try(() =>
        {
            var doc = document ?? (object?)app.ActiveDocument;
            return doc is null ? null : (object?)app.TransactionManager.StartTransaction(doc, $"Claude: {name}");
        });
        T result;
        try { result = Silent(s, body); }
        catch
        {
            if (txn is not null) TryDo(() => txn.Abort());
            throw;
        }
        if (txn is not null) TryDo(() => txn.End());
        return result;
    }

    // ------------------------------------------------------------------------- documents

    public static dynamic ActiveDoc(Session s) =>
        (object?)s.App!.ActiveDocument ?? throw new InventorError(
            "No document is open in Inventor. Ask the user to open one, or create a part with inventor_new_part.");

    public static dynamic EditDoc(Session s) => Try(() => (object?)s.App!.ActiveEditDocument) ?? ActiveDoc(s);

    static dynamic AsmDef(Session s)
    {
        var doc = ActiveDoc(s);
        var kind = DocKind(s, (object)doc);
        if (kind != "assembly")
            throw new InventorError($"The active document '{(string)doc.DisplayName}' is a {kind}, not an assembly. " +
                                    "Ask the user to activate the assembly.");
        return doc.ComponentDefinition;
    }

    public static dynamic FindOccurrence(Session s, string name)
    {
        var asm = AsmDef(s);
        name = name.Trim();
        foreach (dynamic occ in Items((object)asm.Occurrences))
            if ((string)occ.Name == name) return occ;
        var leaves = Try(() => (object?)asm.Occurrences.AllLeafOccurrences);
        if (leaves is not null)
            foreach (dynamic occ in Items(leaves))
                if ((string)occ.Name == name) return occ;
        var names = Items((object)asm.Occurrences).Take(40).Select(o => (string)((dynamic)o).Name).ToList();
        throw new InventorError($"No component named '{name}' in the active assembly. Top-level components: [{string.Join(", ", names)}]");
    }

    /// <summary>null: the document being edited. Otherwise a full path, file name, display name, or (in an
    /// assembly) a component name such as 'Bracket:1'.</summary>
    public static dynamic FindDocument(Session s, string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return EditDoc(s);
        var want = spec.Trim().ToLowerInvariant();
        var docs = Items((object)s.App!.Documents).ToList();
        foreach (dynamic doc in docs)
        {
            var path = ((string?)doc.FullFileName ?? "").ToLowerInvariant();
            var file = BaseName(path);
            if (want == path || want == file || want == Path.GetFileNameWithoutExtension(file) ||
                want == ((string?)doc.DisplayName ?? "").ToLowerInvariant())
                return doc;
        }
        var components = "";
        if (DocKind(s, (object)ActiveDoc(s)) == "assembly")
        {
            try { return FindOccurrence(s, spec).Definition.Document; }
            catch (InventorError e) { components = " " + e.Message[(e.Message.IndexOf(". ") + 2)..]; }
        }
        var names = docs.Take(40).Select(d => (string)((dynamic)d).DisplayName);
        throw new InventorError($"No open document or component matches '{spec}'. Open documents: [{string.Join(", ", names)}].{components}");
    }

    static dynamic PartDef(Session s, dynamic doc)
    {
        var kind = DocKind(s, (object)doc);
        if (kind != "part")
            throw new InventorError($"'{(string)doc.DisplayName}' is a {kind}; this needs a part. In an assembly, point at a part: " +
                                    "use a selected face (sel1), a component plane ('Bracket:1/XY'), or document='Bracket:1'.");
        return doc.ComponentDefinition;
    }

    /// <summary>Refuse read-only parts; warn when the part file is shared by several components.</summary>
    static List<string> CheckEditable(Session s, dynamic cdef)
    {
        var doc = cdef.Document;
        if (Try(() => (bool?)doc.IsModifiable) == false)
            throw new InventorError($"'{(string)doc.DisplayName}' is read-only (library, Content Center or checked-in file), so it " +
                                    "cannot be edited. Tell the user; do not work around it.");
        var warnings = new List<string>();
        TryDo(() =>
        {
            var top = (object?)s.App!.ActiveDocument;
            var path = ((string?)doc.FullFileName ?? "").ToLowerInvariant();
            if (path.Length == 0 || top is null || DocKind(s, top) != "assembly") return;
            object leaves = ((dynamic)top).ComponentDefinition.Occurrences.AllLeafOccurrences;
            if (Count(leaves) > 3000) return;
            var n = Items(leaves).Count(o =>
                ((string?)((dynamic)o).ReferencedDocumentDescriptor.FullDocumentName ?? "").ToLowerInvariant() == path);
            if (n > 1)
                warnings.Add($"{(string)doc.DisplayName} is used by {n} components in this assembly; the change applies to all of them.");
        });
        return warnings;
    }

    static void Refresh(Session s, params object?[] docs)
    {
        var top = (object?)s.App!.ActiveDocument;
        foreach (var doc in docs.Append(top))
            if (doc is not null) TryDo(() => ((dynamic)doc).Update());
        TryDo(() => s.App!.ActiveView.Update());
    }

    /// <summary>Solid volume in cm^3 (0 for a part with no body yet).</summary>
    public static double Volume(dynamic cdef)
    {
        if (Try(() => (int?)Count((object)cdef.SurfaceBodies)) == 0) return 0.0;
        return (double)cdef.MassProperties.Volume;
    }

    static bool SameDef(object? a, object? b)
    {
        if (a is null || b is null) return false;
        static string Key(dynamic d) => (string?)d.Document.FullFileName is { Length: > 0 } p ? p : (string)d.Document.DisplayName;
        return Try(() => Key(a) == Key(b));
    }

    // ------------------------------------------------------------------------- references

    public static object MakeProxy(object occ, object native)
    {
        object proxy;
        ((dynamic)occ).CreateGeometryProxy(native, out proxy);
        return proxy;
    }

    /// <summary>Origin shorthand (XY, XZ, YZ, X, Y, Z, ORIGIN) or a work feature / sketch by its name.</summary>
    static object Named(dynamic cdef, string name)
    {
        if (Origin.TryGetValue(name.Trim(), out var entry))
            return Item((object)Get((object)cdef, entry.Coll)!, entry.Index);
        var seen = new List<string>();
        foreach (var coll in new[] { "WorkPlanes", "WorkAxes", "WorkPoints", "Sketches" })
        {
            var c = Try(() => Get((object)cdef, coll));
            if (c is null) continue;
            foreach (dynamic item in Items(c))
            {
                seen.Add((string)item.Name);
                if ((string)item.Name == name) return item;
            }
        }
        throw new InventorError($"Nothing named '{name}' here. Use XY/XZ/YZ/X/Y/Z/ORIGIN for origin features, a ref from " +
                                $"inventor_selection or inventor_topology, or one of: [{string.Join(", ", seen.Take(40))}]");
    }

    /// <summary>Turn 'sel1', 'r12', 'XY', 'Work Plane3' or 'Bracket:1/XY' into live objects.</summary>
    public static Resolved Resolve(Session s, string reference, string? document = null)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new InventorError("a reference must be a non-empty string such as 'sel1', 'r12', 'XY' or 'Bracket:1/XY'");
        reference = reference.Trim();
        var known = s.Refs.Get(reference);
        if (known is not null)
        {
            if (known.Brep && known.Gen != s.Refs.Gen)
                throw new InventorError($"Reference {reference} is stale because the model changed after it was issued. Use the " +
                                        "face_ref returned by the last modeling call, or call inventor_selection / inventor_topology again.");
            var kind = TypeName(s, known.Obj);
            if (kind.EndsWith("Proxy"))
            {
                dynamic obj = known.Obj;
                object occ = obj.ContainingOccurrence;
                return new Resolved(known.Obj, (object)obj.NativeObject, occ, (object)((dynamic)occ).Definition, kind[..^5]);
            }
            return new Resolved(known.Obj, known.Obj, null, known.Cdef, kind);
        }
        if (reference.Contains('/') && document is null)
        {
            var cut = reference.LastIndexOf('/');
            object occ = FindOccurrence(s, reference[..cut]);
            object cdef = ((dynamic)occ).Definition;
            var native = Named(cdef, reference[(cut + 1)..]);
            return new Resolved(MakeProxy(occ, native), native, occ, cdef, TypeName(s, native));
        }
        object def = FindDocument(s, document).ComponentDefinition;
        var entity = Named(def, reference);
        return new Resolved(entity, entity, null, def, TypeName(s, entity));
    }

    static string Register(Session s, object obj, object? cdef, string? kind = null, string? key = null)
    {
        kind ??= TypeName(s, obj);
        var b = kind.Replace("Proxy", "");
        return s.Refs.Put(obj, cdef, brep: b is "Face" or "Edge" or "Vertex", key: key);
    }

    // ------------------------------------------------------------------------- geometry description

    public static string SurfaceName(Session s, object face) =>
        Label(s, "SurfaceTypeEnum", ((dynamic)face).SurfaceType, "Surface").ToLowerInvariant();

    /// <summary>Outward normal of a planar face, in the coordinates of the context it lives in.</summary>
    public static V3 FaceNormal(object face)
    {
        dynamic f = face;
        try
        {
            var p = Xyz((object)f.PointOnFace);
            double[] point = [p.X, p.Y, p.Z];
            double[] normal = new double[3];
            f.Evaluator.GetNormalAtPoint(ref point, ref normal);
            var n = new V3(normal[0], normal[1], normal[2]);
            if (n.Length > 0.5) return n.Unit();
        }
        catch (Exception e) when (Failed(e) || e is IndexOutOfRangeException) { }
        var g = Xyz((object)f.Geometry.Normal);
        if (Try(() => (bool?)f.IsParamReversed) == true) g = g * -1;
        return g.Unit();
    }

    static (V3 Lo, V3 Hi) Box(object box) => (Xyz((object)((dynamic)box).MinPoint), Xyz((object)((dynamic)box).MaxPoint));

    public sealed record Frame(V3 Origin, V3 X, V3 Y, V3 N);

    /// <summary>Local frame: x = the first of global X, Y, Z not along the normal (or the hint), projected
    /// into the plane; y = the in-plane perpendicular, pointing in a positive global direction.</summary>
    public static Frame PlaneFrame(V3 n, V3 origin, V3? xHint = null)
    {
        n = n.Unit();
        var hint = xHint ?? new[] { V3.AxisX, V3.AxisY, V3.AxisZ }.First(a => Math.Abs(n.Dot(a)) < 0.9);
        var x = hint - n * hint.Dot(n);
        if (x.Length < 1e-9) throw new InventorError("x_axis is perpendicular to the sketch plane; give a direction that lies in it");
        x = x.Unit();
        var y = n.Cross(x);
        var big = Enumerable.Range(0, 3).OrderByDescending(i => Math.Abs(y[i])).First();
        if (y[big] < 0) y = y * -1;
        return new Frame(origin, x, y, n);
    }

    /// <summary>(root, outward normal, centre of the face's bounding box on the plane), in cm.</summary>
    static (V3 Root, V3 N, V3 Centre) FacePlane(object face)
    {
        dynamic f = face;
        var n = FaceNormal(face);
        var root = Xyz((object)f.PointOnFace);
        var (lo, hi) = Box((object)f.Evaluator.RangeBox);
        return (root, n, Project((lo + hi) * 0.5, root, n));
    }

    static Obj FaceExtent(object face, Frame frame)
    {
        dynamic f = face;
        var pts = Items((object)f.Vertices).Select(v => Xyz((object)((dynamic)v).Point)).ToList();
        foreach (dynamic edge in Items((object)f.Edges))
        {
            var circle = Try(() => ((V3, double)?)(Xyz((object)edge.Geometry.Center), (double)edge.Geometry.Radius));
            if (circle is not (var c, var rad)) continue;
            foreach (var axis in new[] { frame.X, frame.Y }) { pts.Add(c + axis * rad); pts.Add(c - axis * rad); }
        }
        if (pts.Count == 0) { var (lo, hi) = Box((object)f.Evaluator.RangeBox); pts = [lo, hi]; }
        var u = pts.Select(p => (p - frame.Origin).Dot(frame.X) * 10).ToList();
        var v = pts.Select(p => (p - frame.Origin).Dot(frame.Y) * 10).ToList();
        return new Obj { ["x"] = new[] { R(u.Min(), 2), R(u.Max(), 2) }, ["y"] = new[] { R(v.Min(), 2), R(v.Max(), 2) } };
    }

    public static Obj FaceInfo(Session s, object face, bool frame = false)
    {
        dynamic f = face;
        var kind = SurfaceName(s, face);
        var outp = new Obj { ["surface"] = kind, ["area_mm2"] = R((double)f.Evaluator.Area * 100, 2) };
        if (kind == "plane")
        {
            var (_, n, centre) = FacePlane(face);
            outp["center_mm"] = Mm(centre);
            outp["normal"] = Vec(n);
            if (frame)
            {
                var fr = PlaneFrame(n, centre);
                outp["frame"] = new Obj { ["origin_mm"] = Mm(centre), ["x_axis"] = Vec(fr.X), ["y_axis"] = Vec(fr.Y),
                                          ["extent_mm"] = FaceExtent(face, fr) };
            }
        }
        else
        {
            outp["point_mm"] = Mm(Xyz((object)f.PointOnFace));
            TryDo(() =>
            {
                dynamic g = f.Geometry;
                if (kind == "cylinder")
                {
                    outp["radius_mm"] = R((double)g.Radius * 10);
                    outp["axis"] = Vec(Xyz((object)g.AxisVector).Unit());
                    outp["axis_point_mm"] = Mm(Xyz((object)g.BasePoint));
                }
                else if (kind == "sphere")
                {
                    outp["radius_mm"] = R((double)g.Radius * 10);
                    outp["center_mm"] = Mm(Xyz((object)g.CenterPoint));
                }
            });
        }
        return outp;
    }

    public static Obj EdgeInfo(Session s, object edge)
    {
        dynamic e = edge;
        var kind = Label(s, "CurveTypeEnum", Try(() => (object?)e.GeometryType), "Curve") switch
        {
            "LineSegment" or "Line" => "line", "Circle" => "circle", "CircularArc" => "arc", var k => k.ToLowerInvariant(),
        };
        var outp = new Obj { ["curve"] = kind };
        var ends = new List<V3>();
        foreach (var member in new[] { "StartVertex", "StopVertex" })
            if (Try(() => Get(edge, member)) is { } vertex) ends.Add(Xyz((object)((dynamic)vertex).Point));
        TryDo(() =>
        {
            dynamic g = e.Geometry;
            if (Has((object)g, "Radius"))
            {
                double rad = (double)g.Radius;
                outp["radius_mm"] = R(rad * 10);
                outp["center_mm"] = Mm(Xyz((object)g.Center));
                if (kind == "unknown") outp["curve"] = kind = ends.Count < 2 || ends[0] == ends[1] ? "circle" : "arc";
                var sweep = kind == "circle" ? 2 * Math.PI : Math.Abs((double)g.SweepAngle);
                outp["length_mm"] = R(rad * sweep * 10, 2);
                if (Try(() => (V3?)Xyz((object)g.Normal)) is V3 axis) outp["axis"] = Vec(axis.Unit());
            }
            else if (ends.Count == 2)
            {
                if (kind == "unknown") outp["curve"] = kind = "line";
                if (kind == "line")
                {
                    outp["length_mm"] = R((ends[1] - ends[0]).Length * 10, 2);
                    outp["direction"] = Vec((ends[1] - ends[0]).Unit());
                }
            }
        });
        if (ends.Count == 2 && kind != "circle")
        {
            outp["start_mm"] = Mm(ends[0]);
            outp["end_mm"] = Mm(ends[1]);
            outp["mid_mm"] = Mm((ends[0] + ends[1]) * 0.5);
        }
        return outp;
    }

    public static Obj OccurrenceInfo(Session s, object occurrence)
    {
        dynamic occ = occurrence;
        var outp = new Obj { ["name"] = (string)occ.Name };
        void Add(string key, Func<object?> get) { var v = Try(get); if (v is not null) outp[key] = v; }
        Add("file", () => BaseName((string)occ.ReferencedDocumentDescriptor.FullDocumentName));
        Add("kind", () => Label(s, "DocumentTypeEnum", (object)occ.DefinitionDocumentType, "DocumentObject").ToLowerInvariant());
        Add("grounded", () => (bool)occ.Grounded);
        Add("visible", () => (bool)occ.Visible);
        Add("suppressed", () => (bool)occ.Suppressed);
        Add("position_mm", () => Mm(Xyz((object)occ.Transformation.Translation)));
        if (Try(() => (bool?)occ.IsiPartMember) == true)
            outp["ipart_member"] = Try(() => (string?)occ.Definition.iPartMember.Row.MemberName) ?? "yes";
        else if (Try(() => (bool?)occ.IsiAssemblyMember) == true)
            outp["iassembly_member"] = Try(() => (string?)occ.Definition.iAssemblyMember.Row.MemberName) ?? "yes";
        return outp;
    }

    /// <summary>What an object is, in millimetres, in the coordinates of the context it was picked in.</summary>
    public static Obj Describe(Session s, object obj, bool frame = true)
    {
        dynamic o = obj;
        var kind = TypeName(s, obj);
        var baseKind = kind.EndsWith("Proxy") ? kind[..^5] : kind;
        var outp = new Obj { ["type"] = baseKind };
        if (kind.EndsWith("Proxy"))
            TryDo(() =>
            {
                dynamic occ = o.ContainingOccurrence;
                outp["component"] = (string)occ.Name;
                outp["part_file"] = BaseName((string)occ.ReferencedDocumentDescriptor.FullDocumentName);
                outp["coordinates"] = "assembly";
            });
        try
        {
            switch (baseKind)
            {
                case "Face": foreach (var kv in FaceInfo(s, obj, frame)) outp[kv.Key] = kv.Value; break;
                case "Edge": foreach (var kv in EdgeInfo(s, obj)) outp[kv.Key] = kv.Value; break;
                case "Vertex": outp["point_mm"] = Mm(Xyz((object)o.Point)); break;
                case "ComponentOccurrence":
                    foreach (var kv in OccurrenceInfo(s, obj)) outp[kv.Key] = kv.Value;
                    var (lo, hi) = Box((object)o.RangeBox);
                    outp["bbox_mm"] = new Obj { ["min"] = Mm(lo), ["max"] = Mm(hi) };
                    break;
                case "WorkPlane":
                    outp["name"] = (string)o.Name;
                    outp["origin_mm"] = Mm(Xyz((object)o.Plane.RootPoint));
                    outp["normal"] = Vec(Xyz((object)o.Plane.Normal).Unit());
                    break;
                case "WorkAxis":
                    outp["name"] = (string)o.Name;
                    outp["point_mm"] = Mm(Xyz((object)o.Line.RootPoint));
                    outp["direction"] = Vec(Xyz((object)o.Line.Direction).Unit());
                    break;
                case "WorkPoint":
                    outp["name"] = (string)o.Name;
                    outp["point_mm"] = Mm(Xyz((object)o.Point));
                    break;
                default:
                    if (Try(() => (string?)o.Name) is { } name) outp["name"] = name;
                    if (baseKind.EndsWith("Feature")) outp["health"] = Health(s, obj);
                    break;
            }
        }
        catch (Exception e) when (Failed(e))
        {
            outp["note"] = $"could not read all details: {Errors.Describe(e)}";
        }
        return outp;
    }
}

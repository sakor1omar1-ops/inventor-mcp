using static InventorMcp.Com;

namespace InventorMcp;

public static partial class Ops
{
    public static Obj Status(Session s)
    {
        var app = s.App!;
        var outp = new Obj { ["connected"] = true };
        void Add(string key, Func<object?> get) { var v = Try(get); if (v is not null) outp[key] = v; }
        Add("inventor", () => (string)app.SoftwareVersion.DisplayName);
        Add("version", () => (string)app.SoftwareVersion.DisplayVersion);
        Add("project", () => (string)app.DesignProjectManager.ActiveDesignProject.Name);
        Add("workspace", () => (string)app.DesignProjectManager.ActiveDesignProject.WorkspacePath);
        var doc = (object?)app.ActiveDocument;
        if (doc is null)
        {
            outp["active_document"] = null;
            outp["note"] = "No document is open.";
            return outp;
        }
        dynamic d = doc;
        var summary = DocSummary(s, d);
        TryDo(() => { dynamic uom = d.UnitsOfMeasure; summary["length_units"] = (string)uom.GetStringFromType(uom.LengthUnits); });
        outp["active_document"] = summary;
        TryDo(() =>
        {
            dynamic editing = app.ActiveEditDocument;
            if (editing is not null && Key(editing) != Key(d)) outp["editing_in_place"] = DocSummary(s, editing);
        });
        Add("selected_objects", () => Count((object)d.SelectSet));
        var visible = Try(() => Items((object)app.Documents.VisibleDocuments).ToList()) ?? Items((object)app.Documents).ToList();
        outp["open_documents"] = visible.Take(50).Select(x => (string)((dynamic)x).DisplayName).ToList();
        return outp;

        static string Key(dynamic doc) => (string?)doc.FullFileName is { Length: > 0 } p ? p : (string)doc.DisplayName;
    }

    /// <summary>What the user has picked in Inventor right now, registered as sel1, sel2, ...</summary>
    public static Obj Selection(Session s)
    {
        var doc = ActiveDoc(s);
        object picked = doc.SelectSet;
        var count = Count(picked);
        var nativeDef = Try(() => (object?)EditDoc(s).ComponentDefinition);
        s.Refs.ClearSelection();
        var items = new List<Obj>();
        for (int i = 1; i <= Math.Min(count, 40); i++)
        {
            var obj = Item(picked, i);
            var entry = new Obj { ["ref"] = Register(s, obj, nativeDef, key: $"sel{i}") };
            foreach (var kv in Describe(s, obj)) entry[kv.Key] = kv.Value;
            items.Add(entry);
        }
        var result = new Obj { ["document"] = (string)doc.DisplayName, ["count"] = count, ["items"] = items };
        if (count == 0)
            result["hint"] = "Nothing is selected. Ask the user to click the face, edge or component in Inventor. In an assembly " +
                             "the default pick is the whole component; to pick a face they set the selection filter to " +
                             "'Select Faces and Edges' (Shift + right-click).";
        else if (count > items.Count)
            result["note"] = $"only the first {items.Count} of {count} selected objects are listed";
        return result;
    }

    /// <summary>Features and parameters of a part, components and constraints of an assembly, sheets of a drawing.</summary>
    public static Obj Inspect(Session s, string? document = null, int depth = 1)
    {
        var doc = document is null ? ActiveDoc(s) : FindDocument(s, document);
        var kind = DocKind(s, (object)doc);
        var outp = new Obj { ["document"] = DocSummary(s, doc) };
        if (kind == "part")
        {
            dynamic cdef = doc.ComponentDefinition;
            var bodies = new List<Obj>();
            foreach (dynamic body in Items((object)cdef.SurfaceBodies))
            {
                var (lo, hi) = Box((object)body.RangeBox);
                bodies.Add(new Obj { ["name"] = (string)body.Name, ["solid"] = (bool)body.IsSolid, ["faces"] = Count((object)body.Faces),
                                     ["bbox_mm"] = new Obj { ["min"] = Mm(lo), ["max"] = Mm(hi) } });
            }
            outp["bodies"] = bodies;
            outp["features"] = First((object)cdef.Features, 300).Select(f => new Obj
            {
                ["name"] = (string)((dynamic)f).Name, ["type"] = TypeName(s, f), ["suppressed"] = (bool)((dynamic)f).Suppressed,
                ["health"] = Health(s, f),
            }).ToList();
            outp["parameters"] = Parameters(s, doc, cdef);
            outp["work_features"] = new[] { "WorkPlanes", "WorkAxes", "WorkPoints" }.ToDictionary(c => c,
                c => First(Get((object)cdef, c)!, 60).Select(w => (string)((dynamic)w).Name).ToList());
            if (Try(() => (string?)doc.ActiveMaterial.DisplayName) is { } material) outp["material"] = material;
            if (bodies.Count > 0)
                TryDo(() =>
                {
                    dynamic mp = cdef.MassProperties;
                    outp["mass"] = new Obj { ["volume_mm3"] = R((double)mp.Volume * 1000, 1), ["mass_kg"] = R((double)mp.Mass, 4),
                                             ["area_mm2"] = R((double)mp.Area * 100, 1), ["center_of_mass_mm"] = Mm(Xyz((object)mp.CenterOfMass)) };
                });
        }
        else if (kind == "assembly")
        {
            dynamic cdef = doc.ComponentDefinition;
            var budget = 250;
            outp["components"] = OccurrenceTree(s, (object)cdef.Occurrences, Math.Clamp(depth, 1, 6), ref budget);
            if (budget <= 0) outp["note"] = "component list truncated at 250 entries";
            outp["constraints"] = First((object)cdef.Constraints, 300).Select(c =>
            {
                var entry = new Obj { ["name"] = (string)((dynamic)c).Name, ["type"] = TypeName(s, c), ["health"] = Health(s, c) };
                TryDo(() => entry["between"] = new[] { (string)((dynamic)c).OccurrenceOne.Name, (string)((dynamic)c).OccurrenceTwo.Name });
                return entry;
            }).ToList();
            outp["parameters"] = Parameters(s, doc, cdef);
        }
        else if (kind == "drawing")
        {
            outp["sheets"] = First((object)doc.Sheets, 40).Select(sh => new Obj
            {
                ["name"] = (string)((dynamic)sh).Name,
                ["views"] = First((object)((dynamic)sh).DrawingViews, 60).Select(v => (string)((dynamic)v).Name).ToList(),
            }).ToList();
        }
        return outp;
    }

    static List<Obj> OccurrenceTree(Session s, object occurrences, int depth, ref int budget)
    {
        var outp = new List<Obj>();
        foreach (var occ in Items(occurrences))
        {
            if (budget <= 0) break;
            budget--;
            var entry = OccurrenceInfo(s, occ);
            var subs = Try(() => (object?)((dynamic)occ).SubOccurrences);
            if (subs is not null && Count(subs) > 0)
            {
                if (depth > 1) entry["components"] = OccurrenceTree(s, subs, depth - 1, ref budget);
                else entry["sub_components"] = Count(subs);
            }
            outp.Add(entry);
        }
        return outp;
    }

    static List<Obj> Parameters(Session s, dynamic doc, dynamic cdef)
    {
        var uom = Try(() => (object?)doc.UnitsOfMeasure);
        var outp = new List<Obj>();
        foreach (dynamic p in First((object)cdef.Parameters, 200))
        {
            TryDo(() =>
            {
                var entry = new Obj { ["name"] = (string)p.Name, ["expression"] = (string)p.Expression,
                                      ["kind"] = Label(s, "ParameterTypeEnum", (object)p.ParameterType, "Parameter").ToLowerInvariant() };
                if (uom is not null && Try(() => (string?)((dynamic)uom).GetStringFromValue(p.Value, p.Units)) is { } value)
                    entry["value"] = value;
                outp.Add(entry);
            });
        }
        return outp.OrderBy(e => (string)e["kind"]! != "user").ToList();
    }

    /// <summary>(SurfaceBodies, owning definition, label). A component yields assembly-space proxies.</summary>
    static (object Bodies, object Cdef, string Label) Bodies(Session s, string? target)
    {
        dynamic doc;
        if (!string.IsNullOrWhiteSpace(target))
        {
            var known = s.Refs.Get(target);
            object? occ = null;
            if (known is not null && TypeName(s, known.Obj).StartsWith("ComponentOccurrence")) occ = known.Obj;
            else if (known is null && DocKind(s, (object)ActiveDoc(s)) == "assembly")
            {
                try { occ = FindOccurrence(s, target); } catch (InventorError) { }
            }
            if (occ is not null)
            {
                dynamic o = occ;
                return ((object)o.SurfaceBodies, (object)o.Definition, $"component {(string)o.Name} (assembly coordinates)");
            }
            doc = FindDocument(s, target);
        }
        else doc = EditDoc(s);
        var kind = DocKind(s, (object)doc);
        if (kind != "part")
        {
            IEnumerable<string> names = kind == "assembly" ? First((object)doc.ComponentDefinition.Occurrences, 40).Select(o => (string)((dynamic)o).Name) : [];
            throw new InventorError($"'{(string)doc.DisplayName}' is not a part. Pass target=<component name>, e.g. one of [{string.Join(", ", names)}].");
        }
        return ((object)doc.ComponentDefinition.SurfaceBodies, (object)doc.ComponentDefinition, $"part {(string)doc.DisplayName} (part coordinates)");
    }

    static V3? NormalFilter(object? spec)
    {
        switch (spec)
        {
            case null: return null;
            case string text:
                var sign = text.Trim().StartsWith('-') ? -1.0 : 1.0;
                if (!Axes.TryGetValue(text.Trim().TrimStart('+', '-'), out var axis))
                    throw new InventorError("normal must be '+X', '-X', '+Y', '-Y', '+Z', '-Z' or [x, y, z]");
                return axis * sign;
            case double[] v when v.Length == 3: return new V3(v[0], v[1], v[2]).Unit();
            default: throw new InventorError("normal must be '+X', '-X', '+Y', '-Y', '+Z', '-Z' or [x, y, z]");
        }
    }

    /// <summary>Faces of a part or component (largest first), or with ofFace the edges of one face.</summary>
    public static Obj Topology(Session s, string? target = null, string? ofFace = null, string? surface = null,
                               object? normal = null, double minAreaMm2 = 0, int limit = 40)
    {
        if (!string.IsNullOrWhiteSpace(ofFace))
        {
            var r = Resolve(s, ofFace);
            if (r.Kind != "Face") throw new InventorError($"{ofFace} is a {r.Kind}, not a face");
            var edges = First((object)((dynamic)r.Obj).Edges, 200).Select(e =>
            {
                var entry = new Obj { ["ref"] = Register(s, e, r.Cdef, "Edge") };
                foreach (var kv in EdgeInfo(s, e)) entry[kv.Key] = kv.Value;
                return entry;
            }).ToList();
            var face = new Obj { ["ref"] = ofFace };
            foreach (var kv in FaceInfo(s, r.Obj, frame: true)) face[kv.Key] = kv.Value;
            return new Obj { ["face"] = face, ["edges"] = edges };
        }
        var (bodies, cdef, label) = Bodies(s, target);
        var wantN = NormalFilter(normal);
        var found = new List<(Obj Info, object Face)>();
        int scanned = 0;
        foreach (var body in Items(bodies))
        {
            foreach (var face in Items((object)((dynamic)body).Faces))
            {
                if (++scanned > 2000) break;
                var kind = SurfaceName(s, face);              // cheap filters first: each property is a COM round trip
                if (surface is not null && kind != surface.ToLowerInvariant()) continue;
                if (wantN is V3 want && (kind != "plane" || FaceNormal(face).Dot(want) < 0.985)) continue;
                var info = FaceInfo(s, face);
                if ((double)info["area_mm2"]! < minAreaMm2) continue;
                found.Add((info, face));
            }
        }
        found.Sort((a, b) => ((double)b.Info["area_mm2"]!).CompareTo((double)a.Info["area_mm2"]!));
        var faces = found.Take(Math.Clamp(limit, 1, 200)).Select(pair =>
        {
            var entry = new Obj { ["ref"] = Register(s, pair.Face, cdef, "Face") };
            foreach (var kv in pair.Info) entry[kv.Key] = kv.Value;
            return entry;
        }).ToList();
        var outp = new Obj { ["of"] = label, ["matching_faces"] = found.Count, ["faces"] = faces };
        if (scanned > 2000) outp["note"] = "stopped after scanning 2000 faces; narrow the search with surface/normal/min_area_mm2";
        return outp;
    }

    static readonly Dictionary<string, string> Views = new()
    {
        ["iso"] = "kIsoTopRightViewOrientation", ["iso_left"] = "kIsoTopLeftViewOrientation", ["front"] = "kFrontViewOrientation",
        ["back"] = "kBackViewOrientation", ["top"] = "kTopViewOrientation", ["bottom"] = "kBottomViewOrientation",
        ["left"] = "kLeftViewOrientation", ["right"] = "kRightViewOrientation",
    };

    /// <summary>PNG of the Inventor graphics window. Any view other than 'current' moves the user's camera.</summary>
    public static byte[] Screenshot(Session s, string view = "current", int width = 1000, int height = 750, bool fit = false)
    {
        ActiveDoc(s);
        var window = Try(() => (object?)s.App!.ActiveView)
            ?? throw new InventorError("Inventor has no graphics window to capture; a document must be open and visible.");
        dynamic w = window;
        view = (view ?? "current").ToLowerInvariant();
        if (view != "current")
        {
            if (!Views.TryGetValue(view, out var orientation))
                throw new InventorError($"view must be 'current' or one of [{string.Join(", ", Views.Keys.Order())}]");
            dynamic camera = w.Camera;
            camera.ViewOrientationType = s.K[orientation];
            camera.Fit();
            camera.Apply();
        }
        else if (fit)
        {
            dynamic camera = w.Camera;
            camera.Fit();
            camera.Apply();
        }
        w.Update();
        var path = Path.Combine(Path.GetTempPath(), $"inventor-mcp-{Guid.NewGuid():N}.png");
        try
        {
            w.SaveAsBitmap(path, Math.Clamp(width, 200, 2400), Math.Clamp(height, 200, 2400));
            var data = File.Exists(path) ? File.ReadAllBytes(path) : [];
            if (data.Length == 0) throw new InventorError("Inventor wrote an empty image; is the graphics window minimized?");
            return data;
        }
        finally { TryDo(() => File.Delete(path)); }
    }

    public static Obj ApiLookup(Session s, string query, int limit = 60)
    {
        return s.ApiIndex.Lookup(query, limit, s.K);
    }
}

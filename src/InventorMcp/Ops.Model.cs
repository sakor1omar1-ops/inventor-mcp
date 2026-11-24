using static InventorMcp.Com;

namespace InventorMcp;

/// <summary>A new sketch on a planar face or work plane, plus the local frame used to draw on it.</summary>
public sealed class Canvas
{
    readonly Session s;
    public Resolved R { get; }
    public dynamic Cdef { get; }
    public Ops.Frame Frame { get; }   // part coordinates: what the sketch is drawn in
    public Ops.Frame Shown { get; }   // coordinates of the reference (assembly when picked in one)
    public List<string> Warnings { get; }
    public dynamic? Sketch { get; private set; }

    public Canvas(Session s, string on, object? origin, object? xAxis, string? document)
    {
        this.s = s;
        var r = Ops.Resolve(s, on, document);
        V3 root, n, centre;
        if (r.Kind == "Face")
        {
            var kind = Ops.SurfaceName(s, r.Obj);
            if (kind != "plane") throw new InventorError($"{on} is a {kind} face; a sketch needs a planar face or work plane");
            (root, n, centre) = FacePlaneOf(r.Obj);
        }
        else if (r.Kind == "WorkPlane")
        {
            dynamic plane = ((dynamic)r.Obj).Plane;
            root = centre = Xyz((object)plane.RootPoint);
            n = Xyz((object)plane.Normal).Unit();
        }
        else throw new InventorError($"{on} is a {r.Kind}; a sketch needs a planar face or work plane");
        if (r.Cdef is null) throw new InventorError($"cannot tell which part {on} belongs to; pass document=<part or component name>");
        R = r;
        Cdef = Ops.PartDefOf(s, ((dynamic)r.Cdef).Document);
        var originPt = Project(OriginArg(s, origin, centre), root, n);
        Shown = Ops.PlaneFrame(n, originPt, DirectionArg(s, xAxis));
        Frame = Shown;
        if (r.Occ is not null) Frame = ToPartSpace(s, r.Occ, Shown);   // assembly -> part coordinates
        Warnings = Ops.CheckEditableOf(s, Cdef);
    }

    static V3 Project(V3 p, V3 root, V3 n) => p - n * (p - root).Dot(n);

    static (V3, V3, V3) FacePlaneOf(object face)
    {
        dynamic f = face;
        var n = Ops.FaceNormal(face);
        var root = Xyz((object)f.PointOnFace);
        dynamic box = f.Evaluator.RangeBox;
        var centre = (Xyz((object)box.MinPoint) + Xyz((object)box.MaxPoint)) * 0.5;
        return (root, n, Project(centre, root, n));
    }

    static Ops.Frame ToPartSpace(Session s, object occurrence, Ops.Frame f)
    {
        dynamic tg = s.App!.TransientGeometry;
        dynamic inverse = ((dynamic)occurrence).Transformation;
        inverse.Invert();
        dynamic p = tg.CreatePoint(f.Origin.X, f.Origin.Y, f.Origin.Z);
        p.TransformBy(inverse);
        V3 Dir(V3 v)
        {
            dynamic w = tg.CreateVector(v.X, v.Y, v.Z);
            w.TransformBy(inverse);
            return Xyz((object)w).Unit();
        }
        return new Ops.Frame(Xyz((object)p), Dir(f.X), Dir(f.Y), Dir(f.N));
    }

    static V3? DirectionArg(Session s, object? value)
    {
        switch (value)
        {
            case null: return null;
            case double[] v when v.Length == 3: return new V3(v[0], v[1], v[2]).Unit();
            case string text:
                text = text.Trim();
                if (Ops.AxisOf(text.TrimStart('+', '-')) is V3 axis) return axis * (text.StartsWith('-') ? -1 : 1);
                var edge = Ops.Resolve(s, text);
                if (edge.Kind != "Edge") throw new InventorError($"x_axis ref {text} is a {edge.Kind}; it must be a straight edge");
                dynamic e = edge.Obj;
                return (Xyz((object)e.StopVertex.Point) - Xyz((object)e.StartVertex.Point)).Unit();
            default: throw new InventorError("x_axis must be [dx, dy, dz], 'X' / 'Y' / 'Z' / '-X' ..., or a straight edge ref");
        }
    }

    static V3 OriginArg(Session s, object? value, V3 fallback)
    {
        switch (value)
        {
            case null: return fallback;
            case string text when text.Trim().Equals("center", StringComparison.OrdinalIgnoreCase): return fallback;
            case double[] v when v.Length == 3: return new V3(v[0], v[1], v[2]) * 0.1;
            case string text:
                var r = Ops.Resolve(s, text);
                if (Has(r.Obj, "Point")) return Xyz((object)((dynamic)r.Obj).Point);
                throw new InventorError($"origin ref {text} is a {r.Kind}; it must be a vertex or work point");
            default: throw new InventorError("origin must be 'center', [x, y, z] in mm, or a vertex / work point ref");
        }
    }

    public void Open() => Sketch = Cdef.Sketches.Add(R.Native);

    /// <summary>Local (u, v) in mm -> a sketch-space Point2d.</summary>
    public object Point(double u, double v)
    {
        var p = Frame.Origin + Frame.X * (u / 10) + Frame.Y * (v / 10);
        return Sketch!.ModelToSketchSpace(s.App!.TransientGeometry.CreatePoint(p.X, p.Y, p.Z));
    }

    V3 ToModel(double x, double y) => Xyz((object)Sketch!.SketchToModelSpace(s.App!.TransientGeometry.CreatePoint2d(x, y)));

    /// <summary>Whether Inventor's 'positive' extent direction runs along our frame normal.</summary>
    public bool PositiveIsNormal()
    {
        V3 o = ToModel(0, 0), ex = ToModel(1, 0), ey = ToModel(0, 1);
        return (ex - o).Cross(ey - o).Dot(Frame.N) >= 0;
    }

    /// <summary>False when the sketch's own axes mirror the local frame (e.g. on the underside of a part),
    /// which swaps clockwise and counter-clockwise for arcs.</summary>
    public bool KeepsHandedness()
    {
        dynamic o = Point(0, 0), ex = Point(10, 0), ey = Point(0, 10);
        return ((double)ex.X - (double)o.X) * ((double)ey.Y - (double)o.Y) - ((double)ex.Y - (double)o.Y) * ((double)ey.X - (double)o.X) > 0;
    }

    public Obj FrameReport() => new()
    {
        ["origin_mm"] = Ops.Mm(Shown.Origin), ["x_axis"] = Ops.Vec(Shown.X), ["y_axis"] = Ops.Vec(Shown.Y),
        ["normal"] = Ops.Vec(Shown.N), ["coordinates"] = R.Occ is not null ? "assembly" : "part",
    };

    /// <summary>After the model changed, a fresh ref for the face the sketch sat on (largest coplanar face).</summary>
    public string? SurvivingFaceRef()
    {
        try
        {
            object? best = null;
            double bestArea = 0;
            int scanned = 0;
            foreach (var body in Items((object)Cdef.SurfaceBodies))
                foreach (var face in Items((object)((dynamic)body).Faces))
                {
                    if (++scanned > 800) return null;   // ponytail: linear scan; on huge parts the model re-queries instead
                    if (Ops.SurfaceName(s, face) != "plane" || Ops.FaceNormal(face).Dot(Frame.N) < 0.9999) continue;
                    if (Math.Abs((Xyz((object)((dynamic)face).PointOnFace) - Frame.Origin).Dot(Frame.N)) > 1e-4) continue;
                    var area = (double)((dynamic)face).Evaluator.Area;
                    if (area > bestArea) { best = face; bestArea = area; }
                }
            if (best is null) return null;
            var obj = R.Occ is not null ? Ops.MakeProxy(R.Occ, best) : best;
            return s.Refs.Put(obj, (object)Cdef, brep: true);
        }
        catch (Exception e) when (Failed(e)) { return null; }
    }
}

public static partial class Ops
{
    internal static V3? AxisOf(string name) => Axes.TryGetValue(name, out var a) ? a : null;
    internal static dynamic PartDefOf(Session s, dynamic doc) => PartDef(s, doc);
    internal static List<string> CheckEditableOf(Session s, dynamic cdef) => CheckEditable(s, cdef);

    /// <summary>Closed loop whose segments share sketch points (separate coincident points never close).</summary>
    static void Polyline(dynamic sketch, List<object> pts)
    {
        if (pts.Count < 3) throw new InventorError("a polygon needs at least 3 points");
        dynamic lines = sketch.SketchLines;
        dynamic first = lines.AddByTwoPoints(pts[0], pts[1]);
        dynamic prev = first;
        foreach (var p in pts.Skip(2)) prev = lines.AddByTwoPoints(prev.EndSketchPoint, p);
        lines.AddByTwoPoints(prev.EndSketchPoint, first.StartSketchPoint);
    }

    static (double, double) Rot(double dx, double dy, double deg)
    {
        var a = deg * Math.PI / 180;
        return (dx * Math.Cos(a) - dy * Math.Sin(a), dx * Math.Sin(a) + dy * Math.Cos(a));
    }

    static double Positive(Shape shape, string key, double? value)
    {
        if (value is not double v) throw new InventorError($"a {shape.Type} needs a numeric '{key}' in mm");
        if (v <= 0) throw new InventorError($"'{key}' must be greater than 0");
        return v;
    }

    static void DrawShapes(Canvas canvas, IReadOnlyList<Shape> shapes)
    {
        if (shapes.Count == 0) throw new InventorError("shapes is empty; give at least one circle, rectangle, slot or polygon");
        dynamic sk = canvas.Sketch!;
        foreach (var shape in shapes)
        {
            var kind = (shape.Type ?? "").ToLowerInvariant();
            double cx = shape.Center?.ElementAtOrDefault(0) ?? 0, cy = shape.Center?.ElementAtOrDefault(1) ?? 0;
            var angle = shape.Angle ?? 0;
            switch (kind)
            {
                case "circle":
                    sk.SketchCircles.AddByCenterRadius(canvas.Point(cx, cy), Positive(shape, "diameter", shape.Diameter) / 20);
                    break;
                case "rectangle":
                    double w = Positive(shape, "width", shape.Width) / 2, h = Positive(shape, "height", shape.Height) / 2;
                    Polyline(sk, new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }
                        .Select(c => { var (dx, dy) = Rot(c.Item1 * w, c.Item2 * h, angle); return canvas.Point(cx + dx, cy + dy); }).ToList());
                    break;
                case "polygon":
                    if (shape.Points is null) throw new InventorError("a polygon needs 'points': [[x, y], ...] in mm");
                    Polyline(sk, shape.Points.Select(p => canvas.Point(p[0], p[1])).ToList());
                    break;
                case "slot":
                    double length = Positive(shape, "length", shape.Length), width = Positive(shape, "width", shape.Width);
                    if (length <= width) throw new InventorError("slot length is the overall end-to-end length and must exceed its width");
                    double half = (length - width) / 2, rad = width / 2;
                    object At(double along, double across) { var (dx, dy) = Rot(along, across, angle); return canvas.Point(cx + dx, cy + dy); }
                    dynamic top = sk.SketchLines.AddByTwoPoints(At(-half, rad), At(half, rad));
                    dynamic bottom = sk.SketchLines.AddByTwoPoints(At(half, -rad), At(-half, -rad));
                    bool ccw = canvas.KeepsHandedness();                 // each end cap bulges away from the slot
                    sk.SketchArcs.AddByCenterStartEndPoint(At(half, 0), bottom.StartSketchPoint, top.EndSketchPoint, ccw);
                    sk.SketchArcs.AddByCenterStartEndPoint(At(-half, 0), top.StartSketchPoint, bottom.EndSketchPoint, ccw);
                    break;
                default:
                    throw new InventorError($"unknown shape type '{kind}'; use circle, rectangle, slot or polygon");
            }
        }
    }

    static void DeleteFeature(dynamic feature)
    {
        if (!TryDo(() => feature.Delete(true))) TryDo(() => feature.Delete());   // keep the sketch for the retry
    }

    /// <summary>Try each builder until one changes the solid the right way. Inventor can 'succeed' while
    /// removing or adding nothing, so the volume is the judge, not the return value.</summary>
    static (object Feature, string Label, double Before, double After) BuildChecked(
        Session s, object cdef, IEnumerable<(string Label, Func<object> Build)> attempts, int want, string what)
    {
        double before = Volume(cdef);
        var failures = new List<string>();
        foreach (var (label, build) in attempts)
        {
            object feature;
            try { feature = build(); }
            catch (Exception e) when (e is not InventorError && Failed(e)) { failures.Add($"{label}: {Errors.Describe(e)}"); continue; }
            double after = Volume(cdef);
            var state = Health(s, feature);
            if (!OkHealth.Contains(state)) failures.Add($"{label}: Inventor built the feature but marked it {state}");
            else if (want != 0 && (after - before) * want <= 1e-7)
                failures.Add($"{label}: built, but it {(want < 0 ? "removed" : "added")} no material");
            else return (feature, label, before, after);
            DeleteFeature(feature);
        }
        throw new InventorError($"Could not create the {what}. {string.Join(" | ", failures)} Check the position and size against " +
                                "the face extents, then retry.");
    }

    /// <summary>null means through-all.</summary>
    static double? DepthArg(object? depth)
    {
        if (depth is null) return null;
        if (depth is string text)
        {
            var t = text.Trim().ToLowerInvariant().Replace('-', '_');
            if (t is "through_all" or "all" or "through") return null;
            if (!double.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                throw new InventorError("depth_mm must be a number of mm or 'through_all'");
            depth = parsed;
        }
        var value = Convert.ToDouble(depth);
        if (value <= 0) throw new InventorError("depth_mm must be greater than 0 (or 'through_all')");
        return value;
    }

    static Obj Change(double before, double after) => new()
    {
        ["before"] = R(before * 1000, 1), ["after"] = R(after * 1000, 1), ["change"] = R((after - before) * 1000, 1),
    };

    static Obj Finish(Session s, Canvas canvas, dynamic feature, string label, double before, double after, string? name, Obj? extra = null)
    {
        if (!string.IsNullOrEmpty(name)) TryDo(() => feature.Name = name);
        dynamic doc = canvas.Cdef.Document;
        Refresh(s, (object)doc);
        s.Refs.GeometryChanged();
        var outp = new Obj
        {
            ["ok"] = true, ["feature"] = (string)feature.Name, ["part"] = (string)doc.DisplayName, ["direction"] = label,
            ["volume_mm3"] = Change(before, after), ["sketch_frame"] = canvas.FrameReport(),
            ["note"] = "Earlier face/edge refs are stale now. This is one undo step in Inventor.",
        };
        if (canvas.SurvivingFaceRef() is { } faceRef) outp["face_ref"] = faceRef;   // the face the sketch sat on, re-found
        if (canvas.Warnings.Count > 0) outp["warnings"] = canvas.Warnings;
        if (extra is not null) foreach (var kv in extra) outp[kv.Key] = kv.Value;
        return outp;
    }

    static readonly Dictionary<string, string> Operations = new()
    {
        ["cut"] = "kCutOperation", ["join"] = "kJoinOperation", ["new_body"] = "kNewBodyOperation", ["intersect"] = "kIntersectOperation",
    };

    /// <summary>Draw closed shapes on a planar face or work plane and extrude them: cut, join or new_body.</summary>
    public static Obj SketchFeature(Session s, string on, IReadOnlyList<Shape> shapes, string operation = "cut", object? depthMm = null,
                                    string direction = "auto", object? origin = null, object? xAxis = null,
                                    string? document = null, string? name = null)
    {
        operation = operation.ToLowerInvariant();
        if (!Operations.ContainsKey(operation))
            throw new InventorError($"operation must be one of [{string.Join(", ", Operations.Keys.Order())}]");
        var depth = DepthArg(depthMm);
        if (depth is null && operation is "join" or "new_body")
            throw new InventorError($"{operation} needs a numeric depth_mm; 'through_all' only works for cut or intersect");
        var canvas = new Canvas(s, on, origin, xAxis, document);
        var k = s.K;
        dynamic cdef = canvas.Cdef;
        return InTransaction(s, $"{operation} on {on}", () =>
        {
            canvas.Open();
            DrawShapes(canvas, shapes);
            var (along, against) = canvas.PositiveIsNormal()
                ? (k["kPositiveExtentDirection"], k["kNegativeExtentDirection"])
                : (k["kNegativeExtentDirection"], k["kPositiveExtentDirection"]);
            var choices = new Dictionary<string, (string, int)[]>
            {
                ["positive"] = [("positive", along)], ["negative"] = [("negative", against)],
                ["symmetric"] = [("symmetric", k["kSymmetricExtentDirection"])],
                ["auto"] = operation is "cut" or "intersect" ? [("negative", against), ("positive", along)]
                         : operation == "join" ? [("positive", along), ("negative", against)]
                         : [("positive", along)],
            };
            if (!choices.TryGetValue(direction, out var attempts))
                throw new InventorError("direction must be auto, positive (along the reported normal), negative or symmetric");

            object? body = null;    // in a multi-body part, act on the body that owns the sketched face
            if (canvas.R.Kind == "Face" && operation != "new_body" && Count((object)cdef.SurfaceBodies) > 1)
                body = ((dynamic)canvas.R.Native).SurfaceBody;

            Func<object> Builder(int extentDirection) => () =>
            {
                dynamic profile = canvas.Sketch!.Profiles.AddForSolid();
                dynamic definition = cdef.Features.ExtrudeFeatures.CreateExtrudeDefinition(profile, k[Operations[operation]]);
                if (body is not null)
                    TryDo(() =>
                    {
                        dynamic affected = s.App!.TransientObjects.CreateObjectCollection();
                        affected.Add(body);
                        definition.AffectedBodies = affected;
                    });
                if (depth is double d) definition.SetDistanceExtent(d / 10, extentDirection);
                else definition.SetThroughAllExtent(extentDirection);
                return cdef.Features.ExtrudeFeatures.Add(definition);
            };

            var want = operation switch { "cut" => -1, "join" or "new_body" => 1, _ => 0 };
            var (feature, label, before, after) = BuildChecked(s, (object)cdef, attempts.Select(a => (a.Item1, Builder(a.Item2))), want,
                                                               $"{operation} extrusion");
            return Finish(s, canvas, feature, label, before, after, name);
        });
    }

    /// <summary>Real Inventor hole features (drilled, counterbore, countersink, optionally tapped) at points on a face.</summary>
    public static Obj Hole(Session s, string on, IReadOnlyList<double[]> positions, double? diameterMm = null, object? depthMm = null,
                           string kind = "drilled", string? thread = null, string threadType = "ISO Metric profile",
                           string threadClass = "6H", double? cboreDiameterMm = null, double? cboreDepthMm = null,
                           double? csinkDiameterMm = null, double csinkAngleDeg = 90, object? origin = null, object? xAxis = null,
                           string? document = null, string? name = null)
    {
        kind = kind.ToLowerInvariant();
        if (kind is not ("drilled" or "counterbore" or "countersink"))
            throw new InventorError("kind must be drilled, counterbore or countersink (add thread='M8x1.25' to tap it)");
        if (positions.Count == 0) throw new InventorError("positions is empty; give at least one [x, y] in mm in the face frame");
        if (string.IsNullOrEmpty(thread) && diameterMm is not > 0)
            throw new InventorError("give diameter_mm, or thread (e.g. 'M8x1.25') for a tapped hole");
        if (kind == "counterbore" && (cboreDiameterMm is not > 0 || cboreDepthMm is not > 0))
            throw new InventorError("a counterbore needs cbore_diameter_mm and cbore_depth_mm");
        if (kind == "countersink" && csinkDiameterMm is not > 0)
            throw new InventorError("a countersink needs csink_diameter_mm");
        var depth = DepthArg(depthMm);
        var canvas = new Canvas(s, on, origin, xAxis, document);
        var k = s.K;
        dynamic cdef = canvas.Cdef;
        return InTransaction(s, $"holes on {on}", () =>
        {
            canvas.Open();
            dynamic centres = s.App!.TransientObjects.CreateObjectCollection();
            foreach (var p in positions)   // the placement sketch must hold nothing but these points
                centres.Add(canvas.Sketch!.SketchPoints.Add(canvas.Point(p[0], p[1]), true));
            dynamic holes = cdef.Features.HoleFeatures;
            object size = !string.IsNullOrEmpty(thread)
                ? (object)holes.CreateTapInfo(true, threadType, thread, threadClass, true)
                : diameterMm!.Value / 10;

            Func<object> Builder(int d) => () =>
            {
                dynamic place = holes.CreateSketchPlacementDefinition(centres);
                if (kind == "drilled")
                    return depth is double dd ? holes.AddDrilledByDistanceExtent(place, size, dd / 10, d) : holes.AddDrilledByThroughAllExtent(place, size, d);
                if (kind == "counterbore")
                {
                    double cbd = cboreDiameterMm!.Value / 10, cbh = cboreDepthMm!.Value / 10;
                    return depth is double dd ? holes.AddCBoreByDistanceExtent(place, size, dd / 10, d, cbd, cbh)
                                              : holes.AddCBoreByThroughAllExtent(place, size, d, cbd, cbh);
                }
                double csd = csinkDiameterMm!.Value / 10, csa = csinkAngleDeg * Math.PI / 180;
                return depth is double ddd ? holes.AddCSinkByDistanceExtent(place, size, ddd / 10, d, csd, csa)
                                           : holes.AddCSinkByThroughAllExtent(place, size, d, csd, csa);
            };

            // For holes Inventor's 'positive' normally means into the face; the volume check settles it.
            var (feature, label, before, after) = BuildChecked(s, (object)cdef,
                new (string, Func<object>)[] { ("into face", Builder(k["kPositiveExtentDirection"])), ("flipped", Builder(k["kNegativeExtentDirection"])) },
                -1, "hole");
            return Finish(s, canvas, feature, label, before, after, name, new Obj { ["holes"] = positions.Count });
        });
    }

    /// <summary>Fillet (radius) or chamfer (distance) on edges of one part.</summary>
    public static Obj EdgeTreatment(Session s, string kind, IReadOnlyList<string> edges, double sizeMm, string? name = null)
    {
        kind = kind.ToLowerInvariant();
        if (kind is not ("fillet" or "chamfer")) throw new InventorError("kind must be fillet or chamfer");
        if (edges.Count == 0 || sizeMm <= 0) throw new InventorError("give at least one edge ref and a size_mm greater than 0");
        var resolved = edges.Select(e => Resolve(s, e)).ToList();
        for (int i = 0; i < edges.Count; i++)
            if (resolved[i].Kind != "Edge")
                throw new InventorError($"{edges[i]} is a {resolved[i].Kind}, not an edge; list edges with inventor_topology(of_face=...)");
        dynamic cdef = PartDef(s, ((dynamic)resolved[0].Cdef!).Document);
        if (resolved.Any(r => !SameDef(r.Cdef, (object)cdef)))
            throw new InventorError("these edges belong to different parts; treat one part per call");
        var warnings = CheckEditable(s, cdef);
        var (feature, before, after) = InTransaction(s, kind, () =>
        {
            dynamic group = s.App!.TransientObjects.CreateEdgeCollection();
            foreach (var r in resolved) group.Add(r.Native);   // one feature for all edges: indices renumber after every feature
            double v0 = Volume(cdef);
            dynamic f = kind == "fillet" ? cdef.Features.FilletFeatures.AddSimple(group, sizeMm / 10)
                                         : cdef.Features.ChamferFeatures.AddUsingDistance(group, sizeMm / 10);
            var state = Health(s, (object)f);
            if (!OkHealth.Contains(state))
                throw new InventorError($"Inventor built the {kind} but marked it {state}; the size is probably too large for the adjacent faces.");
            if (!string.IsNullOrEmpty(name)) f.Name = name;
            Refresh(s, (object)cdef.Document);
            return ((object)f, v0, (double)Volume(cdef));
        });
        s.Refs.GeometryChanged();
        var outp = new Obj
        {
            ["ok"] = true, ["feature"] = (string)((dynamic)feature).Name, ["part"] = (string)cdef.Document.DisplayName,
            ["edges"] = edges.Count, ["volume_mm3"] = Change(before, after),
            ["note"] = "Earlier face/edge refs are stale now. This is one undo step in Inventor.",
        };
        if (warnings.Count > 0) outp["warnings"] = warnings;
        return outp;
    }

    // ------------------------------------------------------------------------- documents and assemblies

    /// <summary>Create a part. With a file name it is saved (required before it can be placed in an assembly).</summary>
    public static Obj NewPart(Session s, string? fileName = null, string? folder = null, string? template = null, bool? show = null)
    {
        var app = s.App!;
        var current = (object?)app.ActiveDocument;
        string? path = null;
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            if (!fileName.EndsWith(".ipt", StringComparison.OrdinalIgnoreCase)) fileName += ".ipt";
            if (string.IsNullOrWhiteSpace(folder))
            {
                var currentPath = current is null ? null : (string?)((dynamic)current).FullFileName;
                folder = !string.IsNullOrEmpty(currentPath)
                    ? currentPath[..Math.Max(0, currentPath.LastIndexOfAny(['/', '\\']))]
                    : Try(() => (string?)app.DesignProjectManager.ActiveDesignProject.WorkspacePath);
            }
            if (string.IsNullOrWhiteSpace(folder))
                throw new InventorError("No folder to save into: the active document is unsaved and the project has no workspace. " +
                                        "Pass folder=... (ask the user where).");
            path = Path.Combine(folder, fileName);
            if (File.Exists(path)) throw new InventorError($"{path} already exists. Ask the user for another name; never overwrite.");
        }
        var visible = show ?? current is null;
        dynamic doc = Silent(s, () =>
        {
            var tpl = template ?? (string)app.FileManager.GetTemplateFile(s.K["kPartDocumentObject"]);
            dynamic d = app.Documents.Add(s.K["kPartDocumentObject"], tpl, visible);
            if (path is not null) d.SaveAs(path, false);
            return (object)d;
        });
        return new Obj
        {
            ["ok"] = true, ["document"] = path ?? (string)doc.DisplayName, ["saved"] = path is not null, ["window"] = visible,
            ["next"] = "Model it with inventor_sketch_feature(on='XY', operation='join', document=<this document>, ...)" +
                       (path is not null ? ", then inventor_place_component." : "."),
        };
    }

    /// <summary>Add a part or sub-assembly file to the active assembly.</summary>
    public static Obj PlaceComponent(Session s, string file, double[]? positionMm = null, bool grounded = false)
    {
        dynamic asm = AsmDef(s);
        var path = file;
        if (!Path.IsPathRooted(file) || !File.Exists(file))
        {
            try { path = (string)FindDocument(s, file).FullFileName; }
            catch (InventorError) { path = File.Exists(file) ? file : ""; }
        }
        if (string.IsNullOrEmpty(path))
            throw new InventorError($"'{file}' is neither an existing file nor an open, saved document. A new part must be saved " +
                                    "(inventor_new_part with file_name) before it can be placed.");
        var pos = positionMm ?? [0, 0, 0];
        object occ = InTransaction(s, "place component", () =>
        {
            dynamic tg = s.App!.TransientGeometry;
            dynamic matrix = tg.CreateMatrix();
            matrix.SetTranslation(tg.CreateVector(pos[0] / 10, pos[1] / 10, pos[2] / 10));
            dynamic o = asm.Occurrences.Add(path, matrix);
            if (grounded) o.Grounded = true;
            return (object)o;
        });
        Refresh(s);
        var name = (string)((dynamic)occ).Name;
        var outp = new Obj { ["ok"] = true, ["component"] = name, ["ref"] = Register(s, occ, null, "ComponentOccurrence") };
        foreach (var kv in OccurrenceInfo(s, occ)) outp[kv.Key] = kv.Value;
        outp["next"] = $"Constrain it with inventor_constrain, e.g. a='{name}/XY'. List its faces with inventor_topology(target='{name}').";
        return outp;
    }

    /// <summary>Assembly constraint between two entities: mate, flush, insert, angle or tangent.</summary>
    public static Obj Constrain(Session s, string kind, string a, string b, double offsetMm = 0, double angleDeg = 0, bool flip = false)
    {
        dynamic asm = AsmDef(s);
        kind = kind.ToLowerInvariant();
        if (kind is not ("mate" or "flush" or "insert" or "angle" or "tangent"))
            throw new InventorError("kind must be mate, flush, insert, angle or tangent");
        var ents = new List<Resolved>();
        foreach (var reference in new[] { a, b })
        {
            var r = Resolve(s, reference);
            if (r.Occ is null && r.Cdef is not null && !SameDef(r.Cdef, (object)asm))
                throw new InventorError($"{reference} is geometry inside a part, not in this assembly. Use refs taken in the assembly: " +
                                        "a selection, inventor_topology(target=<component>), or 'Component:1/XY'.");
            ents.Add(r);
        }
        var before = ents.Where(r => r.Occ is not null)
            .GroupBy(r => (string)((dynamic)r.Occ!).Name)
            .ToDictionary(g => g.Key, g => Xyz((object)((dynamic)g.First().Occ!).Transformation.Translation));
        var constraint = InTransaction(s, $"{kind} constraint", () =>
        {
            dynamic cons = asm.Constraints;
            object e1 = ents[0].Obj, e2 = ents[1].Obj;
            double off = offsetMm / 10;
            dynamic c = kind switch
            {
                "mate" => cons.AddMateConstraint(e1, e2, off),
                "flush" => cons.AddFlushConstraint(e1, e2, off),
                "insert" => cons.AddInsertConstraint(e1, e2, !flip, off),
                "angle" => cons.AddAngleConstraint(e1, e2, angleDeg * Math.PI / 180),
                _ => cons.AddTangentConstraint(e1, e2, flip, off),
            };
            Refresh(s);
            var state = Health(s, (object)c);
            if (!OkHealth.Contains(state))
                throw new InventorError($"Inventor added the constraint but marked it {state} (it conflicts with existing constraints " +
                                        "or grounded components). It was rolled back; try flip=true, another constraint type, or other entities.");
            return (object)c;
        });
        var moved = new Obj();
        foreach (var r in ents.Where(r => r.Occ is not null))
        {
            dynamic occ = r.Occ!;
            var now = Xyz((object)occ.Transformation.Translation);
            moved[(string)occ.Name] = new Obj { ["position_mm"] = Mm(now), ["moved_mm"] = R((now - before[(string)occ.Name]).Length * 10, 2) };
        }
        return new Obj
        {
            ["ok"] = true, ["constraint"] = (string)((dynamic)constraint).Name, ["type"] = kind, ["components"] = moved,
            ["note"] = "One undo step in Inventor. If nothing moved, both components may already be fixed.",
        };
    }

    /// <summary>Change parameters by name. A number keeps the parameter's own unit; a string is an expression ('25 mm').</summary>
    public static Obj SetParameters(Session s, IReadOnlyDictionary<string, object> values, string? document = null)
    {
        dynamic doc = FindDocument(s, document);
        dynamic parms = doc.ComponentDefinition.Parameters;
        var uom = Try(() => (object?)doc.UnitsOfMeasure);
        var changed = new Obj();
        InTransaction(s, "set parameters", () =>
        {
            foreach (var (pname, value) in values)
            {
                dynamic p;
                try { p = Item((object)parms, pname); }
                catch (Exception e) when (Failed(e))
                {
                    var known = First((object)parms, 80).Select(q => (string)((dynamic)q).Name);
                    throw new InventorError($"'{(string)doc.DisplayName}' has no parameter '{pname}'. Parameters: [{string.Join(", ", known)}]");
                }
                var old = (string)p.Expression;
                p.Expression = value is string text ? text
                    : $"{Convert.ToDouble(value).ToString(System.Globalization.CultureInfo.InvariantCulture)} {(string)p.Units}";
                changed[pname] = new Obj { ["from"] = old, ["to"] = (string)p.Expression };
            }
            Refresh(s, (object)doc);
            foreach (var (pname, entry) in changed)
            {
                dynamic p = Item((object)parms, pname);
                if (uom is not null && Try(() => (string?)((dynamic)uom).GetStringFromValue(p.Value, p.Units)) is { } shown)
                    ((Obj)entry!)["value"] = shown;
            }
            return 0;
        });
        s.Refs.GeometryChanged();
        var outp = new Obj { ["ok"] = true, ["document"] = (string)doc.DisplayName, ["changed"] = changed };
        var sick = Try(() => First((object)doc.ComponentDefinition.Features, 300)
            .Where(f => !OkHealth.Contains(Health(s, f))).Select(f => $"{(string)((dynamic)f).Name} ({Health(s, f)})").ToList());
        if (sick is { Count: > 0 }) outp["warnings"] = new[] { $"features now failing: [{string.Join(", ", sick)}]. Consider inventor_undo." };
        return outp;
    }

    public static Obj Undo(Session s, int steps = 1)
    {
        int done = 0;
        for (int i = 0; i < Math.Clamp(steps, 1, 20); i++)
        {
            if (!TryDo(() => s.App!.TransactionManager.UndoTransaction()))
                s.App!.CommandManager.ControlDefinitions.Item("AppUndoCmd").Execute();
            done++;
        }
        s.Refs.GeometryChanged();
        Refresh(s);
        return new Obj { ["ok"] = true, ["undone_steps"] = done, ["note"] = "Earlier face/edge refs are stale now." };
    }

    /// <summary>Save a document and the changed files it references.</summary>
    public static Obj Save(Session s, string? document = null)
    {
        dynamic doc = document is null ? ActiveDoc(s) : FindDocument(s, document);
        if (string.IsNullOrEmpty((string?)doc.FullFileName))
            throw new InventorError($"'{(string)doc.DisplayName}' has never been saved, so it has no file name. Ask the user to save it " +
                                    "once in Inventor (File > Save As).");
        var dirty = new[] { (object)doc }.Concat(Items((object)doc.AllReferencedDocuments))
            .Where(d => (bool)((dynamic)d).Dirty).Select(d => (string)((dynamic)d).DisplayName).ToList();
        Silent(s, () => { if (!TryDo(() => doc.Save2(true))) doc.Save(); return 0; });
        return new Obj { ["ok"] = true, ["saved"] = dirty.Count > 0 ? dirty : new List<string> { (string)doc.DisplayName },
                         ["path"] = (string)doc.FullFileName };
    }
}

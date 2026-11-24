// In-memory stand-in for the slice of Inventor's object model that the server touches.
//
// It exists because Inventor cannot run where the tests run. It mimics the *shape* of the COM API
// (1-based collections, cm/radians, proxies, sketches with their own arbitrary axes, features that can
// "succeed" while changing nothing) so the logic is exercised end to end through `dynamic`, exactly as
// against COM. It does not prove any real COM call: `inventor-mcp selftest` does that against a live Inventor.
// Solids are axis-aligned boxes with a volume counter; that is enough to judge cuts, holes and joins.
#pragma warning disable IDE1006, CS0108, CS0109
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using InventorMcp;

// anonymous types in this file are internal; let the server's late binding see them, as COM would
[assembly: InternalsVisibleTo("inventor-mcp")]

namespace FakeInventor;

public static class Fake
{
    public const int EFail = unchecked((int)0x80004005), EInvalidArg = unchecked((int)0x80070057);
    public const int Pos = 20993, Neg = 20994, Sym = 20995, Cut = 20482;
    public const int PartDoc = 12290, AsmDoc = 12291, Healthy = 11778, InError = 11780, Inconsistent = 11781;
    public static readonly byte[] Png = Convert.FromHexString(
        "89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d49444154789c6360f8cfc0000003010100c9fe92ef0000000049454e44ae426082");

    public static COMException Fail(string message) => new(message, EFail);

    static readonly string[] ObjectTypes = ("Face FaceProxy Edge EdgeProxy Vertex VertexProxy ComponentOccurrence WorkPlane WorkPlaneProxy " +
        "WorkAxis WorkPoint PlanarSketch ExtrudeFeature HoleFeature FilletFeature ChamferFeature MateConstraint FlushConstraint " +
        "InsertConstraint AngleConstraint TangentConstraint").Split(' ');

    public static readonly Dictionary<string, Dictionary<string, int>> Enums = new()
    {
        ["ObjectTypeEnum"] = ObjectTypes.Select((n, i) => (n, i)).ToDictionary(x => $"k{x.n}Object", x => 67_000_000 + x.i),
        ["DocumentTypeEnum"] = new() { ["kPartDocumentObject"] = PartDoc, ["kAssemblyDocumentObject"] = AsmDoc, ["kDrawingDocumentObject"] = 12292 },
        ["PartFeatureOperationEnum"] = new() { ["kJoinOperation"] = 20481, ["kCutOperation"] = Cut, ["kIntersectOperation"] = 20483, ["kNewBodyOperation"] = 20485 },
        ["PartFeatureExtentDirectionEnum"] = new() { ["kPositiveExtentDirection"] = Pos, ["kNegativeExtentDirection"] = Neg, ["kSymmetricExtentDirection"] = Sym },
        ["SurfaceTypeEnum"] = new() { ["kPlaneSurface"] = 5890, ["kCylinderSurface"] = 5891 },
        ["CurveTypeEnum"] = new() { ["kLineSegmentCurve"] = 5253, ["kCircleCurve"] = 5124 },
        ["HealthStatusEnum"] = new() { ["kUpToDateHealth"] = Healthy, ["kInErrorHealth"] = InError, ["kInconsistentHealth"] = Inconsistent },
        ["ParameterTypeEnum"] = new() { ["kModelParameter"] = 11521, ["kUserParameter"] = 11523 },
        ["ViewOrientationTypeEnum"] = new() { ["kTopViewOrientation"] = 10754, ["kRightViewOrientation"] = 10755, ["kBackViewOrientation"] = 10756,
            ["kBottomViewOrientation"] = 10757, ["kLeftViewOrientation"] = 10758, ["kIsoTopRightViewOrientation"] = 10759,
            ["kIsoTopLeftViewOrientation"] = 10760, ["kFrontViewOrientation"] = 10764 },
    };
    public static int OT(string name) => Enums["ObjectTypeEnum"][$"k{name}Object"];

    public static ApiIndex Api(object app, Constants k) => new(new()
    {
        ["ExtrudeFeatures"] =
        [
            new("Count", false, false, [], "Long", "Number of items."),
            new("Item", false, false, ["Index: Variant"], "ExtrudeFeature", "Returns the specified object."),
            new("AddByDistanceExtent", true, false, ["Profile: Profile", "[TaperAngle: Double]"], "ExtrudeFeature", "Creates a new\n  ExtrudeFeature."),
            new("Name", false, true, [], "String", ""),
            new("CreateExtrudeDefinition", true, false, ["Profile: Profile", "Operation: PartFeatureOperationEnum"], "ExtrudeDefinition", ""),
        ],
        ["ExtrudeFeature"] = [],
    }, k.Enums);
}

// ------------------------------------------------------------------------------------- maths

public class Point(double x = 0, double y = 0, double z = 0)
{
    public double X { get; set; } = x;
    public double Y { get; set; } = y;
    public double Z { get; set; } = z;
    public V3 V => new(X, Y, Z);
    public virtual void TransformBy(Matrix m) { var p = m.Apply(V); (X, Y, Z) = (p.X, p.Y, p.Z); }
}

public sealed class Vector(double x = 0, double y = 0, double z = 0) : Point(x, y, z)
{
    public override void TransformBy(Matrix m) { var p = m.Rotate(V); (X, Y, Z) = (p.X, p.Y, p.Z); }
}

public sealed class Point2d(double x = 0, double y = 0)
{
    public double X { get; set; } = x;
    public double Y { get; set; } = y;
}

public sealed class Matrix
{
    public V3[] Rows = [V3.AxisX, V3.AxisY, V3.AxisZ];
    public V3 Tr;
    public Matrix() { }
    public Matrix(V3[] rows, V3 tr) { Rows = rows.ToArray(); Tr = tr; }
    public V3 Rotate(V3 v) => new(Rows[0].Dot(v), Rows[1].Dot(v), Rows[2].Dot(v));
    public V3 Apply(V3 p) => Rotate(p) + Tr;
    public Matrix Copy() => new(Rows, Tr);
    public void SetTranslation(Vector v) => Tr = v.V;
    public Vector Translation => new(Tr.X, Tr.Y, Tr.Z);

    public void Invert()
    {
        var t = new[] { new V3(Rows[0].X, Rows[1].X, Rows[2].X), new V3(Rows[0].Y, Rows[1].Y, Rows[2].Y), new V3(Rows[0].Z, Rows[1].Z, Rows[2].Z) };
        Rows = t;
        Tr = Rotate(Tr) * -1;
    }
}

public sealed class Box(V3 lo, V3 hi)
{
    public Point MinPoint { get; } = new(lo.X, lo.Y, lo.Z);
    public Point MaxPoint { get; } = new(hi.X, hi.Y, hi.Z);
}

/// <summary>1-based collection, addressable by index or by Name.</summary>
public class Coll(IEnumerable<object>? things = null)
{
    public List<object> L = things?.ToList() ?? [];
    public virtual int Count => L.Count;

    public object Item(object key)
    {
        if (key is string name)
            return L.FirstOrDefault(x => (string?)((dynamic)x).Name == name) ?? throw Fake.Fail($"no item named {name}");
        var i = Convert.ToInt32(key);
        if (i < 1 || i > L.Count) throw Fake.Fail("index out of range");
        return L[i - 1];
    }

    public object Add(object thing) { L.Add(thing); return thing; }
}

// ------------------------------------------------------------------------------------- b-rep

public sealed class Vertex(V3 p)
{
    public int Type => Fake.OT("Vertex");
    public Point Point { get; } = new(p.X, p.Y, p.Z);
    public Coll Faces { get; } = new();
}

public sealed class LineSegment;

public sealed class Edge(Vertex a, Vertex b)
{
    public int Type => Fake.OT("Edge");
    public int GeometryType => 5253;
    public Vertex StartVertex { get; } = a;
    public Vertex StopVertex { get; } = b;
    public LineSegment Geometry { get; } = new();
}

public sealed class Evaluator(double area, Box box, Func<V3> normal)
{
    public double Area { get; } = area;
    public Box RangeBox { get; } = box;
    public void GetNormalAtPoint(ref double[] point, ref double[] normals)
    {
        var n = normal();
        normals = [n.X, n.Y, n.Z];
    }
}

public sealed class PlaneGeom(Point root, Vector normal)
{
    public Point RootPoint { get; } = root;
    public Vector Normal { get; } = normal;
}

public sealed class Face
{
    public int Type => Fake.OT("Face");
    public int SurfaceType => 5890;
    public bool IsParamReversed => false;
    public V3 N;
    public Coll Vertices { get; }
    public Coll Edges { get; }
    public Point PointOnFace { get; }
    public PlaneGeom Geometry { get; }
    public Evaluator Evaluator { get; }

    public Face(V3 normal, V3[] corners)
    {
        N = normal;
        var verts = corners.Select(c => new Vertex(c)).ToList();
        Vertices = new Coll(verts);
        Edges = new Coll(Enumerable.Range(0, 4).Select(i => (object)new Edge(verts[i], verts[(i + 1) % 4])));
        var lo = new V3(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Min(c => c.Z));
        var hi = new V3(corners.Max(c => c.X), corners.Max(c => c.Y), corners.Max(c => c.Z));
        var centre = (lo + hi) * 0.5;
        var size = Enumerable.Range(0, 3).Where(i => Math.Abs(normal[i]) < 0.5).Select(i => hi[i] - lo[i]).ToArray();
        PointOnFace = new Point(centre.X, centre.Y, centre.Z);
        Geometry = new PlaneGeom(new Point(centre.X, centre.Y, centre.Z), new Vector(normal.X, normal.Y, normal.Z));
        Evaluator = new Evaluator(size[0] * size[1], new Box(lo, hi), () => N);
    }
}

/// <summary>A non-planar face, to check that sketching on one is refused.</summary>
public sealed class Cylinder
{
    public int Type => Fake.OT("Face");
    public int SurfaceType => 5891;
    public Point PointOnFace { get; } = new(1, 0, 0);
    public Coll Vertices { get; } = new();
    public Coll Edges { get; } = new();
    public Evaluator Evaluator { get; } = new(6.28, new Box(new V3(-1, -1, 0), new V3(1, 1, 1)), () => V3.AxisX);
}

public sealed class Body(PartDef cdef)
{
    public string Name => "Solid1";
    public bool IsSolid => true;
    public Box RangeBox => new(cdef.Box!.Value.Lo, cdef.Box!.Value.Hi);

    public Coll Faces
    {
        get
        {
            var (lo, hi) = cdef.Box!.Value;
            var faces = new List<object>();
            for (int i = 0; i < 3; i++)
            {
                int j = (i + 1) % 3, k = (i + 2) % 3;
                foreach (var (sign, value) in new[] { (-1.0, lo[i]), (1.0, hi[i]) })
                {
                    var corners = new[] { (lo[j], lo[k]), (hi[j], lo[k]), (hi[j], hi[k]), (lo[j], hi[k]) }.Select(ab =>
                    {
                        var c = new double[3];
                        c[i] = value; c[j] = ab.Item1; c[k] = ab.Item2;
                        return new V3(c[0], c[1], c[2]);
                    }).ToArray();
                    var n = new double[3];
                    n[i] = sign;
                    faces.Add(new Face(new V3(n[0], n[1], n[2]), corners));
                }
            }
            return new Coll(faces.Concat(cdef.ExtraFaces));
        }
    }
}

// ------------------------------------------------------------------------------------- sketches

public sealed class SketchPoint(Point2d p)
{
    public Point2d Geometry { get; } = new(p.X, p.Y);
}

public sealed class SketchLine(SketchPoint a, SketchPoint b)
{
    public SketchPoint StartSketchPoint { get; } = a;
    public SketchPoint EndSketchPoint { get; } = b;
}

public sealed class Sketch
{
    public int Type => Fake.OT("PlanarSketch");
    public string Name { get; }
    public V3 Root, X, Y, N0;
    public bool OnFace;
    public readonly List<SketchLine> Lines = [];
    public readonly List<(Point2d C, double R)> Circles = [];
    public readonly List<(Point2d C, SketchPoint A, SketchPoint B, bool Ccw)> Arcs = [];
    public readonly List<SketchPoint> Points = [];

    public Sketch(PartDef cdef, object entity)
    {
        Name = $"Sketch{cdef.Sketches.Count + 1}";
        if (entity is Face f) { N0 = f.N; Root = ((Vertex)f.Vertices.Item(1)).Point.V; OnFace = true; }   // origin at a corner
        else { dynamic wp = entity; N0 = ((Vector)wp.Plane.Normal).V; Root = ((Point)wp.Plane.RootPoint).V; }
        // Sketch axes are deliberately not the global ones: callers must map through the sketch.
        var helper = Math.Abs(N0.Z) < 0.9 ? V3.AxisZ : V3.AxisY;
        X = helper.Cross(N0);
        Y = N0.Cross(X);
        if (cdef.App.MirrorSketches) Y = Y * -1;       // left-handed sketch: its own normal points the other way
    }

    public Sketch SketchLines => this;
    public Sketch SketchCircles => this;
    public Sketch SketchArcs => this;
    public Sketch SketchPoints => this;
    public Sketch Profiles => this;

    static SketchPoint Sp(object p) => p as SketchPoint ?? new SketchPoint((Point2d)p);
    public SketchLine AddByTwoPoints(object a, object b) { var l = new SketchLine(Sp(a), Sp(b)); Lines.Add(l); return l; }
    public void AddByCenterRadius(object c, double r) => Circles.Add(((Point2d)c, r));
    public void AddByCenterStartEndPoint(object c, object a, object b, bool ccw = true) => Arcs.Add(((Point2d)c, Sp(a), Sp(b), ccw));
    public SketchPoint Add(object p, bool hole = true) { var sp = new SketchPoint((Point2d)p); Points.Add(sp); return sp; }
    public Profile AddForSolid() => new(this);

    public Point2d ModelToSketchSpace(Point p) { var d = p.V - Root; return new Point2d(d.Dot(X), d.Dot(Y)); }
    public Point SketchToModelSpace(Point2d p) { var m = Root + X * p.X + Y * p.Y; return new Point(m.X, m.Y, m.Z); }
    public V3 Normal => X.Cross(Y);
}

/// <summary>Closed loops only count when consecutive segments share the same SketchPoint object.</summary>
public sealed class Profile
{
    public readonly Sketch Sketch;
    public readonly double Area;

    public Profile(Sketch sketch)
    {
        Sketch = sketch;
        double area = sketch.Circles.Sum(c => Math.PI * c.R * c.R);
        var segments = sketch.Lines.Select(l => (l.StartSketchPoint, l.EndSketchPoint)).Concat(sketch.Arcs.Select(a => (a.A, a.B))).ToList();
        var uses = new Dictionary<SketchPoint, int>(ReferenceEqualityComparer.Instance);
        foreach (var (a, b) in segments) foreach (var p in new[] { a, b }) uses[p] = uses.GetValueOrDefault(p) + 1;
        if (uses.Values.Any(n => n != 2)) throw Fake.Fail("the sketch has open geometry; no closed profile");
        var remaining = segments.ToList();
        while (remaining.Count > 0)
        {
            var (a, b) = remaining[0];
            remaining.RemoveAt(0);
            var loop = new List<SketchPoint> { a, b };
            var end = b;
            while (!ReferenceEquals(end, a))
            {
                var i = remaining.FindIndex(s => ReferenceEquals(s.Item1, end) || ReferenceEquals(s.Item2, end));
                if (i < 0) throw Fake.Fail("open loop");
                var seg = remaining[i];
                remaining.RemoveAt(i);
                end = ReferenceEquals(seg.Item1, end) ? seg.Item2 : seg.Item1;
                loop.Add(end);
            }
            var pts = loop.Take(loop.Count - 1).Select(p => (p.Geometry.X, p.Geometry.Y)).ToList();
            area += Math.Abs(Enumerable.Range(0, pts.Count).Sum(i =>
                pts[i].X * pts[(i + 1) % pts.Count].Y - pts[(i + 1) % pts.Count].X * pts[i].Y)) / 2;
            foreach (var (c, sa, sb, ccw) in sketch.Arcs)   // an arc bulging out of its loop adds a segment, bulging in removes one
            {
                if (!loop.Any(p => ReferenceEquals(p, sa))) continue;
                var r = Math.Sqrt(Math.Pow(sa.Geometry.X - c.X, 2) + Math.Pow(sa.Geometry.Y - c.Y, 2));
                double start = Math.Atan2(sa.Geometry.Y - c.Y, sa.Geometry.X - c.X), end2 = Math.Atan2(sb.Geometry.Y - c.Y, sb.Geometry.X - c.X);
                var sweep = Mod(ccw ? end2 - start : start - end2, 2 * Math.PI);
                var mid = start + (ccw ? sweep / 2 : -sweep / 2);
                var middle = (c.X + r * Math.Cos(mid), c.Y + r * Math.Sin(mid));
                var segment = r * r / 2 * (sweep - Math.Sin(sweep));
                area += Inside(middle, pts) ? -segment : segment;
            }
        }
        if (area <= 0 && sketch.Points.Count == 0) throw Fake.Fail("no closed profile");
        Area = area;
    }

    static double Mod(double a, double m) => ((a % m) + m) % m;

    static bool Inside((double X, double Y) p, List<(double X, double Y)> poly)
    {
        var hit = false;
        for (int i = 0; i < poly.Count; i++)
        {
            var (x1, y1) = poly[i];
            var (x2, y2) = poly[(i + 1) % poly.Count];
            if ((y1 > p.Y) != (y2 > p.Y) && p.X < (x2 - x1) * (p.Y - y1) / (y2 - y1) + x1) hit = !hit;
        }
        return hit;
    }
}

// ------------------------------------------------------------------------------------- features

public sealed class Feature
{
    public string Name { get; set; }
    public int Type { get; }
    public int HealthStatus { get; set; } = Fake.Healthy;
    public bool Suppressed => false;
    readonly PartDef cdef;
    readonly Sketch? sketch;
    readonly ((V3 Lo, V3 Hi)? Box, double Vol) undo;

    public Feature(PartDef cdef, string kind, Sketch? sketch = null)
    {
        var counts = cdef.App.Counters;
        counts[kind] = counts.GetValueOrDefault(kind) + 1;
        Name = $"{kind}{counts[kind]}";
        Type = Fake.OT(kind == "Extrusion" ? "ExtrudeFeature" : $"{kind}Feature");
        this.cdef = cdef;
        this.sketch = sketch;
        undo = (cdef.Box, cdef.Vol);
        cdef.FeatureList.Add(this);
    }

    public void Delete(bool retainSketch = false)
    {
        (cdef.Box, cdef.Vol) = undo;
        cdef.FeatureList.Remove(this);
        if (sketch is not null && !retainSketch) cdef.Sketches.L.Remove(sketch);
    }

    /// <summary>Change the box solid by a prism of `area` swept from the sketch plane along `vector`.</summary>
    public static void Sweep(PartDef cdef, Sketch sketch, double area, double depth, V3 vector, bool cut)
    {
        var axis = Enumerable.Range(0, 3).OrderByDescending(i => Math.Abs(vector[i])).First();
        var start = sketch.Root[axis];
        var end = start + (vector[axis] > 0 ? depth : -depth);
        double a = Math.Min(start, end), b = Math.Max(start, end);
        if (cdef.Box is null)
        {
            if (cut) return;
            var pts = sketch.Lines.SelectMany(l => new[] { l.StartSketchPoint.Geometry, l.EndSketchPoint.Geometry })
                .Concat(sketch.Circles.SelectMany(c => new[] { new Point2d(c.C.X - c.R, c.C.Y - c.R), new Point2d(c.C.X + c.R, c.C.Y + c.R) }))
                .Select(p => sketch.SketchToModelSpace(p).V).ToList();
            var lo = new[] { pts.Min(p => p.X), pts.Min(p => p.Y), pts.Min(p => p.Z) };
            var hi = new[] { pts.Max(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.Z) };
            lo[axis] = a; hi[axis] = b;
            cdef.Box = (new V3(lo[0], lo[1], lo[2]), new V3(hi[0], hi[1], hi[2]));
            cdef.Vol = area * (b - a);
            return;
        }
        var (l0, h0) = cdef.Box.Value;
        double[] lo2 = [l0.X, l0.Y, l0.Z], hi2 = [h0.X, h0.Y, h0.Z];
        var overlap = Math.Max(0, Math.Min(b, hi2[axis]) - Math.Max(a, lo2[axis]));
        if (cut) cdef.Vol -= area * overlap;
        else
        {
            cdef.Vol += area * (b - a - overlap);
            lo2[axis] = Math.Min(lo2[axis], a); hi2[axis] = Math.Max(hi2[axis], b);
            cdef.Box = (new V3(lo2[0], lo2[1], lo2[2]), new V3(hi2[0], hi2[1], hi2[2]));
        }
    }
}

public sealed class ExtrudeDefinition(Profile profile, int operation)
{
    public Profile Profile = profile;
    public int Operation = operation;
    public double? Depth;
    public int Direction = Fake.Pos;
    public object? AffectedBodies { get; set; }
    public void SetDistanceExtent(double d, int direction) { Depth = d; Direction = direction; }
    public void SetThroughAllExtent(int direction) { Depth = 1e4; Direction = direction; }
}

public sealed class ExtrudeFeatures(PartDef cdef)
{
    public ExtrudeDefinition CreateExtrudeDefinition(Profile profile, int operation) => new(profile, operation);

    public Feature Add(ExtrudeDefinition d)
    {
        var sketch = d.Profile.Sketch;
        var cut = d.Operation == Fake.Cut;
        if (d.Depth is not double depth) throw Fake.Fail("no extent");
        if (depth >= 1e4 && !cut) throw Fake.Fail("through-all needs a cut");
        if (cut && cdef.Box is null) throw Fake.Fail("nothing to cut");
        var feature = new Feature(cdef, "Extrusion", sketch);
        var n = sketch.Normal;
        if (d.Direction == Fake.Sym)
            foreach (var v in new[] { n, n * -1 }) Feature.Sweep(cdef, sketch, d.Profile.Area, depth / 2, v, cut);
        else Feature.Sweep(cdef, sketch, d.Profile.Area, depth, d.Direction == Fake.Pos ? n : n * -1, cut);
        return feature;
    }
}

public sealed class TapInfo(double diameter) { public double Diameter = diameter; }

public sealed class HoleFeatures(PartDef cdef)
{
    public Coll CreateSketchPlacementDefinition(Coll centres) => centres;

    public TapInfo CreateTapInfo(bool right, string type, string designation, string cls, bool full)
    {
        if (type != "ISO Metric profile") throw Fake.Fail("unknown thread type");
        return new TapInfo(double.Parse(designation[1..].Split('x')[0], System.Globalization.CultureInfo.InvariantCulture) * 0.085);
    }

    Feature Drill(Coll centres, object size, double depth, int direction, double extra = 0)
    {
        if (cdef.Box is null) throw Fake.Fail("nothing to drill");
        if (centres.Count == 0) throw Fake.Fail("no hole centres");
        var dia = size is TapInfo t ? t.Diameter : Convert.ToDouble(size);
        var sketch = (Sketch)cdef.Sketches.L[^1];
        var feature = new Feature(cdef, "Hole", sketch);
        var into = sketch.Normal * (sketch.OnFace ? -1 : 1);     // positive = into the face
        if (cdef.App.HolesPositiveOutward) into = into * -1;
        var vector = direction == Fake.Pos ? into : into * -1;
        var before = cdef.Vol;
        Feature.Sweep(cdef, sketch, centres.Count * Math.PI * dia * dia / 4, depth, vector, true);
        if (cdef.Vol < before) cdef.Vol -= centres.Count * extra;
        return feature;
    }

    static double D(object size) => size is TapInfo t ? t.Diameter : Convert.ToDouble(size);
    public Feature AddDrilledByThroughAllExtent(Coll p, object size, int d) => Drill(p, size, 1e4, d);
    public Feature AddDrilledByDistanceExtent(Coll p, object size, double depth, int d) => Drill(p, size, depth, d);
    public Feature AddCBoreByThroughAllExtent(Coll p, object size, int d, double cbd, double cbh) =>
        Drill(p, size, 1e4, d, Math.PI * (cbd * cbd - D(size) * D(size)) / 4 * cbh);
    public Feature AddCBoreByDistanceExtent(Coll p, object size, double depth, int d, double cbd, double cbh) =>
        Drill(p, size, depth, d, Math.PI * (cbd * cbd - D(size) * D(size)) / 4 * cbh);
    public Feature AddCSinkByThroughAllExtent(Coll p, object size, int d, double csd, double angle) => Drill(p, size, 1e4, d, 0.001);
    public Feature AddCSinkByDistanceExtent(Coll p, object size, double depth, int d, double csd, double angle) => Drill(p, size, depth, d, 0.001);
}

public sealed class EdgeFeatures(PartDef cdef, string kind)
{
    Feature Make(Coll edges, double size)
    {
        if (edges.Count == 0) throw Fake.Fail("no edges");
        var feature = new Feature(cdef, kind);
        if (size > 3.0) { feature.HealthStatus = Fake.InError; return feature; }   // built, but sick: too large for its neighbours
        var length = edges.L.Cast<Edge>().Sum(e => (e.StopVertex.Point.V - e.StartVertex.Point.V).Length);
        cdef.Vol -= (kind == "Fillet" ? 1 - Math.PI / 4 : 0.5) * size * size * length;
        return feature;
    }

    public Feature AddSimple(Coll edges, double size) => Make(edges, size);
    public Feature AddUsingDistance(Coll edges, double size) => Make(edges, size);
}

public sealed class Features(PartDef cdef)
{
    public ExtrudeFeatures ExtrudeFeatures { get; } = new(cdef);
    public HoleFeatures HoleFeatures { get; } = new(cdef);
    public EdgeFeatures FilletFeatures { get; } = new(cdef, "Fillet");
    public EdgeFeatures ChamferFeatures { get; } = new(cdef, "Chamfer");
    public int Count => cdef.FeatureList.Count;
    public object Item(object key) => new Coll(cdef.FeatureList).Item(key);
}

public sealed class Parameter
{
    readonly PartDef? cdef;
    public string Name { get; }
    public int ParameterType { get; } = 11523;
    public string Units { get; private set; } = "mm";
    public double Value { get; private set; }
    string expression = "";

    public Parameter(PartDef? cdef, string name, string expr) { this.cdef = cdef; Name = name; Expression = expr; }

    public string Expression
    {
        get => expression;
        set
        {
            var parts = value.Split(' ', 2);
            if (!double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var number))
                throw Fake.Fail($"bad expression '{value}'");
            Units = parts.Length > 1 ? parts[1] : "mm";
            expression = $"{number.ToString(System.Globalization.CultureInfo.InvariantCulture)} {Units}";
            Value = Units == "mm" ? number / 10 : number;
            if (Name == "Thickness" && cdef?.Box is var (lo, hi))   // drives the solid, like a model dimension
            {
                var scale = Value / (hi.Z - lo.Z);
                cdef.Box = (lo, new V3(hi.X, hi.Y, lo.Z + Value));
                cdef.Vol *= scale;
            }
        }
    }
}

public sealed class Parameters(PartDef? cdef) : Coll
{
    public Parameters UserParameters => this;
    public Parameter AddByExpression(string name, string expr, string units) { var p = new Parameter(cdef, name, expr); L.Add(p); return p; }
}

public sealed class WorkPlane(string name, V3 n)
{
    public int Type => Fake.OT("WorkPlane");
    public string Name { get; } = name;
    public PlaneGeom Plane { get; } = new(new Point(), new Vector(n.X, n.Y, n.Z));
}

public sealed class WorkAxis(string name)
{
    public int Type => Fake.OT("WorkAxis");
    public string Name { get; } = name;
}

public sealed class WorkPoint(string name)
{
    public int Type => Fake.OT("WorkPoint");
    public string Name { get; } = name;
    public Point Point { get; } = new();
}

public sealed class MassProps(double volume, V3 com)
{
    public double Volume { get; } = volume;
    public double Mass => Volume * 7.85e-3;
    public double Area => 1.0;
    public Point CenterOfMass { get; } = new(com.X, com.Y, com.Z);
}

public sealed class SketchColl(PartDef cdef) : Coll
{
    public Sketch Add(object entity, bool useEdges = false) { var s = new Sketch(cdef, entity); L.Add(s); return s; }
}

public sealed class PartDef
{
    public Document Document { get; }
    public Application App => Document.App;
    public (V3 Lo, V3 Hi)? Box;
    public double Vol;
    public readonly List<object> FeatureList = [];
    public readonly List<object> ExtraFaces = [];
    public SketchColl Sketches { get; }
    public Features Features { get; }
    public Coll WorkPlanes { get; } = new([new WorkPlane("YZ Plane", V3.AxisX), new WorkPlane("XZ Plane", V3.AxisY), new WorkPlane("XY Plane", V3.AxisZ)]);
    public Coll WorkAxes { get; } = new([new WorkAxis("X Axis"), new WorkAxis("Y Axis"), new WorkAxis("Z Axis")]);
    public Coll WorkPoints { get; } = new([new WorkPoint("Center Point")]);
    public Parameters Parameters { get; }
    public FakeFactory? iPartFactory { get; set; }
    public bool IsiPartFactory => iPartFactory is not null;
    public FakeMember? iPartMember { get; set; }
    public bool IsiPartMember => iPartMember is not null;

    public PartDef(Document doc)
    {
        Document = doc;
        Sketches = new SketchColl(this);
        Features = new Features(this);
        Parameters = new Parameters(this);
    }

    public Coll SurfaceBodies => new(Box is null ? [] : [new Body(this)]);
    public MassProps MassProperties => new(Vol, Box is var (lo, hi) ? (lo + hi) * 0.5 : default);
    public Box RangeBox => new(Box!.Value.Lo, Box!.Value.Hi);
}

// ------------------------------------------------------------------------------------- assembly

/// <summary>Assembly-context view of a part entity: same shape, coordinates moved by the occurrence.</summary>
public sealed class Proxy(Occurrence occ, object native)
{
    public Occurrence ContainingOccurrence { get; } = occ;
    public object NativeObject { get; } = native;
    dynamic N => NativeObject;
    Matrix M => ContainingOccurrence.M;
    Point P(Point p) { var v = M.Apply(p.V); return new Point(v.X, v.Y, v.Z); }

    public int Type => NativeObject switch
    {
        Face => Fake.OT("FaceProxy"), Edge => Fake.OT("EdgeProxy"), Vertex => Fake.OT("VertexProxy"), WorkPlane => Fake.OT("WorkPlaneProxy"),
        _ => throw Fake.Fail("no proxy for this"),
    };
    public int SurfaceType => (int)N.SurfaceType;
    public int GeometryType => 5253;
    public bool IsParamReversed => false;
    public V3 Normal => M.Rotate(((Face)NativeObject).N);
    public Point PointOnFace => P((Point)N.PointOnFace);
    public Point Point => P((Point)N.Point);
    public Coll Vertices => new(((Coll)N.Vertices).L.Select(v => (object)new Proxy(ContainingOccurrence, v)));
    public Coll Edges => new(((Coll)N.Edges).L.Select(e => (object)new Proxy(ContainingOccurrence, e)));
    public Proxy StartVertex => new(ContainingOccurrence, N.StartVertex);
    public Proxy StopVertex => new(ContainingOccurrence, N.StopVertex);
    public object Geometry => NativeObject is Edge ? new LineSegment() : new PlaneGeom(PointOnFace, new Vector(Normal.X, Normal.Y, Normal.Z));
    public string Name => (string)N.Name;

    public PlaneGeom Plane
    {
        get
        {
            var plane = (PlaneGeom)N.Plane;
            var n = M.Rotate(plane.Normal.V);
            return new PlaneGeom(P(plane.RootPoint), new Vector(n.X, n.Y, n.Z));
        }
    }

    public Evaluator Evaluator
    {
        get
        {
            var corners = ((Coll)N.Vertices).L.Select(v => M.Apply(((Vertex)v).Point.V)).ToList();
            var lo = new V3(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Min(c => c.Z));
            var hi = new V3(corners.Max(c => c.X), corners.Max(c => c.Y), corners.Max(c => c.Z));
            return new Evaluator((double)N.Evaluator.Area, new Box(lo, hi), () => Normal);
        }
    }
}

public sealed class Descriptor(string path) { public string FullDocumentName { get; } = path; }

public sealed class Occurrence
{
    public int Type => Fake.OT("ComponentOccurrence");
    public int DefinitionDocumentType => Doc.DocumentType;
    public bool IsiPartMember => Definition is PartDef { IsiPartMember: true };
    public bool IsiAssemblyMember => Definition is AsmDef { IsiAssemblyMember: true };
    public void ChangeRowOfiPartMember(object row, object? custom = null) => Switch(((PartDef)Definition).iPartMember!, row);
    public void ChangeRowOfiAssemblyMember(object row, object? options = null) => Switch(((AsmDef)Definition).iAssemblyMember!, row);
    static void Switch(FakeMember m, object row) => m.Row = m.ParentFactory.Rows[Convert.ToInt32(row) - 1];
    public bool Visible => true;
    public bool Suppressed => false;
    public bool Grounded { get; set; }
    public string Name { get; }
    public Document Doc { get; }
    public object Definition => Doc.ComponentDefinition;
    public Descriptor ReferencedDocumentDescriptor { get; }
    public Coll SubOccurrences { get; } = new();
    public Matrix M;

    public Occurrence(Document doc, Matrix m, int index)
    {
        Doc = doc;
        M = m.Copy();
        Name = $"{Path.GetFileNameWithoutExtension(doc.FullFileName)}:{index}";
        ReferencedDocumentDescriptor = new Descriptor(doc.FullFileName);
    }

    public Matrix Transformation { get => M.Copy(); set => M = value.Copy(); }

    public Coll SurfaceBodies => new(((PartDef)Definition).SurfaceBodies.L.Select(b =>
        (object)new { Faces = new Coll(((Body)b).Faces.L.Select(f => (object)new Proxy(this, f))) }));

    public Box RangeBox
    {
        get
        {
            var (lo, hi) = ((PartDef)Definition).Box!.Value;
            var pts = (from x in new[] { lo.X, hi.X } from y in new[] { lo.Y, hi.Y } from z in new[] { lo.Z, hi.Z } select M.Apply(new V3(x, y, z))).ToList();
            return new Box(new V3(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Min(p => p.Z)), new V3(pts.Max(p => p.X), pts.Max(p => p.Y), pts.Max(p => p.Z)));
        }
    }

    public void CreateGeometryProxy(object native, out object proxy) => proxy = new Proxy(this, native);
}

public sealed class Constraint(string name, int type, Occurrence? one, Occurrence? two)
{
    public string Name { get; } = name;
    public int Type { get; } = type;
    public int HealthStatus { get; set; } = Fake.Healthy;
    public Occurrence? OccurrenceOne { get; } = one;
    public Occurrence? OccurrenceTwo { get; } = two;
}

public sealed class Constraints : Coll
{
    static (V3 P, V3 N) PlaneOf(object e) => e switch
    {
        WorkPlane w => (w.Plane.RootPoint.V, w.Plane.Normal.V),
        Proxy { NativeObject: WorkPlane } p => (p.Plane.RootPoint.V, p.Plane.Normal.V),
        Proxy p => (p.PointOnFace.V, p.Normal),
        _ => throw new COMException("The parameter is incorrect.", Fake.EInvalidArg),
    };

    Constraint Make(string kind, object e1, object e2, double offset, double facing)
    {
        foreach (var e in new[] { e1, e2 })    // a part entity is not valid in an assembly: Inventor wants its proxy
            if (e is not (Proxy or WorkPlane)) throw new COMException("The parameter is incorrect.", Fake.EInvalidArg);
        var o1 = (e1 as Proxy)?.ContainingOccurrence;
        var o2 = (e2 as Proxy)?.ContainingOccurrence;
        var c = new Constraint($"{kind}:{Count + 1}", Fake.OT($"{kind}Constraint"), o1, o2);
        var (p1, n1) = PlaneOf(e1);
        var (p2, n2) = PlaneOf(e2);
        var (mover, fixedP, fixedN, moveP, moveN) = (o2, p1, n1, p2, n2);
        if (mover is null || mover.Grounded) (mover, fixedP, fixedN, moveP, moveN) = (o1, p2, n2, p1, n1);
        if (mover is null || mover.Grounded || Math.Abs(fixedN.Dot(moveN) - facing) > 1e-6) c.HealthStatus = Fake.Inconsistent;
        else
        {
            var gap = (fixedP - moveP).Dot(fixedN) + offset;
            var m = mover.Transformation;
            m.Tr = m.Tr + fixedN * gap;
            mover.Transformation = m;
        }
        L.Add(c);
        return c;
    }

    public Constraint AddMateConstraint(object e1, object e2, double offset) => Make("Mate", e1, e2, offset, -1);
    public Constraint AddFlushConstraint(object e1, object e2, double offset) => Make("Flush", e1, e2, offset, 1);
}

public sealed class Occurrences(AsmDef asm) : Coll
{
    public override int Count => asm.Occs.Count;
    public new object Item(object key) => new Coll(asm.Occs).Item(key);
    public Coll AllLeafOccurrences => new(asm.Occs);

    /// <summary>Inventor generates (or reuses) the member file from the saved factory, then places it.</summary>
    Occurrence AddMember(string path, Matrix m, object row, bool part)
    {
        var factoryDoc = asm.Document.App.Docs.Concat(asm.Document.App.Library)
            .FirstOrDefault(d => d.FullFileName.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? throw Fake.Fail($"cannot open {path}");
        var factory = (part ? ((PartDef)factoryDoc.ComponentDefinition).iPartFactory : ((AsmDef)factoryDoc.ComponentDefinition).iAssemblyFactory)
                      ?? throw Fake.Fail("not a factory");
        var r = factory.Rows[Convert.ToInt32(row) - 1];
        var memberPath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), r.PartName + (part ? ".ipt" : ".iam"));
        var app = asm.Document.App;
        var doc = app.Docs.FirstOrDefault(d => d.FullFileName == memberPath);
        if (doc is null)
        {
            doc = new Document(app, part ? Fake.PartDoc : Fake.AsmDoc, Path.GetFileName(memberPath)) { FullFileName = memberPath };
            if (doc.ComponentDefinition is PartDef pd)
            {
                var src = (PartDef)factoryDoc.ComponentDefinition;
                (pd.Box, pd.Vol) = (src.Box, src.Vol);
                pd.iPartMember = new FakeMember(factory) { Row = r };
            }
            else ((AsmDef)doc.ComponentDefinition).iAssemblyMember = new FakeMember(factory) { Row = r };
            app.Docs.Add(doc);   // opened invisibly, like Inventor does for referenced files
        }
        var occ = new Occurrence(doc, m, 1 + asm.Occs.Count(o => ((Occurrence)o).Doc == doc));
        asm.Occs.Add(occ);
        return occ;
    }

    public Occurrence AddiPartMember(string path, Matrix m, object row) => AddMember(path, m, row, true);
    public Occurrence AddiAssemblyMember(string path, Matrix m, object row, object? options = null) => AddMember(path, m, row, false);

    public Occurrence Add(string path, Matrix m)
    {
        var doc = asm.Document.App.Docs.FirstOrDefault(d => d.FullFileName.Equals(path, StringComparison.OrdinalIgnoreCase))
                  ?? throw Fake.Fail($"cannot open {path}");
        var occ = new Occurrence(doc, m, 1 + asm.Occs.Count(o => ((Occurrence)o).Doc == doc));
        asm.Occs.Add(occ);
        return occ;
    }
}

public sealed class AsmDef
{
    public Document Document { get; }
    public readonly List<object> Occs = [];
    public Occurrences Occurrences { get; }
    public Constraints Constraints { get; } = new();
    public Parameters Parameters { get; } = new(null);
    public Coll WorkPlanes { get; } = new([new WorkPlane("YZ Plane", V3.AxisX), new WorkPlane("XZ Plane", V3.AxisY), new WorkPlane("XY Plane", V3.AxisZ)]);
    public Coll WorkAxes { get; } = new();
    public Coll WorkPoints { get; } = new();
    public Coll Sketches { get; } = new();
    public FakeFactory? iAssemblyFactory { get; set; }
    public bool IsiAssemblyFactory => iAssemblyFactory is not null;
    public FakeMember? iAssemblyMember { get; set; }
    public bool IsiAssemblyMember => iAssemblyMember is not null;
    public AsmDef(Document doc) { Document = doc; Occurrences = new Occurrences(this); }
}

// ------------------------------------------------------------------------------------- documents and application

public sealed class SelectSet : Coll
{
    public void Select(object o) => L.Add(o);
    public void Clear() => L.Clear();
}

public sealed class Units
{
    public int LengthUnits => 11269;
    public string GetStringFromType(int t) => "mm";
    public string GetStringFromValue(double value, string units) =>
        units == "mm" ? (value * 10).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " mm" : $"{value} {units}";
}

public sealed class Document
{
    public Application App { get; }
    public int DocumentType { get; }
    public string DisplayName { get; set; }
    public string FullFileName { get; set; } = "";
    public bool Dirty { get; set; }
    public bool IsModifiable { get; set; } = true;
    public SelectSet SelectSet { get; } = new();
    public object ComponentDefinition { get; }
    public Units UnitsOfMeasure { get; } = new();
    public object ActiveMaterial { get; } = new { DisplayName = "Steel, Mild" };
    public int Saves;

    public Document(Application app, int kind, string name)
    {
        App = app; DocumentType = kind; DisplayName = name;
        ComponentDefinition = kind == Fake.PartDoc ? new PartDef(this) : new AsmDef(this);
    }

    public Coll AllReferencedDocuments => new(ComponentDefinition is AsmDef a ? a.Occs.Select(o => (object)((Occurrence)o).Doc).Distinct() : []);
    public void Update() { }

    public void SaveAs(string path, bool copy)
    {
        if (File.Exists(path)) throw Fake.Fail("file exists");
        FullFileName = path;
        DisplayName = Path.GetFileName(path);
        File.WriteAllBytes(path, []);
    }

    public void Save2(bool dependents = true)
    {
        Saves++;
        Dirty = false;
        foreach (Document d in AllReferencedDocuments.L) d.Dirty = false;
    }

    public void Activate() => App.ActiveDocument = this;

    public void Close(bool skipSave = false)
    {
        App.Docs.Remove(this);
        if (FullFileName.Length > 0) App.Library.Add(this);   // still on disk: Documents.Open can bring it back
        if (App.ActiveDocument == this) App.ActiveDocument = App.Docs.LastOrDefault();
    }
}

public sealed class Transaction(Application app, string name)
{
    public readonly List<object> State = app.Snapshot();
    public string DisplayName => name;
    public void End() => app.Committed.Add(this);
    public void Abort() { app.Restore(State); app.Aborted.Add(name); }
}

public sealed class Camera(Application app)
{
    public int? ViewOrientationType { get; set; }
    public void Fit() { }
    public void Apply() => app.CameraMoves.Add(ViewOrientationType);
}

public sealed class View(Application app)
{
    public Camera Camera { get; } = new(app);
    public void Update() { }
    public void SaveAsBitmap(string path, int w, int h) => File.WriteAllBytes(path, Fake.Png);
}

public sealed class Application
{
    public readonly List<Document> Docs = [];
    public readonly List<Document> Library = [];   // closed documents that exist as files

    public Document Open(string path, bool visible = true)
    {
        var doc = Library.FirstOrDefault(d => d.FullFileName.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? throw Fake.Fail($"cannot open {path}");
        Library.Remove(doc);
        Docs.Add(doc);
        if (visible) ActiveDocument = doc;
        return doc;
    }
    public Document? ActiveDocument { get; set; }
    public Document? InPlace;
    public bool SilentOperation { get; set; }
    public bool MirrorSketches, HolesPositiveOutward;
    public readonly Dictionary<string, int> Counters = [];
    public readonly List<Transaction> Committed = [];
    public readonly List<string> Aborted = [];
    public readonly List<int?> CameraMoves = [];
    public string Workspace;

    public Application(string workspace)
    {
        Workspace = workspace;
        ActiveView = new View(this);
    }

    public Document? ActiveEditDocument => InPlace ?? ActiveDocument;
    public View ActiveView { get; }
    public Application Documents => this;
    public int Count => Docs.Count;
    public Document Item(int i) => Docs[i - 1];
    public Coll VisibleDocuments => new(Docs);

    public Document Add(int kind, string template = "", bool visible = true)
    {
        var n = 1 + Docs.Count(d => d.DocumentType == kind);
        var doc = new Document(this, kind, $"{(kind == Fake.PartDoc ? "Part" : "Assembly")}{n}");
        Docs.Add(doc);
        if (visible) ActiveDocument = doc;
        return doc;
    }

    public Application TransientGeometry => this;
    public Point CreatePoint(double x = 0, double y = 0, double z = 0) => new(x, y, z);
    public Point2d CreatePoint2d(double x = 0, double y = 0) => new(x, y);
    public Vector CreateVector(double x = 0, double y = 0, double z = 0) => new(x, y, z);
    public Matrix CreateMatrix() => new();

    public Application TransientObjects => this;
    public Coll CreateObjectCollection() => new();
    public Coll CreateEdgeCollection() => new();

    public object SoftwareVersion => new { DisplayName = "Autodesk Inventor Professional 2026 (fake)", DisplayVersion = "2026.3" };
    public object DesignProjectManager => new { ActiveDesignProject = new { Name = "Default", WorkspacePath = Workspace } };
    public Application FileManager => this;
    public string GetTemplateFile(int kind) => "Standard.ipt";

    public Application TransactionManager => this;
    public Transaction StartTransaction(object doc, string name) => new(this, name);
    public void UndoTransaction() { var t = Committed[^1]; Committed.RemoveAt(Committed.Count - 1); Restore(t.State); }

    // crude undo: remember every part's solid and every assembly's contents
    public List<object> Snapshot() => Docs.Select(d => d.ComponentDefinition switch
    {
        PartDef p => (object)(p, p.Box, p.Vol, p.FeatureList.ToList(), p.Sketches.L.ToList()),
        AsmDef a => (a, a.Occs.Select(o => ((Occurrence)o, ((Occurrence)o).Transformation)).ToList(), a.Constraints.L.ToList()),
        _ => throw new InvalidOperationException(),
    }).ToList();

    public void Restore(List<object> state)
    {
        foreach (var entry in state)
        {
            if (entry is ValueTuple<PartDef, (V3, V3)?, double, List<object>, List<object>> p)
            {
                var (d, box, vol, feats, sketches) = p;
                d.Box = box; d.Vol = vol;
                d.FeatureList.Clear(); d.FeatureList.AddRange(feats);
                d.Sketches.L.Clear(); d.Sketches.L.AddRange(sketches);
            }
            else if (entry is ValueTuple<AsmDef, List<(Occurrence, Matrix)>, List<object>> a)
            {
                var (d, occs, cons) = a;
                d.Occs.Clear();
                foreach (var (o, m) in occs) { d.Occs.Add(o); o.Transformation = m; }
                d.Constraints.L.Clear(); d.Constraints.L.AddRange(cons);
            }
        }
    }
}

// ------------------------------------------------------------------------------------- iParts and iAssemblies

public sealed class FakeCell(List<string> values, int i)
{
    public string Value { get => values[i]; set => values[i] = value; }
}

public sealed class FactoryColumn(int index, string heading, int key)
{
    public int Index { get; } = index;
    public string Heading { get; } = heading;
    public string DisplayHeading => Heading;
    public int Key { get; } = key;
}

public sealed class FactoryRow(FakeFactory factory, string member, string file, List<string> values)
{
    public List<string> V = values;
    public string MemberName { get; set; } = member;
    public string PartName { get; set; } = file;
    public string DocumentName { get => PartName; set => PartName = value; }
    public bool PartNameModifiable => true;
    public bool DocumentNameModifiable => true;
    public int Index => factory.Rows.IndexOf(this) + 1;
    public int Count => V.Count;
    public FakeCell Item(object column) => new(V, Convert.ToInt32(column) - 1);

    public FactoryRow Copy(string newMemberName = "")
    {
        var name = newMemberName.Length > 0 ? newMemberName : $"{MemberName}-{factory.Rows.Count + 1:00}";
        if (factory.Rows.Any(r => r.MemberName == name)) throw Fake.Fail($"member name {name} is already used");
        var row = new FactoryRow(factory, name, name, V.ToList());
        factory.Rows.Add(row);
        return row;
    }
}

/// <summary>Stands in for both iPartFactory and iAssemblyFactory (same shape in the API).</summary>
public sealed class FakeFactory
{
    public object Parent { get; }
    public readonly List<FactoryColumn> Cols;
    public readonly List<FactoryRow> Rows = [];
    public FactoryRow DefaultRow { get; set; }

    public FakeFactory(object parent, string[] headings, string[][] rows, int defaultRow = 1)
    {
        Parent = parent;
        Cols = headings.Select((h, i) => new FactoryColumn(i + 1, h, i == 0 ? 1 : 0)).ToList();
        foreach (var r in rows) Rows.Add(new FactoryRow(this, r[0], r[0], r.ToList()));
        DefaultRow = Rows[defaultRow - 1];
    }

    public Coll TableColumns => new(Cols);
    public Coll TableRows => new(Rows);
}

public sealed class FakeMember(FakeFactory factory)
{
    public FakeFactory ParentFactory { get; } = factory;
    public FactoryRow Row { get; set; } = null!;
}

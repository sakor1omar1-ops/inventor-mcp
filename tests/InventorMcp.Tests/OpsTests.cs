// Logic tests against the fake Inventor (see FakeInventor.cs for what that does and does not prove).
global using Obj = System.Collections.Generic.Dictionary<string, object?>;
using FakeInventor;
using InventorMcp;
using Xunit;

namespace InventorMcp.Tests;

public sealed class Env : IDisposable
{
    public readonly string Dir = Directory.CreateTempSubdirectory("inventor-mcp-test-").FullName;
    public readonly Application App;
    public readonly Session S;

    public Env()
    {
        App = new Application(Dir);
        S = new Session(() => App, _ => new Constants(Fake.Enums), Fake.Api);
    }

    public T Do<T>(Func<Session, T> fn) => S.Run(fn, 20);

    /// <summary>A new w x h x t part, base on XY, extruded +Z. Returns its top-face ref.</summary>
    public string Block(double w = 100, double h = 60, double t = 20)
    {
        Do(s => Ops.NewPart(s));
        Do(s => Ops.SketchFeature(s, "XY", [Rect(w, h)], "join", t));
        return TopRef();
    }

    public string TopRef(string? target = null, string normal = "+Z") =>
        (string)Faces(Do(s => Ops.Topology(s, target, normal: normal)))[0]["ref"]!;

    public PartDef Part => (PartDef)App.Docs.First(d => d.DocumentType == Fake.PartDoc).ComponentDefinition;

    public static Shape Rect(double w, double h, double x = 0, double y = 0, double angle = 0) =>
        new() { Type = "rectangle", Width = w, Height = h, Center = [x, y], Angle = angle };
    public static Shape Circle(double d, double x = 0, double y = 0) => new() { Type = "circle", Diameter = d, Center = [x, y] };
    public static Shape Slot(double length, double width, double x = 0, double y = 0, double angle = 0) =>
        new() { Type = "slot", Length = length, Width = width, Center = [x, y], Angle = angle };

    public static List<Obj> Faces(Obj topology) => (List<Obj>)topology["faces"]!;
    public static double Change(Obj result) => (double)((Obj)result["volume_mm3"]!)["change"]!;

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch (IOException) { }
    }
}

public class OpsTests
{
    static double CircleVolume(double d, double depth) => Math.PI * d * d / 4 * depth;

    static void Near(double expected, double actual, double tol = 0.1) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"expected {expected}, got {actual}");

    static InventorError Fails(Env env, Func<Session, object> fn, string contains)
    {
        var e = Assert.Throws<InventorError>(() => env.Do(fn));
        Assert.Contains(contains, e.Message);
        return e;
    }

    // ----------------------------------------------------------------------------- parts

    [Fact]
    public void BaseFeatureAndInspect()
    {
        using var env = new Env();
        var top = env.Block();
        var info = env.Do(s => Ops.Inspect(s));
        Assert.Equal(120000.0, (double)((Obj)info["mass"]!)["volume_mm3"]!);
        var feature = ((List<Obj>)info["features"]!)[0];
        Assert.Equal("Extrusion1", feature["name"]);
        Assert.Equal("ExtrudeFeature", feature["type"]);
        Assert.Equal("UpToDate", feature["health"]);
        var bbox = (Obj)((List<Obj>)info["bodies"]!)[0]["bbox_mm"]!;
        Assert.Equal([-50, -30, 0], (double[])bbox["min"]!);
        Assert.Equal([50, 30, 20], (double[])bbox["max"]!);
        var face = env.Do(s => Ops.Topology(s, ofFace: top));
        var extent = (Obj)((Obj)((Obj)face["face"]!)["frame"]!)["extent_mm"]!;
        Assert.Equal([-50, 50], (double[])extent["x"]!);
        Assert.Equal([-30, 30], (double[])extent["y"]!);
        var edges = (List<Obj>)face["edges"]!;
        Assert.Equal(4, edges.Count);
        Assert.Equal("line", edges[0]["curve"]);
    }

    [Fact]
    public void CutGoesIntoTheMaterialAndRefreshesTheFaceRef()
    {
        using var env = new Env();
        var top = env.Block();
        var outp = env.Do(s => Ops.SketchFeature(s, top, [Env.Circle(20, 10, 5)], "cut", 10.0));
        Assert.Equal("negative", outp["direction"]);
        Near(-CircleVolume(20, 10), Env.Change(outp));
        // the circle landed where the frame says, although the sketch has its own origin and axes
        var sketch = (Sketch)env.Part.Sketches.L[^1];
        var (centre, radius) = sketch.Circles[0];
        var model = sketch.SketchToModelSpace(centre).V;
        Near(1.0, model.X, 1e-9); Near(0.5, model.Y, 1e-9); Near(2.0, model.Z, 1e-9);
        Near(1.0, radius, 1e-9);
        // the old ref is refused, the returned one works
        Fails(env, s => Ops.SketchFeature(s, top, [Env.Circle(5)], "cut", 5.0), "stale");
        var again = env.Do(s => Ops.SketchFeature(s, (string)outp["face_ref"]!, [Env.Circle(5, -30)], "cut", 5.0));
        Near(-CircleVolume(5, 5), Env.Change(again));
    }

    [Fact]
    public void CutStillGoesInwardWhenTheSketchNormalIsFlipped()
    {
        using var env = new Env();
        var top = env.Block();
        env.App.MirrorSketches = true;   // Inventor's "positive" now points into the part
        var outp = env.Do(s => Ops.SketchFeature(s, top, [Env.Circle(20)], "cut", 10.0));
        Near(-CircleVolume(20, 10), Env.Change(outp));
        var boss = env.Do(s => Ops.SketchFeature(s, (string)outp["face_ref"]!, [Env.Circle(10, 30)], "join", 5.0));
        Near(CircleVolume(10, 5), Env.Change(boss));   // outward: nothing overlaps
        var bodies = (List<Obj>)env.Do(s => Ops.Inspect(s))["bodies"]!;
        Assert.Equal(25, ((double[])((Obj)bodies[0]["bbox_mm"]!)["max"]!)[2]);
    }

    [Fact]
    public void ThroughAllAndExplicitDirections()
    {
        using var env = new Env();
        var top = env.Block();
        var outp = env.Do(s => Ops.SketchFeature(s, top, [Env.Circle(10)], "cut", "through_all"));
        Near(-CircleVolume(10, 20), Env.Change(outp));
        Fails(env, s => Ops.SketchFeature(s, (string)outp["face_ref"]!, [Env.Circle(10)], "cut", 5.0, direction: "positive"), "no material");
        Assert.NotEmpty(env.App.Aborted);   // a failed cut must be rolled back
        Assert.Equal(2, env.Part.FeatureList.Count);
        Assert.Equal(2, env.Part.Sketches.Count);   // no stray sketch or feature
        Fails(env, s => Ops.SketchFeature(s, "XY", [Env.Rect(100, 60)], "join", "through_all"), "through_all");
    }

    [Fact]
    public void Shapes()
    {
        using var env = new Env();
        var top = env.Block();
        var slot = env.Do(s => Ops.SketchFeature(s, top, [Env.Slot(40, 10, angle: 30)], "cut", 2.0));
        Near(-(30 * 10 + Math.PI * 25) * 2, Env.Change(slot));
        var tri = env.Do(s => Ops.SketchFeature(s, (string)slot["face_ref"]!,
            [new Shape { Type = "polygon", Points = [[20, -20], [40, -20], [40, -10]] }], "cut", 1.0));
        Near(-100, Env.Change(tri));
        var rot = env.Do(s => Ops.SketchFeature(s, (string)tri["face_ref"]!, [Env.Rect(10, 4, -30, 0, 45)], "cut", 1.0));
        Near(-40, Env.Change(rot));
        var face = (string)rot["face_ref"]!;
        foreach (var (bad, text) in new (Shape[], string)[]
                 {
                     ([], "empty"), ([new Shape { Type = "star" }], "unknown shape"), ([new Shape { Type = "circle" }], "diameter"),
                     ([Env.Slot(5, 10)], "exceed"), ([new Shape { Type = "polygon", Points = [[0, 0], [1, 1]] }], "3 points"),
                 })
            Fails(env, s => Ops.SketchFeature(s, face, bad, "cut", 1.0), text);
    }

    [Fact]
    public void SlotEndsBulgeOutwardWhateverTheHandedness()
    {
        using var env = new Env();
        var slotVolume = -(30 * 10 + Math.PI * 25) * 2;
        var top = env.Block();
        env.App.MirrorSketches = true;   // sketch axes mirror the local frame
        var outp = env.Do(s => Ops.SketchFeature(s, top, [Env.Slot(40, 10, angle: 20)], "cut", 2.0));
        Near(slotVolume, Env.Change(outp));
        env.App.MirrorSketches = false;
        var bottom = env.TopRef(normal: "-Z");   // here the local frame itself is left-handed
        var frame = (Obj)((Obj)env.Do(s => Ops.Topology(s, ofFace: bottom))["face"]!)["frame"]!;
        Assert.Equal([1, 0, 0], (double[])frame["x_axis"]!);
        Assert.Equal([0, 1, 0], (double[])frame["y_axis"]!);
        outp = env.Do(s => Ops.SketchFeature(s, bottom, [Env.Slot(40, 10)], "cut", 2.0));
        Near(slotVolume, Env.Change(outp));
    }

    [Fact]
    public void FrameOverrides()
    {
        using var env = new Env();
        var top = env.Block();
        var outp = env.Do(s => Ops.SketchFeature(s, top, [Env.Circle(4, 10)], "cut", 1.0, origin: new double[] { -50, -30, 20 }, xAxis: "Y"));
        var frame = (Obj)outp["sketch_frame"]!;
        Assert.Equal([0, 1, 0], (double[])frame["x_axis"]!);
        Assert.Equal([-50, -30, 20], (double[])frame["origin_mm"]!);
        var sketch = (Sketch)env.Part.Sketches.L[^1];
        var model = sketch.SketchToModelSpace(sketch.Circles[0].C).V;
        Near(-5.0, model.X, 1e-9); Near(-2.0, model.Y, 1e-9); Near(2.0, model.Z, 1e-9);
        Fails(env, s => Ops.SketchFeature(s, (string)outp["face_ref"]!, [Env.Circle(4)], "cut", 1.0, xAxis: "Z"), "perpendicular");
    }

    [Fact]
    public void Holes()
    {
        using var env = new Env();
        var top = env.Block();
        var through = env.Do(s => Ops.Hole(s, top, [[-40, -20], [40, -20], [40, 20], [-40, 20]], 6));
        Assert.Equal(4, through["holes"]);
        Assert.Equal("into face", through["direction"]);
        Near(-4 * CircleVolume(6, 20), Env.Change(through));
        var blind = env.Do(s => Ops.Hole(s, (string)through["face_ref"]!, [[0, 0]], 8, 10.0));
        Near(-CircleVolume(8, 10), Env.Change(blind));
        var cbore = env.Do(s => Ops.Hole(s, (string)blind["face_ref"]!, [[20, 0]], 5.5, kind: "counterbore", cboreDiameterMm: 10, cboreDepthMm: 5.5));
        Assert.True(Env.Change(cbore) < -CircleVolume(5.5, 20));
        var tapped = env.Do(s => Ops.Hole(s, (string)cbore["face_ref"]!, [[-20, 0]], null, 12.0, thread: "M8x1.25", name: "TapM8"));
        Assert.Equal("TapM8", tapped["feature"]);
        Assert.True(Env.Change(tapped) < 0);
        Fails(env, s => Ops.Hole(s, (string)tapped["face_ref"]!, [[0, 10]], 5, kind: "counterbore"), "cbore_diameter_mm");
    }

    [Fact]
    public void HoleDirectionFallsBackWhenInventorMeansTheOtherWay()
    {
        using var env = new Env();
        var top = env.Block();
        env.App.HolesPositiveOutward = true;
        var outp = env.Do(s => Ops.Hole(s, top, [[0, 0]], 10));
        Assert.Equal("flipped", outp["direction"]);
        Near(-CircleVolume(10, 20), Env.Change(outp));
        Assert.Equal(["Extrusion1", "Hole2"], env.Part.FeatureList.Select(f => ((Feature)f).Name));   // the dud was removed
    }

    [Fact]
    public void EdgeTreatment()
    {
        using var env = new Env();
        var top = env.Block();
        List<string> Edges(string face) => ((List<Obj>)env.Do(s => Ops.Topology(s, ofFace: face))["edges"]!).Select(e => (string)e["ref"]!).ToList();
        var firstTwo = Edges(top).Take(2).ToList();
        var outp = env.Do(s => Ops.EdgeTreatment(s, "fillet", firstTwo, 5));
        Assert.True(Env.Change(outp) < 0);
        Assert.Equal("Fillet1", outp["feature"]);
        top = env.TopRef();
        var edges = Edges(top);
        Fails(env, s => Ops.EdgeTreatment(s, "chamfer", edges.Take(1).ToList(), 50), "marked it InError");
        Assert.Equal(["Extrusion1", "Fillet1"], env.Part.FeatureList.Select(f => ((Feature)f).Name));   // the sick chamfer was rolled back
        Fails(env, s => Ops.EdgeTreatment(s, "fillet", [top], 2), "not an edge");
    }

    [Fact]
    public void SketchNeedsAPlaneAndAnEditablePart()
    {
        using var env = new Env();
        var top = env.Block();
        var cylinder = env.S.Refs.Put(new Cylinder(), env.Part, brep: true);
        Fails(env, s => Ops.SketchFeature(s, cylinder, [Env.Circle(2)], "cut", 1.0), "cylinder face");
        env.App.ActiveDocument!.IsModifiable = false;
        Fails(env, s => Ops.SketchFeature(s, top, [Env.Circle(2)], "cut", 1.0), "read-only");
    }

    [Fact]
    public void ParametersUndoSave()
    {
        using var env = new Env();
        env.Do(s => Ops.NewPart(s, "Plate.ipt"));
        var doc = env.App.Docs[0];
        env.Do(s => Ops.SketchFeature(s, "XY", [Env.Rect(100, 60)], "join", 20.0, document: "Plate.ipt"));
        ((PartDef)doc.ComponentDefinition).Parameters.AddByExpression("Thickness", "20 mm", "mm");
        doc.Activate();
        var outp = env.Do(s => Ops.SetParameters(s, new Dictionary<string, object> { ["Thickness"] = 25.0 }));
        var change = (Obj)((Obj)outp["changed"]!)["Thickness"]!;
        Assert.Equal("20 mm", change["from"]);
        Assert.Equal("25 mm", change["to"]);
        Assert.Equal("25.000 mm", change["value"]);
        Assert.Equal(150000.0, (double)((Obj)env.Do(s => Ops.Inspect(s))["mass"]!)["volume_mm3"]!);
        Assert.Equal("user", ((List<Obj>)env.Do(s => Ops.Inspect(s))["parameters"]!)[0]["kind"]);
        env.Do(s => Ops.Undo(s));
        Assert.Equal(120000.0, (double)((Obj)env.Do(s => Ops.Inspect(s))["mass"]!)["volume_mm3"]!);
        Fails(env, s => Ops.SetParameters(s, new Dictionary<string, object> { ["Nope"] = 1.0 }), "no parameter 'Nope'");
        doc.Dirty = true;
        Assert.Equal(["Plate.ipt"], (List<string>)env.Do(s => Ops.Save(s))["saved"]!);
        Assert.Equal(1, doc.Saves);
        Fails(env, s => Ops.NewPart(s, "Plate.ipt"), "already exists");
    }

    // ----------------------------------------------------------------------------- assemblies

    /// <summary>Assembly with Base.ipt (grounded, turned 90 degrees about Z and moved) and one Lid.ipt above it.</summary>
    static (string Base, string Lid) Assembly(Env env)
    {
        var asm = env.App.Add(Fake.AsmDoc);
        asm.FullFileName = Path.Combine(env.Dir, "Top.iam");
        foreach (var name in new[] { "Base.ipt", "Lid.ipt" })
        {
            var doc = (string)env.Do(s => Ops.NewPart(s, name))["document"]!;
            env.Do(s => Ops.SketchFeature(s, "XY", [Env.Rect(100, 60)], "join", 20.0, document: doc));
        }
        var b = (string)env.Do(s => Ops.PlaceComponent(s, "Base.ipt", [100, 0, 0], grounded: true))["component"]!;
        var occ = (Occurrence)((AsmDef)env.App.ActiveDocument!.ComponentDefinition).Occs[0];
        occ.Transformation = new Matrix([new V3(0, -1, 0), new V3(1, 0, 0), new V3(0, 0, 1)], new V3(10, 0, 0));
        var lid = (string)env.Do(s => Ops.PlaceComponent(s, "Lid.ipt", [0, 0, 300]))["component"]!;
        return (b, lid);
    }

    [Fact]
    public void PlaceAndInspectAssembly()
    {
        using var env = new Env();
        var (b, lid) = Assembly(env);
        Assert.Equal(("Base:1", "Lid:1"), (b, lid));
        var components = (List<Obj>)env.Do(s => Ops.Inspect(s))["components"]!;
        Assert.Equal(["Base:1", "Lid:1"], components.Select(c => (string)c["name"]!));
        Assert.Equal(true, components[0]["grounded"]);
        Assert.Equal([0, 0, 300], (double[])components[1]["position_mm"]!);
        Assert.Equal("assembly", ((Obj)env.Do(s => Ops.Status(s))["active_document"]!)["kind"]);
        Fails(env, s => Ops.PlaceComponent(s, "Missing.ipt"), "neither an existing file");
    }

    [Fact]
    public void SelectedFaceInAssemblyIsCutInItsPart()
    {
        using var env = new Env();
        Assembly(env);
        var asm = env.App.ActiveDocument!;
        var occ = (Occurrence)((AsmDef)asm.ComponentDefinition).Occs[0];
        // the part's +X side face; after the 90 degree turn it faces +Y in the assembly
        var side = ((dynamic)occ.SurfaceBodies.Item(1)).Faces.L as List<object>;
        asm.SelectSet.Select(side!.Cast<Proxy>().First(f => ((Face)f.NativeObject).N == V3.AxisX));
        var item = ((List<Obj>)env.Do(s => Ops.Selection(s))["items"]!)[0];
        Assert.Equal("sel1", item["ref"]);
        Assert.Equal("Base:1", item["component"]);
        Assert.Equal("Base.ipt", item["part_file"]);
        Assert.Equal([0, 1, 0], (double[])item["normal"]!);
        Assert.Equal([100, 50, 10], (double[])item["center_mm"]!);
        var frame = (Obj)item["frame"]!;
        Assert.Equal([1, 0, 0], (double[])frame["x_axis"]!);
        Assert.Equal([0, 0, 1], (double[])frame["y_axis"]!);
        var extent = (Obj)frame["extent_mm"]!;
        Assert.Equal([-30, 30], (double[])extent["x"]!);
        Assert.Equal([-10, 10], (double[])extent["y"]!);

        var outp = env.Do(s => Ops.SketchFeature(s, "sel1", [Env.Circle(8, 10, 5)], "cut", 4.0));
        Assert.Equal("Base.ipt", outp["part"]);
        Assert.Equal("assembly", ((Obj)outp["sketch_frame"]!)["coordinates"]);
        Near(-CircleVolume(8, 4), Env.Change(outp));
        // assembly point (110, 50, 15) mm is part point (50, -10, 15) mm for that transform
        var part = (PartDef)occ.Definition;
        var sketch = (Sketch)part.Sketches.L[^1];
        var model = sketch.SketchToModelSpace(sketch.Circles[0].C).V;
        Near(5.0, model.X, 1e-9); Near(-1.0, model.Y, 1e-9); Near(1.5, model.Z, 1e-9);
        // the refreshed ref is again an assembly-context proxy on the same component
        Assert.Same(occ, ((Proxy)env.S.Refs.Get((string)outp["face_ref"]!)!.Obj).ContainingOccurrence);
    }

    [Fact]
    public void SharedPartWarning()
    {
        using var env = new Env();
        Assembly(env);
        env.Do(s => Ops.PlaceComponent(s, "Base.ipt", [0, 200, 0]));
        var top = env.TopRef("Base:2");
        var outp = env.Do(s => Ops.SketchFeature(s, top, [Env.Circle(8)], "cut", 4.0));
        Assert.Contains("used by 2 components", ((List<string>)outp["warnings"]!)[0]);
    }

    [Fact]
    public void Constraints()
    {
        using var env = new Env();
        var (b, lid) = Assembly(env);
        var top = env.TopRef(b);
        var bottom = env.TopRef(lid, "-Z");
        var outp = env.Do(s => Ops.Constrain(s, "mate", top, bottom, offsetMm: 2));
        var moved = (Obj)outp["components"]!;
        Assert.Equal([0, 0, 22], (double[])((Obj)moved["Lid:1"]!)["position_mm"]!);   // lid sits 2 mm above the base's top
        Assert.Equal(278.0, ((Obj)moved["Lid:1"]!)["moved_mm"]);
        Assert.Equal(0.0, ((Obj)moved["Base:1"]!)["moved_mm"]);                          // grounded
        var flush = env.Do(s => Ops.Constrain(s, "flush", $"{b}/YZ", $"{lid}/XZ"));     // base is turned: its YZ plane faces +Y
        Assert.Equal("Flush:2", flush["constraint"]);
        Assert.Equal(["MateConstraint", "FlushConstraint"],
            ((List<Obj>)env.Do(s => Ops.Inspect(s))["constraints"]!).Select(c => (string)c["type"]!));
        // a constraint Inventor accepts but cannot solve is reported and rolled back
        Fails(env, s => Ops.Constrain(s, "mate", $"{b}/XY", $"{lid}/XY"), "marked it Inconsistent");
        Assert.Equal(2, ((AsmDef)env.App.ActiveDocument!.ComponentDefinition).Constraints.Count);
        // geometry taken inside the part document is refused with a way forward
        var native = env.TopRef("Lid.ipt");
        Fails(env, s => Ops.Constrain(s, "mate", top, native), "inside a part");
    }

    [Fact]
    public void InPlaceEditAndWrongContext()
    {
        using var env = new Env();
        var (b, _) = Assembly(env);
        Fails(env, s => Ops.SketchFeature(s, "XY", [Env.Rect(100, 60)], "cut", 1.0), "needs a part");
        Fails(env, s => Ops.Topology(s), "Pass target");
        var outp = env.Do(s => Ops.SketchFeature(s, $"{b}/XY", [Env.Circle(10)], "cut", 5.0));
        Assert.Equal("Base.ipt", outp["part"]);
        Assert.Equal("positive", outp["direction"]);   // work plane: the side with material
        env.App.InPlace = env.App.Docs[1];             // the user double-clicked the part
        Assert.Equal("Base.ipt", ((Obj)env.Do(s => Ops.Status(s))["editing_in_place"]!)["name"]);
        Assert.StartsWith("part Base.ipt", (string)env.Do(s => Ops.Topology(s, normal: "+Z"))["of"]!);
        var e = Fails(env, s => Ops.Topology(s, "Nope:1"), "matches 'Nope:1'");
        Assert.Contains("Top-level components: [Base:1, Lid:1]", e.Message);
    }

    // ----------------------------------------------------------------------------- scripting, lookup, plumbing

    [Fact]
    public void RunCSharp()
    {
        using var env = new Env();
        var top = env.Block();
        var outp = env.Do(s => Script.Run(s, "print(\"bodies \" + cd.SurfaceBodies.Count); return new { v = (double)cd.MassProperties.Volume, p = tg.CreatePoint(1, 2, 3) };", false));
        Assert.Equal("bodies 1", outp["printed"]);
        var result = (Dictionary<string, object?>)outp["result"]!;
        Assert.Equal(120.0, result["v"]);
        Assert.Equal([1.0, 2.0, 3.0], (double[])result["p"]!);

        var before = env.Part.FeatureList.Count;
        var e = Fails(env, s => Script.Run(s,
            "var f = refs.Count;\nvar sk = cd.Sketches.Add(cd.WorkPlanes.Item(3));\nprint(\"half way\");\nthrow new InvalidOperationException(\"boom\");", false),
            "rolled back");
        Assert.Contains("InvalidOperationException: boom", e.Message);
        Assert.Contains("half way", e.Message);
        Assert.Contains("line 4", e.Message);
        Assert.Equal(before, env.Part.FeatureList.Count);
        Assert.Equal(1, env.Part.Sketches.Count);         // the sketch it added was undone with the rest
        Assert.False(env.App.SilentOperation);            // the user's dialog setting must be restored
        Fails(env, s => Script.Run(s, "var y = 1;\nvar x = = 1;", false), "line 2");

        // a read-only script adds no undo step and keeps refs alive
        top = env.TopRef();
        var steps = env.App.Committed.Count;
        var ro = env.Do(s => Script.Run(s, "return doc.DisplayName;", true));
        Assert.Equal("Part1", ro["result"]);
        Assert.Equal(steps, env.App.Committed.Count);
        env.Do(s => Ops.SketchFeature(s, top, [Env.Circle(4, -40, 20)], "cut", 1.0));
        // helpers in scripts: K, items(), mm(), resolve()
        var helpers = env.Do(s => Script.Run(s,
            "return new object[] { K[\"kCutOperation\"], ((List<dynamic>)items(cd.WorkPlanes)).Count, mm(25), ((dynamic)resolve(\"XY\")).Name };", true));
        Assert.Equal([20482, 3, 2.5, "XY Plane"], (List<object?>)helpers["result"]!);
    }

    [Fact]
    public void ApiLookup()
    {
        using var env = new Env();
        var outp = env.Do(s => Ops.ApiLookup(s, "extrudefeatures"));
        Assert.Equal("ExtrudeFeatures", outp["type"]);
        Assert.Equal([
            "AddByDistanceExtent(Profile: Profile, [TaperAngle: Double]) -> ExtrudeFeature  -- Creates a new ExtrudeFeature.",
            "Count: Long  [read-only]  -- Number of items.",
            "CreateExtrudeDefinition(Profile: Profile, Operation: PartFeatureOperationEnum) -> ExtrudeDefinition",
            "Item(Index: Variant): ExtrudeFeature  [read-only]  -- Returns the specified object.",
            "Name: String",
        ], (List<string>)outp["members"]!);
        Assert.StartsWith("AddByDistanceExtent(", ((List<string>)env.Do(s => Ops.ApiLookup(s, "ExtrudeFeatures.add"))["members"]!)[0]);
        Assert.Equal(20482, ((Dictionary<string, int>)env.Do(s => Ops.ApiLookup(s, "PartFeatureOperationEnum"))["constants"]!)["kCutOperation"]);
        Assert.Equal(["AddByDistanceExtent: on ExtrudeFeatures"], (List<string>)env.Do(s => Ops.ApiLookup(s, "distance"))["members"]!);
        Assert.Contains("PartFeatureOperationEnum.kCutOperation = 20482", (List<string>)env.Do(s => Ops.ApiLookup(s, "kcut"))["constants"]!);
    }

    [Fact]
    public void SessionReportsBusyAndTimeouts()
    {
        using var env = new Env();
        var e = Assert.Throws<InventorError>(() => env.S.Run(s => { Thread.Sleep(400); return 0; }, 0.05));
        Assert.Contains("did not answer within 0 s", e.Message);
        Assert.Contains("still working on the previous request", Assert.Throws<InventorError>(() => env.S.Run(Ops.Status)).Message);
        Thread.Sleep(500);
        Assert.Equal(true, env.S.Run(Ops.Status)["connected"]);
    }

    [Fact]
    public void ComErrorsAreTranslatedAndALostInventorReconnects()
    {
        using var env = new Env();
        Assert.Contains("Inventor is busy", Errors.Describe(new System.Runtime.InteropServices.COMException("Call was rejected by callee.", unchecked((int)0x80010001))));
        var fail = Errors.Describe(Fake.Fail("The profile is open"));
        Assert.Contains("E_FAIL", fail);
        Assert.Contains("profile is open", fail);
        Assert.Contains("E_INVALIDARG", Errors.Describe(new ArgumentException("The parameter is incorrect.") { HResult = Fake.EInvalidArg }));
        var lost = Assert.Throws<InventorError>(() => env.S.Run<int>(s =>
            throw new System.Runtime.InteropServices.COMException("The RPC server is unavailable.", unchecked((int)0x800706BA))));
        Assert.Contains("Lost the connection", lost.Message);
        Assert.Null(env.S.App);
        Assert.Equal(true, env.S.Run(Ops.Status)["connected"]);   // attaches again on the next call
        Fails(env, s => Ops.Selection(s), "No document is open");
    }

    [Fact]
    public void SelectionHintAndScreenshot()
    {
        using var env = new Env();
        env.Block();
        Assert.Contains("Select Faces and Edges", (string)env.Do(s => Ops.Selection(s))["hint"]!);
        Assert.Equal(Fake.Png, env.Do(s => Ops.Screenshot(s)));
        Assert.Empty(env.App.CameraMoves);
        env.Do(s => Ops.Screenshot(s, "iso"));
        Assert.Equal([10759], env.App.CameraMoves.Cast<int>());
        Fails(env, s => Ops.Screenshot(s, "sideways"), "view must be");
    }

    [Fact]
    public void SelfTestPassesAndCleansUp()
    {
        using var env = new Env();
        var userDoc = env.App.Add(Fake.PartDoc);
        var report = env.Do(SelfTests.RunAll);
        var failed = ((List<Obj>)report["steps"]!).Where(st => !(bool)st["ok"]!).Select(st => $"{st["step"]}: {st["error"]}").ToList();
        Assert.Empty(failed);
        Assert.Equal(19, report["passed"]);
        Assert.Equal([userDoc], env.App.Docs);   // only the user's own document may remain
        Assert.Same(userDoc, env.App.ActiveDocument);
    }
}

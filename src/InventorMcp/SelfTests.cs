using static InventorMcp.Com;

namespace InventorMcp;

/// <summary>
/// Live check against the user's Inventor. Builds a scratch part and assembly in a temp folder, compares every
/// result with the number geometry says it must be, then closes them without saving. This is the only place the
/// real COM calls get exercised, so each step reports on its own instead of stopping at the first failure.
/// </summary>
public static class SelfTests
{
    static void Near(double actual, double expected, string what, double rel = 0.01)
    {
        if (Math.Abs(actual - expected) > Math.Max(Math.Abs(expected) * rel, 0.5))
            throw new InventorError($"{what}: expected {expected:0.0}, got {actual:0.0}");
    }

    static double Delta(Obj result) => (double)((Obj)result["volume_mm3"]!)["change"]!;

    static string Change(Obj result, double? expected, string what)
    {
        var delta = Delta(result);
        if (expected is double e) Near(delta, e, what);
        else if (delta >= 0) throw new InventorError($"{what}: volume did not drop ({delta})");
        return $"{result["feature"]}: {delta:+0.0;-0.0} mm3 ({result.GetValueOrDefault("direction") ?? "-"})";
    }

    public static Obj RunAll(Session s)
    {
        var app = s.App!;
        var k = s.K;
        var steps = new List<Obj>();
        var made = new List<object>();   // documents this test created, newest last
        var original = (object?)app.ActiveDocument;
        var folder = Directory.CreateTempSubdirectory("inventor-mcp-selftest-").FullName;
        string partPath = "";
        object? partDoc = null, asmDoc = null;
        string asmA = "", asmB = "";
        double before = 0;

        bool Step(string name, Func<object?> fn)
        {
            try
            {
                var detail = fn();
                var entry = new Obj { ["step"] = name, ["ok"] = true };
                if (detail is not null) entry["detail"] = detail;
                steps.Add(entry);
                return true;
            }
            catch (Exception e)
            {
                var text = e is InventorError ? e.Message : Failed(e) ? Errors.Describe(e) : $"{e.GetType().Name}: {e.Message}";
                steps.Add(new Obj { ["step"] = name, ["ok"] = false, ["error"] = text.Length > 700 ? text[..700] : text });
                return false;
            }
        }

        string Top() => (string)((List<Obj>)Ops.Topology(s, partPath, normal: "+Z")["faces"]!)[0]["ref"]!;
        dynamic PartCdef() => ((dynamic)partDoc!).ComponentDefinition;
        static Shape Circle(double x, double y, double d) => new() { Type = "circle", Center = [x, y], Diameter = d };

        try
        {
            Step("connect", () => Ops.Status(s).GetValueOrDefault("inventor"));
            Step("enum constants from the type library", () =>
            {
                if (k["kPartDocumentObject"] != 12290 || k["kCutOperation"] != 20482)
                    throw new InventorError("enum values differ from the documented ones");
                return $"{k.Count} constants" + (k.Count < 200 ? " (fallback table only: type library not readable)" : "");
            });
            if (Step("new part saved to a temp folder", () =>
                {
                    partPath = (string)Ops.NewPart(s, "SelfTestBlock.ipt", folder, null, true)["document"]!;
                    partDoc = Ops.FindDocument(s, partPath);
                    made.Add(partDoc!);
                    return partPath;
                })
                && Step("base block (join on XY)", () => Change(Ops.SketchFeature(s, "XY",
                    [new Shape { Type = "rectangle", Width = 100, Height = 60 }], "join", 20.0, document: partPath), 120000, "100 x 60 x 20 block")))
            {
                Step("find the top face and its frame", () =>
                {
                    var info = Ops.Topology(s, ofFace: Top());
                    var face = (Obj)info["face"]!;
                    Near((double)face["area_mm2"]!, 6000, "top face area");
                    var extent = (Obj)((Obj)face["frame"]!)["extent_mm"]!;
                    var got = ((double[])extent["x"]!).Concat((double[])extent["y"]!).ToArray();
                    double[] want = [-50, 50, -30, 30];
                    for (int i = 0; i < 4; i++) Near(got[i], want[i], "top face extent", 0.001);
                    return $"{((List<Obj>)info["edges"]!).Count} edges, frame x=[{string.Join(", ", (double[])((Obj)face["frame"]!)["x_axis"]!)}]";
                });
                Step("pocket: 20 mm circle, 10 deep", () => Change(Ops.SketchFeature(s, Top(), [Circle(10, 5, 20)], "cut", 10.0),
                    -Math.PI * 100 * 10, "pocket"));
                Step("two 8 mm through holes", () => Change(Ops.Hole(s, Top(), [[-30, 0], [35, -15]], 8, "through_all"),
                    -2 * Math.PI * 16 * 20, "holes"));
                Step("slot 30 x 8, 5 deep", () => Change(Ops.SketchFeature(s, Top(),
                    [new Shape { Type = "slot", Center = [-20, 20], Length = 30, Width = 8 }], "cut", 5.0), -(22 * 8 + Math.PI * 16) * 5, "slot"));
                Step("tapped hole M6x1, 10 deep", () => Change(Ops.Hole(s, Top(), [[35, 15]], null, 10.0, thread: "M6x1"), null, "tapped hole"));
                Step("fillet two outer edges, R3", () =>
                {
                    var edges = ((List<Obj>)Ops.Topology(s, ofFace: Top())["edges"]!)
                        .Where(e => (string?)e["curve"] == "line" && (double)(e.GetValueOrDefault("length_mm") ?? 0.0) >= 59)
                        .Select(e => (string)e["ref"]!).ToList();
                    if (edges.Count < 2)
                        throw new InventorError($"expected the 4 outer edges of the top face, found {edges.Count} long straight edges");
                    return Change(Ops.EdgeTreatment(s, "fillet", edges.Take(2).ToList(), 3), null, "fillet");
                });
                Step("user parameter", () =>
                {
                    PartCdef().Parameters.UserParameters.AddByExpression("SelfTestGap", "12 mm", "mm");
                    var outp = Ops.SetParameters(s, new Dictionary<string, object> { ["SelfTestGap"] = 15.0 }, partPath);
                    var change = (Obj)((Obj)outp["changed"]!)["SelfTestGap"]!;
                    if (!((string)change["to"]!).Contains("15")) throw new InventorError($"parameter not updated: {change["to"]}");
                    return $"{change["from"]} -> {change["to"]}";
                });
                Step("screenshot", () =>
                {
                    var png = Ops.Screenshot(s, "iso");
                    if (png.Length < 8 || png[0] != 0x89 || png[1] != (byte)'P') throw new InventorError("Inventor did not write a PNG");
                    return $"{png.Length / 1024} kB PNG";
                });
                Step("feature health", () =>
                {
                    var feats = (List<Obj>)Ops.Inspect(s, partPath)["features"]!;
                    var sick = feats.Where(f => (string)f["health"]! is not ("UpToDate" or "unknown")).Select(f => $"{f["name"]} ({f["health"]})").ToList();
                    if (sick.Count > 0) throw new InventorError($"unhealthy features: {string.Join(", ", sick)}");
                    return $"{feats.Count} features, all up to date";
                });
                if (Step("assembly with two copies of the block", () =>
                    {
                        asmDoc = app.Documents.Add(k["kAssemblyDocumentObject"], app.FileManager.GetTemplateFile(k["kAssemblyDocumentObject"]), true);
                        made.Add(asmDoc!);
                        asmA = (string)Ops.PlaceComponent(s, partPath, [0, 0, 0], grounded: true)["component"]!;
                        asmB = (string)Ops.PlaceComponent(s, partPath, [0, 0, 300])["component"]!;
                        return $"{asmA}, {asmB}";
                    }))
                {
                    Step("mate the second block onto the first", () =>
                    {
                        var upper = (string)((List<Obj>)Ops.Topology(s, asmA, normal: "+Z")["faces"]!)[0]["ref"]!;
                        var lower = (string)((List<Obj>)Ops.Topology(s, asmB, normal: "-Z")["faces"]!)[0]["ref"]!;
                        var moved = (Obj)((Obj)Ops.Constrain(s, "mate", upper, lower)["components"]!)[asmB]!;
                        Near(((double[])moved["position_mm"]!)[2], 20, "height of the second block after the mate");
                        return $"{asmB} moved {moved["moved_mm"]} mm";
                    });
                    if (Step("cut on a selected face inside the assembly", () =>
                        {
                            var face = (string)((List<Obj>)Ops.Topology(s, asmA, normal: "+Z")["faces"]!)[0]["ref"]!;
                            dynamic picked = ((dynamic)asmDoc!).SelectSet;
                            picked.Clear();
                            picked.Select(s.Refs.Get(face)!.Obj);
                            var item = ((List<Obj>)Ops.Selection(s)["items"]!)[0];
                            if ((string?)item["type"] != "Face" || (string?)item.GetValueOrDefault("component") != asmA)
                                throw new InventorError($"selection came back as {item["type"]} on {item.GetValueOrDefault("component")}");
                            before = Ops.Volume(PartCdef()) * 1000;
                            var outp = Ops.SketchFeature(s, "sel1", [Circle(-40, -20, 6)], "cut", 3.0);
                            if (outp.GetValueOrDefault("warnings") is not List<string> w || !w.Any(x => x.Contains("2 components")))
                                throw new InventorError("no warning that the part file is used by two components");
                            return Change(outp, -Math.PI * 9 * 3, "cut on a selected face inside the assembly");
                        }))
                        Step("undo reverts that cut in the part", () =>
                        {
                            Ops.Undo(s);
                            Near(Ops.Volume(PartCdef()) * 1000, before, "part volume after undoing the assembly-context cut", 0.0005);
                            return "one undo restored the part";
                        });
                    Step("run a C# snippet", () =>
                    {
                        var result = Script.Run(s, "return new object[] { doc.DisplayName, (int)cd.Occurrences.Count };", readOnly: true)["result"];
                        if (result is not List<object?> { Count: 2 } list || Convert.ToInt32(list[1]) != 2)
                            throw new InventorError("unexpected script result");
                        return $"[{list[0]}, {list[1]}]";
                    });
                }
            }
            Step("API lookup from the type library", () =>
            {
                var members = (List<string>)Ops.ApiLookup(s, "ExtrudeFeatures")["members"]!;
                var hit = members.FirstOrDefault(m => m.StartsWith("CreateExtrudeDefinition("))
                    ?? throw new InventorError($"CreateExtrudeDefinition not found among {members.Count} members");
                return hit.Length > 160 ? hit[..160] : hit;
            });
        }
        finally
        {
            for (int i = made.Count - 1; i >= 0; i--) { var d = made[i]; TryDo(() => ((dynamic)d).Close(true)); }   // assembly first; true = skip save
            if (original is not null) TryDo(() => ((dynamic)original).Activate());
            TryDo(() => Directory.Delete(folder, true));
            s.Refs.GeometryChanged();
        }

        var failed = steps.Where(x => !(bool)x["ok"]!).Select(x => (string)x["step"]!).ToList();
        return new Obj
        {
            ["passed"] = steps.Count - failed.Count, ["failed"] = failed.Count, ["steps"] = steps,
            ["summary"] = failed.Count == 0 ? "All checks passed against this Inventor."
                : $"Failing steps: {string.Join("; ", failed)}. The other tools are unaffected; for a failing operation use " +
                  "inventor_run_csharp, and report these lines to whoever maintains the bridge.",
            ["cleanup"] = "scratch documents were closed without saving",
        };
    }
}

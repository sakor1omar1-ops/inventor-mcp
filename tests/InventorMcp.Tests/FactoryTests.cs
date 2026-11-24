// iPart / iAssembly tools against the fake Inventor.
using FakeInventor;
using Xunit;

namespace InventorMcp.Tests;

public class FactoryTests
{
    static readonly string[] Headings = ["Member", "Part Number", "Length [Parameter]", "Material"];

    /// <summary>A saved iPart factory Spacer.ipt with three sizes, the middle one default, plus an empty assembly.</summary>
    static (Document Factory, Document Asm) Setup(Env env)
    {
        var path = (string)env.Do(s => Ops.NewPart(s, "Spacer.ipt"))["document"]!;
        env.Do(s => Ops.SketchFeature(s, "XY", [Env.Circle(30)], "join", 20.0, document: path));
        var doc = env.App.Docs.Single(d => d.FullFileName == path);
        var cdef = (PartDef)doc.ComponentDefinition;
        cdef.iPartFactory = new FakeFactory(cdef, Headings,
        [
            ["Spacer-010", "SP-010", "10 mm", "Steel"],
            ["Spacer-020", "SP-020", "20 mm", "Steel"],
            ["Spacer-030", "SP-030", "30 mm", "Aluminium"],
        ], defaultRow: 2);
        var asm = env.App.Add(Fake.AsmDoc);
        asm.FullFileName = Path.Combine(env.Dir, "Frame.iam");
        return (doc, asm);
    }


    [Fact]
    public void ReadsTheTableWithKeysDefaultsAndFilter()
    {
        using var env = new Env();
        Setup(env);
        var table = env.Do(s => Ops.FactoryTable(s, "Spacer.ipt"));
        Assert.Equal("ipart", table["kind"]);
        Assert.Equal(2, table["default_row"]);
        var columns = (List<Obj>)table["columns"]!;
        Assert.Equal(Headings, columns.Select(c => (string)c["heading"]!));
        Assert.Equal(1, columns[0]["key"]);
        var rows = (List<Obj>)table["rows"]!;
        Assert.Equal(3, rows.Count);
        Assert.Equal("30 mm", ((Obj)rows[2]["values"]!)["Length [Parameter]"]);
        var filtered = env.Do(s => Ops.FactoryTable(s, "Spacer.ipt", filter: "alumin"));
        Assert.Equal(["Spacer-030"], ((List<Obj>)filtered["rows"]!).Select(r => (string)r["member"]!));
        var paged = env.Do(s => Ops.FactoryTable(s, "Spacer.ipt", offset: 1, limit: 1));
        Assert.Equal("Spacer-020", ((List<Obj>)paged["rows"]!)[0]["member"]);
        Assert.Equal(2, paged["next_offset"]);
    }

    [Fact]
    public void AddsAMemberByCopyingTheClosestRow()
    {
        using var env = new Env();
        Setup(env);
        var outp = env.Do(s => Ops.FactoryAddMember(s, "Spacer.ipt",
            new Dictionary<string, string> { ["Length"] = "45 mm", ["Part Number"] = "SP-045" }, "Spacer-030", "Spacer-045"));
        Assert.Equal(4, outp["row"]);
        Assert.Equal(3, outp["copied_from_row"]);
        var values = (Obj)outp["values"]!;
        Assert.Equal("45 mm", values["Length [Parameter]"]);    // matched "Length" to "Length [Parameter]"
        Assert.Equal("SP-045", values["Part Number"]);
        Assert.Equal("Aluminium", values["Material"]);          // untouched cells come from the copied row
        // every heading is checked before anything changes
        var e = Assert.Throws<InventorError>(() => env.Do(s => Ops.FactoryAddMember(s, "Spacer.ipt",
            new Dictionary<string, string> { ["Length"] = "50 mm", ["Colour"] = "red" })));
        Assert.Contains("no column 'Colour'", e.Message);
        Assert.Contains("Part Number", e.Message);
        Assert.Equal(4, (int)env.Do(s => Ops.FactoryTable(s, "Spacer.ipt"))["rows_total"]!);
        e = Assert.Throws<InventorError>(() => env.Do(s => Ops.FactoryAddMember(s, "Spacer.ipt",
            new Dictionary<string, string> { ["Length"] = "50 mm" }, "Spacer-999")));
        Assert.Contains("No row named 'Spacer-999'", e.Message);
    }

    [Fact]
    public void PlacesChangesAndInspectsMembers()
    {
        using var env = new Env();
        var (factory, asm) = Setup(env);
        asm.Activate();
        var placed = env.Do(s => Ops.PlaceMember(s, "Spacer.ipt", "Spacer-010", [0, 0, 50], grounded: true));
        Assert.Equal("Spacer-010:1", placed["component"]);
        Assert.Equal(1, placed["row"]);
        Assert.Equal("Spacer-010", placed["ipart_member"]);
        Assert.False(placed.ContainsKey("warnings"));
        var byDefault = env.Do(s => Ops.PlaceMember(s, factory.FullFileName));
        Assert.Equal("Spacer-020:1", byDefault["component"]);   // the default row

        var change = env.Do(s => Ops.ChangeMember(s, "Spacer-010:1", 3.0));
        Assert.Equal("Spacer-010", change["from"]);
        Assert.Equal("Spacer-030", change["to"]);
        var components = (List<Obj>)env.Do(s => Ops.Inspect(s))["components"]!;
        Assert.Equal("Spacer-030", components[0]["ipart_member"]);
        // the table can be read through a placed component too
        Assert.Equal("Spacer.ipt", env.Do(s => Ops.FactoryTable(s, "Spacer-020:1"))["factory"]);

        factory.Dirty = true;   // unsaved factory: placing still works but says why a new row may be missing
        var warned = env.Do(s => Ops.PlaceMember(s, "Spacer.ipt", 1.0));
        Assert.Contains("unsaved changes", ((List<string>)warned["warnings"]!)[0]);
        var e = Assert.Throws<InventorError>(() => env.Do(s => Ops.ChangeMember(s, "Spacer-020:1", 7.0)));
        Assert.Contains("out of range", e.Message);
    }

    [Fact]
    public void OpensAClosedFactoryFromItsFileAndRefusesNonFactories()
    {
        using var env = new Env();
        var (factory, asm) = Setup(env);
        var path = factory.FullFileName;
        factory.Close(true);
        asm.Activate();
        var table = env.Do(s => Ops.FactoryTable(s, path));
        Assert.Equal(3, table["rows_total"]);
        Assert.Same(asm, env.App.ActiveDocument);   // opened invisibly: the user's window stays as it is
        env.Do(s => Ops.NewPart(s, "Plain.ipt"));
        var e = Assert.Throws<InventorError>(() => env.Do(s => Ops.FactoryTable(s, "Plain.ipt")));
        Assert.Contains("neither an iPart/iAssembly factory", e.Message);
    }

    [Fact]
    public void IAssemblyMembers()
    {
        using var env = new Env();
        var (_, top) = Setup(env);
        var sub = env.App.Add(Fake.AsmDoc);
        sub.FullFileName = Path.Combine(env.Dir, "Bracket.iam");
        var def = (AsmDef)sub.ComponentDefinition;
        def.iAssemblyFactory = new FakeFactory(def, ["Member", "Width"], [["Bracket-S", "100 mm"], ["Bracket-L", "200 mm"]]);
        Assert.Equal("iassembly", env.Do(s => Ops.FactoryTable(s, "Bracket.iam"))["kind"]);
        top.Activate();
        var placed = env.Do(s => Ops.PlaceMember(s, "Bracket.iam", "Bracket-L"));
        Assert.Equal("Bracket-L:1", placed["component"]);
        Assert.Equal("Bracket-L", placed["iassembly_member"]);
        Assert.Equal("Bracket-S", env.Do(s => Ops.ChangeMember(s, "Bracket-L:1", "Bracket-S"))["to"]);
    }
}

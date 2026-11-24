using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace InventorMcp;

/// <summary>The MCP surface. No Inventor logic here: each tool converts its input and posts one job to the
/// Session's STA thread.</summary>
[McpServerToolType]
public sealed class Tools(Session session)
{
    public const string Instructions = """
        You are connected to the Autodesk Inventor session running on the user's PC. They watch the same window.

        Workflow: inventor_status first. Then find out what to act on: inventor_selection (what the user clicked), inventor_inspect
        (structure) or inventor_topology (faces and edges). Make one change per call, read the volume change and warnings it returns,
        and take an inventor_screenshot whenever shape or position matters. Say what you are about to build, with dimensions, before
        you build it.

        Rules:
        - Tool inputs and outputs are millimetres and degrees. (The raw API inside inventor_run_csharp is cm and radians.)
        - Every change is one undo step in Inventor. If a result is wrong, inventor_undo it; do not stack fixes.
        - Face and edge refs go stale after any change. Use the face_ref a modeling call returns, or query again.
        - Editing a part changes every component that uses that file; relay the warning to the user.
        - Never save unless the user asks (inventor_save). Never overwrite files. Never close the user's documents.
        - A tool that returns ok is not proof the design is right: check numbers against what was asked.
        - Read inventor_guide once before your first inventor_run_csharp.
        """;

    const string RefHelp = "A reference: 'sel1' from inventor_selection, 'r12' from inventor_topology or a modeling result, an origin " +
        "feature 'XY' | 'XZ' | 'YZ' | 'X' | 'Y' | 'Z' | 'ORIGIN', a work feature name, or inside an assembly '<component>/<name>' such as 'Bracket:1/XY'.";
    const string DocHelp = "Which document: a full path, a file name ('Bracket.ipt'), or in an assembly a component name ('Bracket:1'). " +
        "Omit for the document being edited.";
    const string OriginHelp = "Where local (0, 0) sits: 'center' (default: centre of the face's bounding box; for a work plane its origin), " +
        "a point [x, y, z] in mm in the coordinates the face was reported in, or a vertex / work point ref.";
    const string XAxisHelp = "Direction of local +x: omit for the default (global X projected onto the plane, or Y if the plane is " +
        "perpendicular to X), or a vector [dx, dy, dz], an axis 'X' | 'Y' | 'Z' | '-X' ..., or a straight edge ref. Local +y is the in-plane " +
        "perpendicular that points in a positive global direction.";
    const string DepthHelp = "Depth in mm (a number), or the string 'through_all'.";

    static readonly JsonSerializerOptions JsonOut = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    async Task<T> Call<T>(Func<Session, T> fn, double timeoutSeconds = 120)
    {
        Task<T> task;
        try { task = session.Submit(fn); }
        catch (InventorError e) { throw new McpException(e.Message); }
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))) != task)
            throw new McpException(Errors.Timeout(timeoutSeconds));
        try { return await task; }
        catch (InventorError e) { throw new McpException(e.Message); }
        catch (Exception e) when (e is not McpException)
        {
            throw new McpException($"Internal error in the Inventor bridge ({e.GetType().Name}: {e.Message}). " +
                                   "inventor_run_csharp may still work for this step.");
        }
    }

    async Task<string> CallJson(Func<Session, object> fn, double timeoutSeconds = 120) =>
        JsonSerializer.Serialize(await Call(fn, timeoutSeconds), JsonOut);

    // -- argument conversion: unions arrive as JsonElement --------------------------------------

    /// <summary>Some clients send nested arguments as JSON text; accept both.</summary>
    static JsonElement Unwrap(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String && e.GetString() is { } text && text.TrimStart() is ['[' or '{', ..])
        {
            try { return JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        }
        return e;
    }

    static object? Loose(JsonElement? value)
    {
        if (value is not JsonElement raw) return null;
        var e = Unwrap(raw);
        return e.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => e.GetString(),
            JsonValueKind.Number => e.GetDouble(),
            JsonValueKind.Array => e.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble()
                : throw new McpException("expected an array of numbers")).ToArray(),
            _ => throw new McpException($"unexpected value: {e.GetRawText()}"),
        };
    }

    static T Parse<T>(JsonElement value, string what)
    {
        try { return Unwrap(value).Deserialize<T>() ?? throw new McpException($"{what} is missing"); }
        catch (JsonException e) { throw new McpException($"{what} is malformed: {e.Message}"); }
    }

    // -- look ------------------------------------------------------------------------------------

    [McpServerTool(Name = "inventor_status", Title = "Inventor status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Connect to the running Inventor and report its version, the active document, whether a part is being edited in " +
                 "place inside an assembly, open documents, and how many objects are selected. Call this first. It never starts " +
                 "Inventor; if Inventor is not running it says so.")]
    public Task<string> Status() => CallJson(Ops.Status);

    [McpServerTool(Name = "inventor_selection", Title = "What the user selected", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Describe what the user has clicked in Inventor right now, and register each object as sel1, sel2, ... for use in " +
                 "other tools. Use this whenever the user says 'this face', 'here', 'the selected part'. Planar faces come with a local " +
                 "frame (origin, x_axis, y_axis) and extent_mm, the face's size in that frame, so 'centred' is [0, 0] and '25 mm from the " +
                 "left edge' is x = extent x-min + 25. Inside an assembly, positions are in assembly coordinates and each item names its component.")]
    public Task<string> Selection() => CallJson(Ops.Selection);

    [McpServerTool(Name = "inventor_inspect", Title = "Inspect document", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Structure of a document. Part: bodies, features with health, parameters, work features, material, mass. Assembly: " +
                 "components (file, grounded, position) and constraints with health. Drawing: sheets.")]
    public Task<string> Inspect(
        [Description(DocHelp)] string? document = null,
        [Description("How many levels of sub-assemblies to expand (1-6).")] int depth = 1) =>
        CallJson(s => Ops.Inspect(s, document, depth));

    [McpServerTool(Name = "inventor_topology", Title = "List faces and edges", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Find geometry without asking the user to click: faces of a part or component, largest first, each with a ref, kind, " +
                 "area, centre and normal (cylinders: axis and radius). With of_face, the edges of one face (for fillets, chamfers, insert " +
                 "constraints) plus that face's local frame and extent.")]
    public Task<string> Topology(
        [Description("A component name or ref in the active assembly (faces come back in assembly coordinates, usable for constraints " +
                     "and modeling), or a part document. Omit for the part being edited.")] string? target = null,
        [Description("A face ref: return that face's frame and its edges instead.")] string? of_face = null,
        [Description("Only faces of this kind: plane, cylinder, cone, sphere, torus.")] string? surface = null,
        [Description("Only planar faces facing this way: '+Z', '-X', ... or [x, y, z]. The top face is normal='+Z'.")] JsonElement? normal = null,
        [Description("Only faces at least this large, mm².")] double min_area_mm2 = 0,
        [Description("At most this many faces (1-200).")] int limit = 40) =>
        CallJson(s => Ops.Topology(s, target, of_face, surface, Loose(normal), min_area_mm2, limit));

    [McpServerTool(Name = "inventor_screenshot", Title = "Screenshot", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Picture of the Inventor graphics window, so you can see what the user sees. Take one after a change whenever shape, " +
                 "position or orientation matters.")]
    public async Task<CallToolResult> Screenshot(
        [Description("'current' leaves the user's camera alone; iso, iso_left, front, back, top, bottom, left, right move it.")] string view = "current",
        [Description("Zoom to fit everything first (moves the user's camera).")] bool fit = false,
        int width = 1000, int height = 750)
    {
        var png = await Call(s => Ops.Screenshot(s, view, width, height, fit));
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = $"Inventor view ({view}), {png.Length / 1024} kB" }, ImageContentBlock.FromBytes(png, "image/png")],
        };
    }

    // -- model -----------------------------------------------------------------------------------

    [McpServerTool(Name = "inventor_sketch_feature", Title = "Cut / extrude a sketch", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Draw closed shapes on a planar face or work plane and extrude them: pockets, through cuts, slots, bosses, or the base " +
                 "solid of a new part. Works on a part directly, and inside an assembly on a selected or listed face of a component (the part " +
                 "file is edited; the assembly updates). The result reports the volume change (a cut that removes nothing is refused and rolled " +
                 "back), the frame actually used, and face_ref: a fresh ref for the same face, for the next operation on it.")]
    public Task<string> SketchFeature(
        [Description(RefHelp)] string on,
        [Description("Closed shapes in the local frame, in mm. Each item is one of: {\"type\":\"circle\",\"center\":[x,y],\"diameter\":d}, " +
                     "{\"type\":\"rectangle\",\"center\":[x,y],\"width\":w,\"height\":h,\"angle\":deg}, {\"type\":\"slot\",\"center\":[x,y]," +
                     "\"length\":overall,\"width\":w,\"angle\":deg}, {\"type\":\"polygon\",\"points\":[[x,y],...]}. A shape inside another makes a ring.")]
        JsonElement shapes,
        [Description("cut removes material; join adds to the existing body; new_body starts a body (the first feature of a new part can be " +
                     "join or new_body); intersect keeps only the overlap.")] string operation,
        [Description(DepthHelp)] JsonElement depth_mm,
        [Description("auto: a cut goes into the material, a join away from it. positive is along the reported normal (outward for a face), " +
                     "negative against it, symmetric splits depth_mm both ways.")] string direction = "auto",
        [Description(OriginHelp)] JsonElement? origin = null,
        [Description(XAxisHelp)] JsonElement? x_axis = null,
        [Description(DocHelp)] string? document = null,
        [Description("Browser name for the feature, e.g. 'CableSlot'.")] string? name = null)
    {
        var list = Parse<List<Shape>>(shapes, "shapes");
        return CallJson(s => Ops.SketchFeature(s, on, list, operation, Loose(depth_mm), direction, Loose(origin), Loose(x_axis), document, name));
    }

    [McpServerTool(Name = "inventor_hole", Title = "Holes", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Real Inventor hole features (they carry size and thread data into drawings) at points on a planar face: drilled, " +
                 "counterbored or countersunk, through or blind, optionally tapped. All positions in one call become one feature. Use " +
                 "inventor_sketch_feature for non-round openings.")]
    public Task<string> Hole(
        [Description(RefHelp)] string on,
        [Description("Hole centres [[x, y], ...] in mm in the local frame.")] JsonElement positions,
        [Description("Drill diameter in mm. Omit when thread is given.")] double? diameter_mm = null,
        [Description(DepthHelp + " Default through_all.")] JsonElement? depth_mm = null,
        [Description("drilled, counterbore or countersink.")] string kind = "drilled",
        [Description("Tap the hole: a designation exactly as in Inventor's thread table, e.g. 'M8x1.25', 'M6x1', 'M16x2' (whole-number " +
                     "pitches without a decimal). Inventor picks the tap drill size.")] string? thread = null,
        [Description("Sheet name in Inventor's thread.xlsx.")] string thread_type = "ISO Metric profile",
        string thread_class = "6H",
        double? cbore_diameter_mm = null, double? cbore_depth_mm = null,
        double? csink_diameter_mm = null, double csink_angle_deg = 90,
        [Description(OriginHelp)] JsonElement? origin = null,
        [Description(XAxisHelp)] JsonElement? x_axis = null,
        [Description(DocHelp)] string? document = null,
        string? name = null)
    {
        var points = Parse<List<double[]>>(positions, "positions");
        if (points.Any(p => p.Length != 2)) throw new McpException("each position must be [x, y] in mm");
        return CallJson(s => Ops.Hole(s, on, points, diameter_mm, Loose(depth_mm) ?? "through_all", kind, thread, thread_type, thread_class,
            cbore_diameter_mm, cbore_depth_mm, csink_diameter_mm, csink_angle_deg, Loose(origin), Loose(x_axis), document, name));
    }

    [McpServerTool(Name = "inventor_edge_treatment", Title = "Fillet / chamfer", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Round or bevel edges of one part. Pass every edge of the same size in a single call.")]
    public Task<string> EdgeTreatment(
        [Description("fillet or chamfer.")] string kind,
        [Description("Edge refs from inventor_topology(of_face=...) or a selection.")] string[] edges,
        [Description("Fillet radius or chamfer distance, mm.")] double size_mm,
        string? name = null) =>
        CallJson(s => Ops.EdgeTreatment(s, kind, edges, size_mm, name));

    [McpServerTool(Name = "inventor_set_parameters", Title = "Set parameters", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Change model or user parameters by name (see them in inventor_inspect) and rebuild. The preferred way to resize " +
                 "existing geometry. Reports features that fail after the change.")]
    public Task<string> SetParameters(
        [Description("Parameter name -> new value. A number keeps the parameter's own unit; a string is an Inventor expression such as " +
                     "'25 mm', '45 deg' or 'Width / 2'.")] JsonElement values,
        [Description(DocHelp)] string? document = null)
    {
        var parsed = Parse<Dictionary<string, JsonElement>>(values, "values")
            .ToDictionary(kv => kv.Key, kv => Loose(kv.Value) ?? throw new McpException($"{kv.Key} has no value"));
        return CallJson(s => Ops.SetParameters(s, parsed, document));
    }

    // -- assemble --------------------------------------------------------------------------------

    [McpServerTool(Name = "inventor_new_part", Title = "New part", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create an empty part from the default template. It refuses to overwrite an existing file. Then model it with " +
                 "inventor_sketch_feature(on='XY', document=<the returned document>, ...) and add it to the assembly with inventor_place_component.")]
    public Task<string> NewPart(
        [Description("e.g. 'Spacer.ipt'. Saving is required before the part can be placed in an assembly. Agree the name with the user. " +
                     "Omit for an unsaved scratch part.")] string? file_name = null,
        [Description("Default: next to the active document, else the project workspace.")] string? folder = null,
        [Description("Open it in its own window. Default: only when nothing else is open, so the user's assembly stays in front.")] bool? show = null) =>
        CallJson(s => Ops.NewPart(s, file_name, folder, null, show));

    [McpServerTool(Name = "inventor_place_component", Title = "Place component", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a part or sub-assembly to the active assembly and return the new component's name.")]
    public Task<string> PlaceComponent(
        [Description("Full path of an .ipt / .iam, or the name of an open, saved document.")] string file,
        [Description("Where the component's origin goes, [x, y, z] in mm in assembly coordinates. Constraints move it afterwards.")] double[]? position_mm = null,
        [Description("Fix it in place (typical for the first component only).")] bool grounded = false) =>
        CallJson(s => Ops.PlaceComponent(s, file, position_mm, grounded));

    [McpServerTool(Name = "inventor_constrain", Title = "Constrain components", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add an assembly constraint between two entities of different components (or a component and the assembly's origin " +
                 "planes). Entities must come from the assembly: a selection, inventor_topology(target=<component>), or '<component>/XY'. " +
                 "Reports how far each component moved; a constraint Inventor cannot solve is rolled back.")]
    public Task<string> Constrain(
        [Description("mate: planar faces meet face to face (cylinders/axes become coaxial). flush: planar faces align, facing the same way. " +
                     "insert: two circular edges, coaxial and seated (bolt in hole). angle: angle_deg between faces or axes. tangent: a " +
                     "curved face touches another face.")] string kind,
        [Description(RefHelp)] string a,
        [Description(RefHelp)] string b,
        double offset_mm = 0, double angle_deg = 0,
        [Description("insert: axes aligned instead of opposed. tangent: inside instead of outside.")] bool flip = false) =>
        CallJson(s => Ops.Constrain(s, kind, a, b, offset_mm, angle_deg, flip));

    // -- iParts and iAssemblies ------------------------------------------------------------------

    const string FactoryHelp = "The iPart/iAssembly: a component in the active assembly ('Bolt:1'), an open factory document, or the " +
        "factory's file path (opened invisibly). Omit for the active document.";
    const string RowHelp = "A row: its member name (as in the table's member column) or its 1-based row number.";

    [McpServerTool(Name = "inventor_factory_table", Title = "iPart / iAssembly table", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read the table of an iPart or iAssembly factory: its columns (parameters, properties, suppression states; key " +
                 "columns marked) and its rows (members) with every value. Works from the factory or from any member placed in an " +
                 "assembly. Use it to learn the existing sizes and conventions before adding or choosing members.")]
    public Task<string> FactoryTable(
        [Description(FactoryHelp)] string? factory = null,
        [Description("Only rows whose member name or any value contains this text.")] string? filter = null,
        [Description("Rows to skip (for paging).")] int offset = 0,
        [Description("At most this many rows (1-200).")] int limit = 50) =>
        CallJson(s => Ops.FactoryTable(s, factory, filter, offset, limit));

    [McpServerTool(Name = "inventor_factory_add_member", Title = "Add iPart / iAssembly member", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a new member (row) to an iPart or iAssembly factory: copies an existing row, names it, and changes the given " +
                 "cells. Choose copy_from as the closest existing member so everything you do not change stays consistent with the " +
                 "company's standards. The factory must then be saved before the member can be placed. One undo step in the factory.")]
    public Task<string> FactoryAddMember(
        [Description("Column heading -> new value, as text in the table's own format, e.g. {\"Length\": \"120 mm\", \"Part Number\": \"BR-120\"}. " +
                     "Use the headings from inventor_factory_table.")] JsonElement values,
        [Description(FactoryHelp)] string? factory = null,
        [Description("Row to copy: " + RowHelp + " Default: the factory's default row.")] JsonElement? copy_from = null,
        [Description("Member name for the new row. Omit to let Inventor name it.")] string? member_name = null,
        [Description("File name for the generated member, if the factory allows setting it.")] string? file_name = null)
    {
        var parsed = Parse<Dictionary<string, JsonElement>>(values, "values").ToDictionary(kv => kv.Key, kv =>
            kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString()! : kv.Value.GetRawText());
        if (parsed.Count == 0) throw new McpException("values is empty: give at least one column to change");
        return CallJson(s => Ops.FactoryAddMember(s, factory, parsed, Loose(copy_from), member_name, file_name));
    }

    [McpServerTool(Name = "inventor_place_member", Title = "Place iPart / iAssembly member", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Place a member of an iPart or iAssembly factory into the active assembly (Inventor generates the member file " +
                 "if needed) and return the new component's name. Then constrain it with inventor_constrain.")]
    public Task<string> PlaceMember(
        [Description("The factory: its file path or open document name, or a component already placed from it.")] string factory,
        [Description(RowHelp + " Default: the factory's default row.")] JsonElement? row = null,
        [Description("Where the component's origin goes, [x, y, z] in mm in assembly coordinates.")] double[]? position_mm = null,
        [Description("Fix it in place.")] bool grounded = false) =>
        CallJson(s => Ops.PlaceMember(s, factory, Loose(row), position_mm, grounded));

    [McpServerTool(Name = "inventor_change_member", Title = "Change iPart / iAssembly member", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Switch a placed iPart or iAssembly component to another row of its factory (another size or variant), like " +
                 "'Change Component' in Inventor. Constraints are kept where the geometry still exists; any that fail are reported.")]
    public Task<string> ChangeMember(
        [Description("The component in the active assembly, e.g. 'Bolt:1', or its ref.")] string component,
        [Description(RowHelp)] JsonElement row) =>
        CallJson(s => Ops.ChangeMember(s, component, Loose(row) ?? throw new McpException("row is required")));

    // -- everything else -------------------------------------------------------------------------

    [McpServerTool(Name = "inventor_run_csharp", Title = "Run C# in Inventor", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Escape hatch: run a C# snippet against the whole Inventor API (late-bound, cm and radians) for anything the other " +
                 "tools do not cover: revolve, sweep, patterns, mirror, shell, sheet metal, iProperties, BOM, export, work features, " +
                 "measurements. The code is a method body; `return` a value to get it back, print(x) is captured. Predefined: app, doc, " +
                 "cd (ComponentDefinition), tg, to (all dynamic), K[\"kJoinOperation\"] (enum constants), refs[\"r12\"], resolve(\"Bracket:1/XY\"), " +
                 "items(coll), mm(), deg(). A modifying script is one undo step and is rolled back if it throws. It runs with the user's " +
                 "permissions, so keep scripts small and specific. Read inventor_guide first and check unfamiliar members with inventor_api_lookup.")]
    public Task<string> RunCSharp(
        [Description("C# statements, e.g. `var n = cd.Features.Count; return n;`")] string code,
        [Description("true for scripts that only read or measure: no undo step is created and existing refs stay valid.")] bool read_only = false,
        [Description("Seconds to wait (5-900).")] int timeout_s = 120) =>
        CallJson(s => Script.Run(s, code, read_only), Math.Clamp(timeout_s, 5, 900));

    [McpServerTool(Name = "inventor_api_lookup", Title = "Inventor API lookup", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Signatures and enum values read from the type library of the Inventor version that is actually installed: parameter " +
                 "names, types, optional arguments, return types and help text. Use it before calling an API member in inventor_run_csharp " +
                 "that you have not already used in this conversation.")]
    public Task<string> ApiLookup(
        [Description("A type ('PlanarSketch'), 'Type.member' ('ExtrudeFeatures.Add'), an enum ('PartFeatureOperationEnum'), or any word " +
                     "to search type, member and constant names ('thread').")] string query,
        [Description("At most this many results (5-200).")] int limit = 60) =>
        CallJson(s => Ops.ApiLookup(s, query, limit), 300);

    [McpServerTool(Name = "inventor_guide", Title = "Inventor guide", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("How to work well in this Inventor session: the recommended workflow, coordinate frames, assembly rules, the " +
                 "inventor_run_csharp namespace with tested snippets, and API pitfalls other people already hit. Read once before using " +
                 "inventor_run_csharp or when a result surprises you.")]
    public string Guide() => Guidebook.Text;

    [McpServerTool(Name = "inventor_undo", Title = "Undo", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Undo the most recent change(s) in Inventor, exactly like Ctrl+Z. Each modeling call from this server is one step. " +
                 "This also undoes the user's own last action if that came later.")]
    public Task<string> Undo([Description("Steps to undo (1-20).")] int steps = 1) => CallJson(s => Ops.Undo(s, steps));

    [McpServerTool(Name = "inventor_save", Title = "Save", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Save a document and the changed files it references, to their existing paths. Only when the user asks: saving makes " +
                 "the session's edits permanent on disk.")]
    public Task<string> Save([Description(DocHelp)] string? document = null) => CallJson(s => Ops.Save(s, document));

    [McpServerTool(Name = "inventor_selftest", Title = "Self-test", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Check this bridge against the user's Inventor: builds a scratch part and assembly in a temp folder (block, pocket, " +
                 "holes, slot, fillet, tapped hole, place, mate, cut via selection, undo), compares every result with the expected number, " +
                 "then closes them without saving. Run it once after installing, or when tools misbehave, and show the user the failing " +
                 "steps. Takes about a minute and does not touch the user's documents.")]
    public Task<string> SelfTest() => CallJson(SelfTests.RunAll, 600);
}

public static class Guidebook
{
    public static string Text { get; } = new StreamReader(
        typeof(Guidebook).Assembly.GetManifestResourceStream("guide.md")!).ReadToEnd().Replace("\r\n", "\n");   // CRLF on Windows checkouts
}

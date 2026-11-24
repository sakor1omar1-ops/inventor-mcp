# Working in the user's Inventor session

You drive a live Inventor that the user is looking at. Be a careful colleague at their keyboard:
say what you will build (with dimensions) before building it, change one thing at a time, check
each result, and leave saving to them.

## Workflow

1. `inventor_status`: is Inventor up, what is active, is a part being edited in place.
2. Find the target. "This face / here / the selected part" means `inventor_selection`. Otherwise
   `inventor_inspect` (structure) and `inventor_topology` (faces, edges).
3. One change per call. Prefer the dedicated tools; they verify what they did.
4. Read the result: `volume_mm3.change`, `direction`, `warnings`. Compare with what the request
   implies (a Ø20 x 10 pocket removes 3141.6 mm³). Take `inventor_screenshot` when shape, position
   or orientation matters.
5. Wrong result: `inventor_undo`, then retry differently. Do not stack corrections on a bad feature.

## Units and coordinates

- Tools: millimetres and degrees, in and out.
- Raw API (`inventor_run_csharp`): centimetres and radians, always, whatever the document units.
  Use `mm(25)` and `deg(90)`. Arguments typed Variant also accept an expression string: `"25 mm"`.
- Positions reported for something picked or listed inside an assembly are assembly coordinates;
  the item says `"coordinates": "assembly"`. Give `origin` / `x_axis` vectors back in the same
  coordinates. The tools convert to the part's own coordinates for you.

## References

| Form | Meaning |
|---|---|
| `sel1`, `sel2` | what the user selected, from `inventor_selection` (renumbered on every call) |
| `r12` | a face, edge or component handed out by `inventor_topology` or a modeling result |
| `XY` `XZ` `YZ` `X` `Y` `Z` `ORIGIN` | origin planes, axes, centre point (resolved by index, so they work in every UI language) |
| `Work Plane3` | a work feature or sketch by its browser name |
| `Bracket:1/XY` | the same, inside a component of the active assembly |

Face, edge and vertex refs die when geometry changes (Inventor renumbers topology after every
feature). Modeling results return `face_ref`, a fresh ref for the face you just worked on; use
it for the next operation on that face. For anything else, query again.

## Local frame on a face

Shapes and hole positions are 2D, in a frame the tools report:

- origin: centre of the face's bounding box (override with `origin`).
- x: global X projected onto the face; if the face is perpendicular to X, global Y (override with `x_axis`).
- y: the in-plane perpendicular, pointing in a positive global direction.
- `extent_mm`: the face's size in that frame, e.g. `{"x": [-50, 50], "y": [-30, 30]}`.

So "centred" is `[0, 0]`; "25 mm from the left edge, 10 mm below the top" is
`[x_min + 25, y_max - 10]`. On a tilted or oddly oriented face, pass `x_axis` as an edge ref from
`inventor_topology(of_face=...)` so "along this edge" is unambiguous. The frame actually used
comes back as `sketch_frame`; check it when placement matters.

`direction`: `positive` is along the reported normal (outward for a face), `negative` against
it. `auto` cuts into the material and joins away from it, and falls back to the other side if
nothing changed.

## Assemblies

- Default selection in an assembly is the whole component. For a face the user sets the selection
  filter to *Select Faces and Edges* (Shift + right-click in the graphics window). If you get a
  component but need a face, find it with `inventor_topology(target=<component>, normal="+Z")`.
- A cut "on a part in the assembly" edits the part file. Every component using that file changes;
  the result warns when there is more than one. Library and Content Center parts are read-only.
- New part into the assembly: `inventor_new_part(file_name=...)` (must be saved, agree the name) →
  `inventor_sketch_feature(on="XY", document=<that file>, operation="join", ...)` →
  `inventor_place_component` → `inventor_constrain`. Design the part around its own origin planes
  so they are useful for constraints.
- Constraints take assembly-context entities: selections, refs from
  `inventor_topology(target=<component>)`, or `"<component>/XY"`. Typical recipes:
  plate on plate = `mate` two planar faces; align sides = `flush`; pin in hole = `mate` the two
  cylindrical faces (coaxial) plus a `mate`/`flush` for depth; bolt in hole = `insert` two circular
  edges. Ground the first component. If a constraint is refused, try `flip` or the sibling type.
- `inventor_inspect` lists constraints, not joints. Joints: `cd.Joints` in `inventor_run_csharp`.
- `inventor_sketch_feature` and `inventor_hole` always edit the part file. An assembly-level
  feature (a cut that exists only in the assembly, such as machining after welding) is a different
  thing: ask the user which they mean if it is unclear, and build it in `inventor_run_csharp` on the
  assembly's own definition (`cd.Sketches`, `cd.Features.ExtrudeFeatures`).

## iParts and iAssemblies (configuring with the company's standards)

The factories already encode the standard: sizes, materials, part numbers, which features exist. Prefer
choosing or adding a member over modeling a new part.

1. `inventor_factory_table` on the factory (or on any placed member) to see the columns, the key column,
   the existing members and the default row. Use `filter` to find candidates ("M10", "Aluminium").
2. If an existing member fits, place it: `inventor_place_member(factory, row="Spacer-020")`, then
   `inventor_constrain`. To resize a placed one: `inventor_change_member(component, row)`.
3. If none fits, `inventor_factory_add_member`: copy the *closest* existing row and change only the
   cells that must differ, following the naming and numbering pattern of the existing rows (part
   number, member name). Show the user the new row's values before going further.
4. The factory must be saved before Inventor can generate the new member: ask the user, then
   `inventor_save(document=<factory>)`, then place it.
5. After `inventor_change_member`, read its warnings: constraints on geometry that no longer exists fail.

Values are text in the table's own format, with units: `"45 mm"`, not `45`.

## inventor_run_csharp

Your code is the body of a C# method, compiled and run inside this server against the live Inventor
(late-bound COM). `return` a value to get it back; `print(x)` output is returned too. A modifying script
is one undo step, rolled back if it throws; pass `read_only: true` for scripts that only read or measure.

| Name | What |
|---|---|
| `app` | Inventor.Application (`dynamic`) |
| `doc`, `cd` | active document and its ComponentDefinition (`dynamic`) |
| `tg`, `to` | `app.TransientGeometry`, `app.TransientObjects` |
| `K` | every enum constant of the installed version: `K["kJoinOperation"]`, `K["kPartDocumentObject"]` |
| `refs` | ref id → COM object, e.g. `refs["sel1"]`, `refs["r12"]` |
| `resolve(ref)` | any ref form, including `"Bracket:1/XY"` (returns the assembly-context proxy) |
| `items(coll)` | a 1-based Inventor collection as a `List<dynamic>` |
| `mm(x)`, `deg(x)` | mm → cm, degrees → radians |
| `System`, `System.Linq`, `System.Collections.Generic`, `Math` | available; no file, process or network APIs are needed for CAD work, so do not use them |

Rules that keep scripts working:

- Look members up with `inventor_api_lookup` before first use. Names and signatures change between
  releases and enum values quoted from memory are often wrong; `K` and the lookup read the installed
  type library.
- Everything from Inventor is `dynamic`. Any call that has a `dynamic` argument also returns
  `dynamic`, so LINQ extension methods fail on it: cast first, e.g.
  `((List<dynamic>)items(cd.Features)).Count` or `var names = new List<string>(); foreach (var f in items(cd.Features)) names.Add((string)f.Name);`
- Cast values you compare or return: `(double)face.Evaluator.Area`, `(string)occ.Name`, `(int)coll.Count`.
- Collections are 1-based: `coll.Item(1)` … `coll.Item(coll.Count)`, or `items(coll)`.
- `out` and `ref` parameters work as in C#: `object proxy; occ.CreateGeometryProxy(native, out proxy);`.
  Arrays the API fills are passed by `ref`: `double[] p = {x, y, z}, n = new double[3]; face.Evaluator.GetNormalAtPoint(ref p, ref n);`
- Variant arguments also accept an expression string with units: `"25 mm"`, `"90 deg"`, or a parameter name.
- No dialogs: never call anything that opens a window (`MessageBox`, commands via
  `ControlDefinitions...Execute` that prompt). A dialog blocks the call until the user clicks.
- Do not `Save`, `Close`, `Quit`, or touch documents you were not asked about. Create helper
  documents invisibly: `app.Documents.Add(type, template, false)`.
- Each property read is a cross-process call. Do not loop over thousands of faces or occurrences;
  filter with the tools first and keep values in local variables.

Snippets (cm / radians):

```csharp
// target the part behind a component, from the assembly
var occ = ((dynamic)resolve("Bracket:1/XY")).ContainingOccurrence; var pd = occ.Definition;

// offset work plane in the active part, then use it by name in the tools
var wp = cd.WorkPlanes.AddByPlaneAndOffset(cd.WorkPlanes.Item(3), mm(25)); wp.Name = "Mid"; return (string)wp.Name;

// sketch + revolve (profile on XZ, around the Z axis); close the loop on the SAME sketch points
var sk = cd.Sketches.Add(cd.WorkPlanes.Item(2));
var a = sk.SketchLines.AddByTwoPoints(tg.CreatePoint2d(mm(10), 0), tg.CreatePoint2d(mm(20), 0));
var b = sk.SketchLines.AddByTwoPoints(a.EndSketchPoint, tg.CreatePoint2d(mm(20), mm(30)));
var c = sk.SketchLines.AddByTwoPoints(b.EndSketchPoint, tg.CreatePoint2d(mm(10), mm(30)));
sk.SketchLines.AddByTwoPoints(c.EndSketchPoint, a.StartSketchPoint);
cd.Features.RevolveFeatures.AddFull(sk.Profiles.AddForSolid(), cd.WorkAxes.Item(3), K["kJoinOperation"]);

// parameters and iProperties
cd.Parameters.UserParameters.AddByExpression("Gap", "2 mm", "mm");
doc.PropertySets.Item("Design Tracking Properties").Item("Part Number").Value = "ABC-001";
doc.PropertySets.Item("Inventor User Defined Properties").Add("Checked", "Finish");   // (value, name)

// constraint between a component's face and another component's origin plane
cd.Constraints.AddFlushConstraint(refs["r12"], resolve("Cover:1/XY"), mm(0));

// highlight something so the user can confirm "this one?"
doc.SelectSet.Clear(); doc.SelectSet.Select(refs["r12"]);

// export a copy (translator chosen by extension: .stp .igs .sat .stl; drawings also .pdf .dwg)
doc.SaveAs(@"C:\Temp\part.stp", true);   // true = save a copy, the document keeps its name
```

## Pitfalls other people already paid for

- Wrong unit is the classic silent error: 25 passed to the raw API is 250 mm.
- A feature call can return normally and change nothing (a hole or cut pointing away from the
  material, a through-all hole on a body extruded the other way). Judge by volume, never by "no error".
- A feature can be created and immediately marked sick. Check `HealthStatus`, or `inventor_inspect`.
- Closed profiles need shared sketch points. Drawing each line from fresh `Point2d` values leaves
  coincident but unconnected ends, `Profiles.AddForSolid()` then fails with a bare E_INVALIDARG/E_FAIL.
- A hole placement sketch must contain only the hole-centre points: one construction line in it
  makes `AddDrilledBy…` fail.
- Sketch axes are not the model axes. On the XZ origin plane sketch X is model −X. On a face the
  sketch origin sits at a corner. Map through `sk.ModelToSketchSpace(point3d)` /
  `sk.SketchToModelSpace(point2d)` (the tools already do).
- Put all edges of a fillet or chamfer in one call; edge order changes after each feature. Chamfer:
  `ChamferFeatures.AddUsingDistance(edgeCollection, d)` with `to.CreateEdgeCollection()` (the older
  `CreateChamferDefinition` is gone in 2026).
- Patterning a join feature runs one boolean per instance and often fails; build the seed as a new
  body, pattern the body, then run one Combine. Circular pattern angle is a number in radians.
- Thread designations must match Inventor's thread table exactly: `"M16x2"`, not `"M16x2.0"`;
  thread type is the sheet name, e.g. `"ISO Metric profile"`.
- `E_INVALIDARG` usually means a part entity where an assembly proxy is needed (or the reverse), a
  wrong enum, or mm instead of cm. `E_FAIL` usually means the geometry cannot be built.
- `doc.SaveAs(path, False)` fails if a document with that file name is already open.
- Multi-body part: features default to one body. `inventor_sketch_feature` on a face targets that
  face's body; in scripts set `definition.AffectedBodies`.
- Sheet metal: `SheetMetalFeatures` live under `cd.Features` (`FaceFeatures`, `FlangeFeatures`,
  `CutFeatures`). Use a sheet-metal Cut (`CreateCutDefinition(profile)`), not an extrude-cut, so the
  depth follows Thickness. Flange angle is radians, and the distance argument of
  `CreateFlangeDefinition` is ignored: set `feature.Definition.HeightExtent.Distance.Expression`
  afterwards. A flat pattern that unfolds is the proof the part is real sheet metal.
- iLogic: `AddRule` runs the rule as it adds it; calling `RunRule` afterwards runs it twice. A rule
  with a compile error opens a modal window and blocks everything.
- Origin features are named in the UI language. Address them as `XY`, `Z`, … or by index.

## Outside this server

Drawings, iLogic rule management, model states and Vault are not covered by dedicated tools here
(scripts can reach them). Inventor 2027.2 and later ship Autodesk's own MCP server with tools for
iLogic rules, properties, model states and PDF export; it can be connected alongside this one.

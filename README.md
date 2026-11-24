# Inventor MCP

Lets Claude work inside the Autodesk Inventor session you have open. You point and describe;
Claude reads what you selected, makes the change as a normal Inventor feature, checks the result,
and leaves you one Ctrl+Z away from where you were.

```
Claude Desktop / Claude Code  ──MCP (stdio)──▶  inventor-mcp.exe  ──COM──▶  your running Inventor
```

One self-contained `.exe`: no Python, no .NET runtime to install, nothing added to Inventor.
Works with any recent Inventor on Windows (built for 2026; Inventor 2027.2+ also ships Autodesk's own
MCP server, see below).

> **Status: tested against a simulated Inventor, not yet against a real one.**
> The logic is covered by 34 automated tests that drive a stand-in of Inventor's object model through
> the same late-bound calls used against COM. The real COM calls follow patterns other projects
> verified on Inventor 2025–2027, but they are unproven here. Run the self-test (below) first, and
> start on copies of files.

## What you can ask

Select a face in Inventor (in an assembly: Shift + right-click → *Select Faces and Edges*), then:

- "Cut a 40 × 20 mm pocket, 5 mm deep, centred on the face I selected."
- "Add four M6 tapped holes 12 mm deep on this face, 10 mm in from each corner."
- "Put a 9 mm wide, 30 mm long slot through this plate, 25 mm from the left edge."
- "Create a new part Spacer.ipt, Ø30 × 15 with a Ø12 through hole, add it to this assembly and mate it
  onto the top face of Bracket:1."
- "Fillet the four outer edges of this face with R3."
- "Make the Thickness parameter 8 mm." · "What is in this assembly, and what is each part's mass?"
- "Show me the sizes in Spacer.ipt, add a 45 mm one like the 30 mm, and place two of them on this frame."
- "Undo that."

Anything without a dedicated tool (revolve, patterns, sheet metal, iProperties, export) Claude does by
writing a short C# snippet against the Inventor API, which runs as a single undo step.

## Install

You need Windows, Autodesk Inventor, and Claude Desktop or Claude Code on the same PC.

1. Download `inventor-mcp-win-x64.zip` from the [Releases](../../releases) page and unzip
   `inventor-mcp.exe` to a permanent folder, e.g. `C:\Tools\inventor-mcp\`. Claude starts it from
   there, so don't move it afterwards (if you do, install again).
2. Double-click `inventor-mcp.exe` and choose **1 Install**. It registers itself with Claude Desktop
   (every config file Claude Desktop may read, each backed up first) and with Claude Code if present.
3. Quit Claude Desktop completely (tray icon → Quit) and start it again. Its tools menu should now
   list **inventor** with 22 tools.

The exe is not code-signed, so Windows SmartScreen may warn on first run ("More info → Run anyway").
If your company blocks unsigned programs, IT can allow this specific file, or sign it with the
company's certificate.

## First run: the self-test

Open Inventor, double-click `inventor-mcp.exe` and choose **2 Self-test**, or ask Claude:
**"Run the Inventor self-test."**

It builds a scratch block in a temp folder (pocket, holes, slot, tapped hole, fillet), puts two copies
in a scratch assembly, mates them, cuts through a selected face, undoes it, and compares every result
with the number geometry says it must be. Then it closes both scratch documents without saving. Your
own documents are not touched. Each step prints PASS or FAIL; a FAIL names the Inventor call that
misbehaved, which is what is needed to fix it.

## Working with it

- **Say dimensions and say where.** "Centred", "25 mm from the left edge", "along this edge" all work;
  Claude gets the face's size and a local coordinate frame from your selection.
- **Selecting.** In an assembly a click selects the whole component. For a face, switch the selection
  filter to *Select Faces and Edges*. If you only name a component, Claude can find its faces itself
  ("the top face of Bracket:1").
- **Cutting a part in an assembly edits the part file**, so every component using that file changes.
  Claude is told when that is the case and should tell you.
- **Undo.** Each change is one step in Inventor's undo list, labelled "Claude: …". Ctrl+Z works.
- **Saving.** Nothing is saved unless you ask. New parts are the exception: a part needs a file before
  it can be placed, so Claude agrees a file name with you first. It never overwrites a file.
- **Permissions.** Claude Desktop asks before each tool call. It is reasonable to always allow the
  read-only tools (status, selection, inspect, topology, screenshot, API lookup, guide) and keep asking
  for `inventor_run_csharp` and `inventor_save`.

## Tools

| Tool | Purpose |
|---|---|
| `inventor_status` | Connect; version, active document, in-place edit state |
| `inventor_selection` | What you clicked, as `sel1`, `sel2`, … with size and local frame |
| `inventor_inspect` | Features, parameters, mass of a part; components and constraints of an assembly |
| `inventor_topology` | Faces of a part or component (filter by kind or direction); edges of a face |
| `inventor_screenshot` | Picture of the Inventor window, so Claude sees what you see |
| `inventor_sketch_feature` | Circles, rectangles, slots, polygons on a face or plane → cut, join or new body |
| `inventor_hole` | Drilled, counterbored, countersunk and tapped hole features |
| `inventor_edge_treatment` | Fillet or chamfer |
| `inventor_set_parameters` | Change parameters by name and rebuild |
| `inventor_new_part` | New part from the default template |
| `inventor_place_component` | Add a part or sub-assembly to the active assembly |
| `inventor_constrain` | Mate, flush, insert, angle, tangent |
| `inventor_factory_table` | Columns and members of an iPart / iAssembly table |
| `inventor_factory_add_member` | Add a member by copying the closest row and changing some values |
| `inventor_place_member` | Place an iPart / iAssembly member in the assembly |
| `inventor_change_member` | Switch a placed member to another row (size / variant) |
| `inventor_run_csharp` | Anything else, as a C# snippet against the Inventor API |
| `inventor_api_lookup` | Signatures and enum values read from your installed Inventor |
| `inventor_guide` | Working rules and API pitfalls for Claude |
| `inventor_undo` · `inventor_save` · `inventor_selftest` | As named |

## Safety

- Attaches to the Inventor you opened; never starts, hides or quits one.
- Every change runs inside one Inventor transaction: one undo step, rolled back if it fails part-way.
- A cut or hole that removes nothing, or a feature Inventor marks as failed, is rejected and rolled back
  instead of being reported as success.
- Read-only parts (library, Content Center) are refused.
- `inventor_run_csharp` runs code with your Windows permissions, like any macro. Keep the approval
  prompt on for it.
- Your design data goes where your Claude conversation goes: tool results (names, dimensions,
  screenshots) are sent to Claude. Check your company's rules before using it on confidential designs.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| No **inventor** tools in Claude Desktop | Not fully restarted (tray icon → Quit). If Claude Desktop came from the Microsoft Store it reads its config from a different folder; Install handles that, so run it again and read its output. |
| "Inventor is not running" | Start Inventor first. If Inventor runs *as administrator*, Claude cannot see it; start it normally. |
| "Inventor is busy" / a call hangs | A dialog is open or a command is active in Inventor. Finish or cancel it. |
| "Reference … is stale" | Normal after any change; Claude should re-select or re-query. |
| A feature goes the wrong way or lands in the wrong place | Say "undo that", then describe the position relative to an edge you select. |
| Anything else | Run the self-test and look at the FAIL lines. |

Command line: `inventor-mcp.exe install | uninstall | selftest | status | version`.

## If you have Inventor 2027.2 or later

Autodesk ships its own [Inventor MCP server](https://help.autodesk.com/view/ADSKMCP/ENU/?guid=ADSKMCP_InventorMcp_autodesk_inventor_mcp_html).
It is strong on documents, iProperties, parameters, model states and iLogic, and has no modeling tools
(it runs scripts instead). The two can run side by side: Autodesk's for data and iLogic, this one for
geometry and assembly work. [docs/existing-solutions.md](docs/existing-solutions.md) surveys everything
that exists.

## Development

```
src/InventorMcp/        the server: Session (COM thread), Ops* (Inventor operations), Tools (MCP surface),
                        Script (C# snippets), TypeLib (constants and API lookup), SelfTests, Install
tests/InventorMcp.Tests fake Inventor object model + tests; run anywhere with .NET 8:  dotnet test
tests/FakeHost          the real server over stdio with the fake Inventor behind it (used by the tests)
```

Build the exe (on any OS):

```
dotnet publish src/InventorMcp -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o out
```

Releases: on github.com go to Releases → *Draft a new release*, create a tag such as `v0.2.0` on `main`
and publish (or push the tag). GitHub Actions runs the tests on Windows, builds the exe and attaches
`inventor-mcp-win-x64.zip` to that release within a few minutes. Every push to `main` also leaves the zip as a
build artifact.

Limits worth knowing: no dedicated drawing or iLogic tools; constraints but not joints; parts with
several model states are untested; lengths are always exchanged in mm regardless of document units.

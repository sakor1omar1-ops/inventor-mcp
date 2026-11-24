# Connecting Claude to Autodesk Inventor: what already exists

Surveyed 15 November 2026. This area moves monthly; check dates before relying on any row.

## Summary

| Route | Models geometry for you? | Works inside your open assembly? | Needs | Verdict |
|---|---|---|---|---|
| **Autodesk Assistant** (built into Inventor 2027+) | Not with native tools; from 2027.2 it can write and run iLogic / Python | Yes | Inventor 2027, Autodesk sign-in | Good for questions, parameters, model states, iLogic. Autodesk's own chat, not Claude's app. |
| **Autodesk Inventor MCP Server** (official, since 2027.2, 3 Nov 2026) | Only through its `execute_python_script` / `execute_ilogic_code` tools | Yes | Inventor 2027.2+, signed in, Assistant add-in | The supported route if you are on 2027.2. 46 tools, none for sketches, extrudes, holes or constraints. |
| **Community MCP servers** (about 15 projects) | Yes, mostly "build a new part from a description" | Rarely: none of the six open-source Python servers I read uses the selection | Windows, Inventor 2024–2027 depending on project | Useful references; maturity varies from weekend project to tested on one version. |
| **No MCP: an agent writing scripts** (Claude Code + VBScript / Python over COM) | Yes | Yes | Claude Code on the PC | Works today and is what most MCP servers wrap. No guard rails. |
| **Computer use** (Claude clicking the Inventor UI from screenshots) | In principle | Yes | Claude desktop app | Slow and fragile for CAD. Not recommended. |
| **Autodesk Platform Services: Design Automation for Inventor** | Batch, headless, in the cloud | No | APS account, uploaded files | For server-side batch jobs, not interactive design. |
| **This project** | Yes: cuts, pockets, slots, holes, fillets, new parts, placement, constraints, plus C# scripts | Yes: reads what you clicked, edits the part behind a component | Windows, any recent Inventor, one exe (no Python, no .NET install) | Built for the "I'm in an assembly, do this to that face" workflow. |

## Autodesk's own offerings

**Autodesk Assistant in Inventor.** Shipped as a tech preview in Inventor 2027 (spring 2026). At
launch it could inspect and analyse models, change parameters, component states and model states, and
answer from the help, but could not create geometry or iLogic rules; a hands-on review lists its
internal tools and that limit. (A reply on the Autodesk forum, from a reseller and not confirmed by
Autodesk, says it is built on Claude.) With 2027.2 it gained iLogic rule creation, event triggers, file uploads and "out-of-process Python
scripting through the Inventor API".
[What's new 2027.2](https://www.autodesk.com/blogs/design-and-manufacturing/autodesk-inventor-2027-2-whats-new/) ·
[hands-on review](https://forums.autodesk.com/t5/community-blog-d-m-english/autodesk-assistant-in-inventor/ba-p/14104913) ·
[forum: "Will there be Claude Connect for Inventor?"](https://forums.autodesk.com/t5/inventor-forum/will-there-be-claude-connect-for-inventor/td-p/14113425)

**Autodesk Inventor MCP Server.** New in Inventor 2027.2 (released 3 November 2026). A small proxy,
`InvMcpStdio.exe`, relays a local MCP client (Claude Desktop, Claude Code, Cursor) over named pipes
to the Assistant add-in inside Inventor. It exposes the same tools the Assistant uses: documents,
iProperties, parameters, component states, model states and representations, materials, PDF/image
export, `set_view`, iLogic rule management, `get_script_documentation`, and two code runners:
`execute_ilogic_code` (not transactional) and `execute_python_script` (needs Python 3.13, blocks
`os`/`subprocess`/network imports, 30 s default timeout). There are no tools for sketches, features,
holes or constraints, no face or edge listing, and images are exported to files rather than returned
to the model; modeling means the agent writes a script. It does report the user's selection. One external agent at a time; the Inventor session must be signed in.
[Overview](https://help.autodesk.com/view/ADSKMCP/ENU/?guid=ADSKMCP_InventorMcp_autodesk_inventor_mcp_html) ·
[Tool reference](https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-InventorMcp/files/inventormcp_tools.html) ·
[release thread](https://forums.autodesk.com/t5/inventor-forum/autodesk-inventor-professional-2027-2-brings-new-autodesk/td-p/14336267)

**Other Autodesk MCP servers.** Fusion (local, in the Claude connector directory since April 2026),
Fusion Data and Fusion Compute (cloud), Revit, AutoCAD / Civil 3D, and Product Help (documentation
search for 110+ products, usable next to any Inventor server).
[Autodesk MCP servers](https://www.autodesk.com/solutions/autodesk-ai/autodesk-mcp-servers) ·
[Fusion MCP overview](https://help.autodesk.com/view/fusion360/ENU/?guid=FMCP-OVERVIEW)

A useful data point: Autodesk's reference Fusion server is four tools: load best practices, search
the API documentation, run a Python script, take a screenshot. Autodesk's own Fusion article says the
connector is strongest at reporting, bulk edits and parametric parts with well-defined geometry, and
not yet reliable for complex models.
[FusionMCPSample](https://github.com/AutodeskFusion360/FusionMCPSample) ·
[Fusion + Claude article](https://www.autodesk.com/products/fusion-360/blog/how-to-improve-your-fusion-workflow-with-the-claude-desktop-connector/)

## Community MCP servers for Inventor

Out-of-process Python (pywin32 COM), nothing installed in Inventor:

| Project | Notes |
|---|---|
| [NeonGlay/inventor-mcp](https://github.com/NeonGlay/inventor-mcp) | 34 tools, `execute_python`, volume delta after every feature, two Claude skills, the best public notes on Inventor 2026 API quirks (incl. sheet metal). Archived. MIT. |
| [hsavas/inventor-mcp](https://github.com/hsavas/inventor-mcp) | 109 tools incl. assemblies, joints, drawings. Early binding. "Test all 109 tools in Inventor" commit, Oct 2026. |
| [xtylerai2026-oss/autodesk-inventor-mcp](https://github.com/xtylerai2026-oss/autodesk-inventor-mcp) | 24 tools, strong design notes: one STA thread, enum constants read from the type library, `describe_model`, 32 integration tests on Inventor 2027. Explicitly no face-level picking. |
| [dariusnaicker/inventor-ai](https://github.com/dariusnaicker/inventor-ai) | 30 tools plus `run_python`; Inventor 2026. |
| [pythonIsFast/custom-mcps](https://github.com/pythonIsFast/custom-mcps) | One large Inventor server among others; persistent geometry ids. GPL-3. |
| [effectustasi/autodesk-inventor-mcp](https://github.com/effectustasi/autodesk-inventor-mcp) | One file, standard library only, drives COM through PowerShell; for inspecting imported geometry. |
| [Pierski Inventor MCP](https://pierskitech.com/products/INVENTORMCP) | Free download, 100 tools, installer that registers Claude Desktop and Claude Code; Inventor 2026. |

.NET, mostly an add-in inside Inventor plus a bridge process:

| Project | Notes |
|---|---|
| [gustacassel/InventorBridge](https://github.com/gustacassel/InventorBridge) | 9 tools: the agent writes C#, run as one undo step with rollback; `inspect`, `topology`, `screenshot`, `api_lookup` over a generated API reference, short guides. Inventor 2024–2027. |
| [tylerwarner33/autodesk-inventor-mcp](https://github.com/tylerwarner33/autodesk-inventor-mcp) | For add-in developers: C# eval, iLogic rule editing, event feed, dialog detection. 2025–2027. |
| [bimwright/ipt-mcp](https://github.com/bimwright/ipt-mcp) | .NET 8 server plus per-version add-in, calls marshalled to Inventor's UI thread. 2022–2027. Apache-2.0. |
| [Cadtastic-Solutions/Autodesk-Inventor-MCP](https://github.com/Cadtastic-Solutions/Autodesk-Inventor-MCP) | Packaged as a Claude Code / Cowork plugin; session management for add-in developers. |

Commercial: [ModernCAD "Inventor AI"](https://moderncad.com.au/blog/inventor-ai-mcp-announcement) (255 tools),
[AEC Pilot](https://github.com/hmertkaramann/aec-pilot-mcp) (add-in across nine Autodesk products).

## Without MCP

A steel fabricator describes months of production use of Claude Code driving Inventor 2025 with plain
scripts: attach with `GetObject`, never create a second Inventor, late binding in Python, keep
`SilentOperation` on while opening files, close what you open, and never trust "no error".
[Write-up](https://steptocut.com/blog/drive-inventor-from-terminal-without-mcp/) ·
[forum thread](https://forums.autodesk.com/t5/inventor-forum/inventor-mcp-experience/td-p/14285262)

## What these taught, and what this project does with it

- **Few tools plus code execution beats hundreds of tools.** Autodesk's Fusion sample has 4, InventorBridge 9;
  projects with 100–255 tools spend the model's context on tool definitions. Here: 18 tools, of which one runs C#.
- **Perception matters more than actuation.** The servers that work let the model see: structure, topology
  with positions, screenshots. Added here: what the user has selected, which the open-source Python servers ignore.
- **Verify by measurement.** Inventor can return success and change nothing. Every modeling tool here checks
  the solid's volume and the feature's health, and rolls back a change that did nothing.
- **Late binding, attach-only, one COM thread, enum values from the installed type library.** Adopted as is.
- **One undo step per operation, rollback on failure, never save or close on your own.** Adopted as is.
- **Ship the API pitfalls to the model.** Collected in `src/InventorMcp/guide.md` with credit to the
  projects above, whose field notes were the source for most of them.

What nobody else covers, and the reason this project exists: working in the context of the assembly you
have open. Pick a face on a component, say what to cut, and the part behind it is edited in its own
coordinates; or create a new part, place it, and constrain it to faces you point at.

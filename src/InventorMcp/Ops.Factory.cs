using static InventorMcp.Com;

namespace InventorMcp;

/// <summary>
/// iPart and iAssembly factories: read the table, add a member row, place a member, switch a placed member.
/// The two kinds share one shape in the API (TableColumns, TableRows, DefaultRow, row.Copy, cell.Value);
/// they differ in a few names, held here as Kind.
/// </summary>
public static partial class Ops
{
    sealed record Factory(dynamic Table, dynamic Doc, string Kind)
    {
        public bool IsPart => Kind == "ipart";
        public string FileNameMember => IsPart ? "PartName" : "DocumentName";
    }

    /// <summary>A factory from: nothing (the active document), a component in the active assembly (its factory),
    /// an open document, or a file path (opened invisibly).</summary>
    static Factory FindFactory(Session s, string? spec)
    {
        dynamic doc;
        object? occ = null;
        if (!string.IsNullOrWhiteSpace(spec) && Try(() => (object?)ActiveDoc(s)) is { } active && DocKind(s, active) == "assembly")
        {
            var known = s.Refs.Get(spec.Trim());
            if (known is not null && TypeName(s, known.Obj).StartsWith("ComponentOccurrence")) occ = known.Obj;
            else { try { occ = FindOccurrence(s, spec); } catch (InventorError) { } }
        }
        if (occ is not null) doc = ((dynamic)occ).Definition.Document;
        else if (string.IsNullOrWhiteSpace(spec)) doc = ActiveDoc(s);
        else
        {
            try { doc = FindDocument(s, spec); }
            catch (InventorError) when (File.Exists(spec))
            {
                doc = Silent(s, () => (object)s.App!.Documents.Open(spec, false));   // invisible: the user's window stays as it is
            }
        }
        dynamic cdef = doc.ComponentDefinition;
        var kind = DocKind(s, (object)doc);
        if (kind == "part")
        {
            if (Try(() => (bool?)cdef.IsiPartFactory) == true) return new Factory(cdef.iPartFactory, doc, "ipart");
            if (Try(() => (bool?)cdef.IsiPartMember) == true) return Parent((object)cdef.iPartMember, "ipart");
        }
        else if (kind == "assembly")
        {
            if (Try(() => (bool?)cdef.IsiAssemblyFactory) == true) return new Factory(cdef.iAssemblyFactory, doc, "iassembly");
            if (Try(() => (bool?)cdef.IsiAssemblyMember) == true) return Parent((object)cdef.iAssemblyMember, "iassembly");
        }
        throw new InventorError($"'{(string)doc.DisplayName}' is neither an iPart/iAssembly factory nor a member of one. Pass the " +
                                "factory file (path or name), or a component placed from it.");

        static Factory Parent(object member, string kind)
        {
            dynamic table = ((dynamic)member).ParentFactory;
            return new Factory(table, table.Parent.Document, kind);
        }
    }

    static List<(int Index, string Heading, string Display, int Key)> Columns(Factory f) =>
        Items((object)f.Table.TableColumns).Select(c =>
        {
            dynamic col = c;
            return ((int)col.Index, (string)col.Heading, Try(() => (string?)col.DisplayHeading) ?? (string)col.Heading,
                    Try(() => (int?)col.Key) ?? 0);
        }).ToList();

    static int Column(List<(int Index, string Heading, string Display, int Key)> columns, string name)
    {
        var n = name.Trim();
        foreach (var c in columns)
            if (c.Heading.Equals(n, StringComparison.OrdinalIgnoreCase) || c.Display.Equals(n, StringComparison.OrdinalIgnoreCase))
                return c.Index;
        foreach (var c in columns)   // "Length" matches a heading such as "Length [Parameter]"
            if (c.Heading.StartsWith(n + " [", StringComparison.OrdinalIgnoreCase) || c.Display.StartsWith(n + " [", StringComparison.OrdinalIgnoreCase))
                return c.Index;
        throw new InventorError($"The table has no column '{name}'. Columns: [{string.Join(", ", columns.Select(c => c.Heading))}]");
    }

    /// <summary>Row index from: null (the default row), a 1-based number, or a member name / file name.</summary>
    static int RowIndex(Factory f, object? row)
    {
        dynamic rows = f.Table.TableRows;
        int count = Count((object)rows);
        switch (row)
        {
            case null: return (int)f.Table.DefaultRow.Index;
            case double d when d == Math.Floor(d) && d >= 1 && d <= count: return (int)d;
            case double d: throw new InventorError($"row {d} is out of range: the table has rows 1 to {count}");
            case string name:
                var want = name.Trim();
                if (int.TryParse(want, out var number) && number >= 1 && number <= count) return number;
                var names = new List<string>();
                for (int i = 1; i <= count; i++)
                {
                    dynamic r = Item((object)rows, i);
                    var member = (string)r.MemberName;
                    var file = Try(() => (string?)Get((object)r, f.FileNameMember));
                    if (member.Equals(want, StringComparison.OrdinalIgnoreCase) || (file?.Equals(want, StringComparison.OrdinalIgnoreCase) ?? false))
                        return i;
                    names.Add(member);
                }
                throw new InventorError($"No row named '{want}'. Members: [{string.Join(", ", names.Take(40))}]" + (names.Count > 40 ? " ..." : ""));
            default: throw new InventorError("row must be a 1-based row number or a member name");
        }
    }

    static Obj RowInfo(Factory f, dynamic row, List<(int Index, string Heading, string Display, int Key)> columns)
    {
        var values = new Obj();
        foreach (var c in columns) values[c.Heading] = Try(() => (string?)((dynamic)Item((object)row, c.Index)).Value);
        var outp = new Obj { ["row"] = (int)row.Index, ["member"] = (string)row.MemberName };
        if (Try(() => (string?)Get((object)row, f.FileNameMember)) is { } file) outp["file_name"] = file;
        outp["values"] = values;
        return outp;
    }

    /// <summary>The factory table: columns (with keys) and rows, optionally filtered and paged.</summary>
    public static Obj FactoryTable(Session s, string? factory = null, string? filter = null, int offset = 0, int limit = 50)
    {
        var f = FindFactory(s, factory);
        var columns = Columns(f);
        dynamic rows = f.Table.TableRows;
        int count = Count((object)rows);
        var matched = new List<Obj>();
        int total = 0;
        for (int i = 1; i <= count; i++)
        {
            var info = RowInfo(f, Item((object)rows, i), columns);
            if (!string.IsNullOrWhiteSpace(filter))
            {
                var text = string.Join(" ", new[] { (string)info["member"]!, info.GetValueOrDefault("file_name") as string ?? "" }
                    .Concat(((Obj)info["values"]!).Values.Select(v => v as string ?? "")));
                if (!text.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            }
            total++;
            if (total > offset && matched.Count < Math.Clamp(limit, 1, 200)) matched.Add(info);
        }
        var outp = new Obj
        {
            ["kind"] = f.Kind, ["factory"] = (string)f.Doc.DisplayName,
            ["factory_path"] = string.IsNullOrEmpty((string?)f.Doc.FullFileName) ? null : (string)f.Doc.FullFileName,
            ["default_row"] = Try(() => (int?)f.Table.DefaultRow.Index),
            ["columns"] = columns.Select(c => new Obj { ["index"] = c.Index, ["heading"] = c.Heading, ["key"] = c.Key }).ToList(),
            ["rows_total"] = count, ["rows_matching"] = total, ["rows"] = matched,
        };
        if (total > offset + matched.Count) outp["next_offset"] = offset + matched.Count;
        return outp;
    }

    /// <summary>Add a member: copy an existing row, give it a name, change some cells.</summary>
    public static Obj FactoryAddMember(Session s, string? factory, IReadOnlyDictionary<string, string> values, object? copyFrom = null,
                                       string? memberName = null, string? fileName = null)
    {
        var f = FindFactory(s, factory);
        if (Try(() => (bool?)f.Doc.IsModifiable) == false)
            throw new InventorError($"The factory '{(string)f.Doc.DisplayName}' is read-only (library, Content Center or checked-in). Tell the user.");
        var columns = Columns(f);
        var targets = values.ToDictionary(kv => Column(columns, kv.Key), kv => kv.Value);   // validate every heading first
        var source = RowIndex(f, copyFrom);
        var added = InTransaction(s, "add factory member", () =>
        {
            dynamic from = Item((object)f.Table.TableRows, source);
            dynamic row = from.Copy(memberName ?? "");
            foreach (var (col, value) in targets) ((dynamic)Item((object)row, col)).Value = value;
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                if (Try(() => (bool?)Get((object)row, f.FileNameMember + "Modifiable")) == false)
                    throw new InventorError("This factory names member files from a formula, so file_name cannot be set; leave it out.");
                if (f.IsPart) row.PartName = fileName; else row.DocumentName = fileName;
            }
            return (object)row;
        }, (object)f.Doc);
        s.Refs.GeometryChanged();
        var outp = RowInfo(f, added, columns);
        outp["ok"] = true;
        outp["copied_from_row"] = source;
        outp["factory"] = (string)f.Doc.DisplayName;
        outp["note"] = "Check the values above against the design rules. The factory now has unsaved changes: ask the user to save " +
                       "it (inventor_save with document=<factory>) before placing the new member. One undo step in the factory.";
        return outp;
    }

    /// <summary>Place a member of a factory into the active assembly.</summary>
    public static Obj PlaceMember(Session s, string factory, object? row = null, double[]? positionMm = null, bool grounded = false)
    {
        dynamic asm = AsmDef(s);
        var f = FindFactory(s, factory);
        var path = (string?)f.Doc.FullFileName;
        if (string.IsNullOrEmpty(path)) throw new InventorError("The factory has never been saved, so members cannot be generated from it.");
        var index = RowIndex(f, row);
        var warnings = new List<string>();
        if (Try(() => (bool?)f.Doc.Dirty) == true)
            warnings.Add("The factory has unsaved changes; Inventor generates members from the saved file, so a new or edited row may be missing or stale until it is saved.");
        var pos = positionMm ?? [0, 0, 0];
        object occ = InTransaction(s, "place member", () =>
        {
            dynamic tg = s.App!.TransientGeometry;
            dynamic matrix = tg.CreateMatrix();
            matrix.SetTranslation(tg.CreateVector(pos[0] / 10, pos[1] / 10, pos[2] / 10));
            dynamic o = f.IsPart ? asm.Occurrences.AddiPartMember(path, matrix, index) : asm.Occurrences.AddiAssemblyMember(path, matrix, index);
            if (grounded) o.Grounded = true;
            return (object)o;
        });
        Refresh(s);
        var name = (string)((dynamic)occ).Name;
        var outp = new Obj { ["ok"] = true, ["component"] = name, ["ref"] = Register(s, occ, null, "ComponentOccurrence"), ["row"] = index };
        foreach (var kv in OccurrenceInfo(s, occ)) outp[kv.Key] = kv.Value;
        if (warnings.Count > 0) outp["warnings"] = warnings;
        outp["next"] = $"Constrain it with inventor_constrain, e.g. a='{name}/XY'. Switch its size later with inventor_change_member.";
        return outp;
    }

    /// <summary>Switch a placed iPart/iAssembly component to another row of its factory (keeps its constraints where possible).</summary>
    public static Obj ChangeMember(Session s, string component, object row)
    {
        AsmDef(s);
        var known = s.Refs.Get(component.Trim());
        object occ = known is not null && TypeName(s, known.Obj).StartsWith("ComponentOccurrence") ? known.Obj : FindOccurrence(s, component);
        dynamic o = occ;
        bool part = Try(() => (bool?)o.IsiPartMember) == true;
        if (!part && Try(() => (bool?)o.IsiAssemblyMember) != true)
            throw new InventorError($"{(string)o.Name} is not an iPart or iAssembly member.");
        dynamic member = part ? o.Definition.iPartMember : o.Definition.iAssemblyMember;
        dynamic table = member.ParentFactory;
        var f = new Factory(table, table.Parent.Document, part ? "ipart" : "iassembly");
        var before = (string)member.Row.MemberName;
        var index = RowIndex(f, row);
        InTransaction(s, "change member", () =>
        {
            if (part) o.ChangeRowOfiPartMember(index); else o.ChangeRowOfiAssemblyMember(index);
            return 0;
        });
        Refresh(s);
        s.Refs.GeometryChanged();
        dynamic now = part ? o.Definition.iPartMember : o.Definition.iAssemblyMember;
        var sick = Try(() => First((object)AsmDef(s).Constraints, 500).Where(c => !OkHealth.Contains(Health(s, c)))
            .Select(c => (string)((dynamic)c).Name).ToList()) ?? [];
        var outp = new Obj
        {
            ["ok"] = true, ["component"] = (string)o.Name, ["from"] = before, ["to"] = (string)now.Row.MemberName, ["row"] = index,
            ["note"] = "One undo step. Earlier face/edge refs are stale.",
        };
        if (sick.Count > 0) outp["warnings"] = new[] { $"constraints now failing: [{string.Join(", ", sick)}]. Review them, or inventor_undo." };
        return outp;
    }
}

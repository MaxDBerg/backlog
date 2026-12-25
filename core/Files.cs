using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Backlog;

/// <summary>
/// The whole backlog as text files, and back. A folder per profile: profile.json (columns, types, labels), order.json (the board),
/// one KEY-n.md per item, and a README.md to read on a Git website.
/// </summary>
public sealed partial class Store
{
    const int FileFormat = 1;
    static readonly JsonSerializerOptions Pretty = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    sealed record RootFile(int Format, string[] Profiles);
    sealed record ColumnEntry(string Name, bool Done);
    sealed record TagEntry(string Name, string Color);
    sealed record ProfileFile(string Key, string Name, string Color, long NextNumber, ColumnEntry[] Columns, TagEntry[] Types, TagEntry[] Labels);

    /// <summary>Path (with /) and content of every file.</summary>
    public SortedDictionary<string, string> Files() => Read(() =>
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var profiles = Profiles();
        files["backlog.json"] = Text(new RootFile(FileFormat, [.. profiles.Select(p => FolderOf(p.Key))]));
        files["README.md"] = "# Backlog\n\nWritten by [Backlog](https://github.com/MaxDBerg/backlog). Changes made here are not read back.\n\n"
            + string.Concat(profiles.Select(p => $"- [{Escape(p.Name)}]({FolderOf(p.Key)}/README.md): {p.Open} open\n"));
        foreach (var p in profiles)
        {
            var b = Load(p.Id);
            var folder = FolderOf(p.Key) + "/";
            files[folder + "profile.json"] = Text(new ProfileFile(p.Key, p.Name, p.Color, Scalar<long>("SELECT next_number FROM profiles WHERE id = $i", ("$i", p.Id)),
                [.. b.Columns.Select(c => new ColumnEntry(c.Name, c.Done))], [.. b.Types.Select(t => new TagEntry(t.Name, t.Color))], [.. b.Labels.Select(t => new TagEntry(t.Name, t.Color))]));
            files[folder + "order.json"] = "{\n" + string.Join(",\n", b.Columns.Select(c => $"  {Value(c.Name)}: [{string.Join(", ", b.Items.Where(i => i.ColumnId == c.Id).Select(i => i.Number))}]")) + "\n}\n";
            var read = new StringBuilder($"# {Escape(p.Name)}\n");
            foreach (var c in b.Columns)
            {
                read.Append($"\n## {Escape(c.Name)}\n\n");
                foreach (var i in b.Items.Where(i => i.ColumnId == c.Id && i.Deleted == null))
                {
                    string?[] facts = [b.Types.FirstOrDefault(t => t.Id == i.TypeId)?.Name, i.Priority > 0 ? Priorities.Names[i.Priority] : null, .. b.Labels.Where(l => i.Labels.Contains(l.Id)).Select(l => l.Name)];
                    var known = string.Join(", ", facts.Where(f => f != null));
                    read.Append($"- [{i.Ref}]({i.Ref}.md) {Escape(i.Title)}{(known == "" ? "" : $" ({Escape(known)})")}\n");
                }
            }
            files[folder + "README.md"] = read.ToString();
            foreach (var i in b.Items) files[folder + i.Ref + ".md"] = ItemFile(b, i);
        }
        return files;
    });

    // The head is YAML; every value is also JSON, which is how Import reads it.
    static string ItemFile(Board b, Item i)
    {
        var s = new StringBuilder("---\n");
        void Add(string name, object? value) { if (value != null) s.Append($"{name}: {Value(value)}\n"); }
        Add("title", i.Title);
        Add("column", b.Columns.First(c => c.Id == i.ColumnId).Name);
        Add("type", b.Types.FirstOrDefault(t => t.Id == i.TypeId)?.Name);
        Add("priority", Priorities.Names[i.Priority]);
        Add("labels", b.Labels.Where(l => i.Labels.Contains(l.Id)).Select(l => l.Name).ToArray());
        Add("created", i.Created);
        Add("updated", i.Updated);
        Add("closed", i.Closed);
        Add("deleted", i.Deleted);
        return s.Append("---\n\n").Append(i.Body).Append('\n').ToString();
    }

    /// <summary>Fills an empty database from a folder made by <see cref="Files"/>. All of it or nothing.</summary>
    /// <returns>How many items came in.</returns>
    public int Import(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "backlog.json"))) throw new BacklogException($"There is no backlog.json in {Path.GetFullPath(folder)}. Give the folder of the Git copy.");
        try
        {
            return Write(() =>
            {
                if (Profiles().Length > 0) throw new BacklogException("This backlog already has profiles. Importing only works into an empty one.");
                var root = Parse<RootFile>(Path.Combine(folder, "backlog.json"));
                if (root.Format > FileFormat) throw new BacklogException("These files were made by a newer version of Backlog.");
                return root.Profiles.Sum(name => ImportProfile(Path.Combine(folder, Path.GetFileName(name))));
            });
        }
        catch (Exception e) when (e is JsonException or IOException or KeyNotFoundException or InvalidOperationException) { throw new BacklogException("The files can't be read: " + e.Message); }
    }

    int ImportProfile(string dir)
    {
        var p = Parse<ProfileFile>(Path.Combine(dir, "profile.json"));
        var profile = AddProfile(new ProfileEdit(p.Key, p.Name, p.Color, [.. p.Columns.Select(c => new EntryEdit(null, c.Name, null, c.Done))],
            [.. p.Types.Select(t => new EntryEdit(null, t.Name, t.Color))], [.. p.Labels.Select(t => new EntryEdit(null, t.Name, t.Color))])).Id;
        var b = Load(profile);
        var order = Parse<Dictionary<string, long[]>>(Path.Combine(dir, "order.json")).Values.SelectMany(n => n.Index()).ToDictionary(x => x.Item, x => x.Index);
        var count = 0;
        long last = 0;
        foreach (var file in Directory.GetFiles(dir, "*.md"))
        {
            var m = RefPattern().Match(Path.GetFileNameWithoutExtension(file));
            if (!m.Success) continue; // README.md
            var number = long.Parse(m.Groups[2].Value);
            var text = File.ReadAllText(file).ReplaceLineEndings("\n");
            var end = text.IndexOf("\n---\n", StringComparison.Ordinal);
            if (!text.StartsWith("---\n") || end < 0) throw new BacklogException($"{Path.GetFileName(file)} has no head between --- lines.");
            var head = text[4..end].Split('\n').Select(l => l.Split(": ", 2)).Where(l => l.Length == 2).ToDictionary(l => l[0], l => l[1]);
            string? Get(string name) => head.TryGetValue(name, out var v) ? JsonSerializer.Deserialize<string>(v) : null;
            var body = text[(end + 5)..];
            if (body.StartsWith('\n')) body = body[1..];
            if (body.EndsWith('\n')) body = body[..^1];
            var id = Scalar<long>("""
                INSERT INTO items (profile_id, number, title, body, column_id, type_id, priority, position, created, updated, closed, deleted)
                VALUES ($p, $n, $t, $b, $c, $ty, $pr, $o, $cr, $u, $cl, $d) RETURNING id
                """, ("$p", profile), ("$n", number), ("$t", CleanTitle(Get("title") ?? "")), ("$b", body), ("$c", b.Columns.First(c => c.Name == Get("column")).Id),
                ("$ty", Get("type") is { } type ? b.Types.First(t => t.Name == type).Id : null), ("$pr", Math.Max(0, Array.IndexOf(Priorities.Names, Get("priority")))),
                ("$o", order.GetValueOrDefault(number, int.MaxValue)), ("$cr", Get("created") ?? Now()), ("$u", Get("updated") ?? Now()), ("$cl", Get("closed")), ("$d", Get("deleted")));
            foreach (var label in JsonSerializer.Deserialize<string[]>(head.GetValueOrDefault("labels", "[]"))!)
                Exec("INSERT INTO item_labels VALUES ($i, $l)", ("$i", id), ("$l", b.Labels.First(l => l.Name == label).Id));
            last = Math.Max(last, number);
            count++;
        }
        Exec("UPDATE profiles SET next_number = $n WHERE id = $i", ("$n", Math.Max(p.NextNumber, last + 1)), ("$i", profile));
        return count;
    }

    static T Parse<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(file), Pretty) ?? throw new JsonException(file + " is empty");
    static string Text(object o) => JsonSerializer.Serialize(o, Pretty) + "\n";
    static string Value(object o) => JsonSerializer.Serialize(o, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    static string Escape(string s) => string.Concat(s.Select(c => @"\`*_[]<>#|~&".Contains(c) ? "\\" + c : c.ToString()));

    /// <summary>Windows doesn't allow folders with names such as CON or COM1.</summary>
    static string FolderOf(string key) => key is "CON" or "PRN" or "AUX" or "NUL" || (key.Length == 4 && key[..3] is "COM" or "LPT" && char.IsDigit(key[^1])) ? key + "_" : key;
}

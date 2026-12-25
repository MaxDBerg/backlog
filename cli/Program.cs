using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backlog;

const string Help = """
    bl: read and change the backlog from the command line. The open window follows along.

      bl profiles                               all profiles
      bl info GAME                              columns, types and labels of a profile
      bl list GAME [filters]                    open items; filters: --column --type --label --priority --search --all --deleted
      bl show GAME-12                           one item with its description
      bl add GAME "Title" [fields]              new item, in the first column unless --column is given
      bl edit GAME-12 [--title "New"] [fields]  change an item
      bl move GAME-12 "In progress"             to the top of another column
      bl delete GAME-12 | bl restore GAME-12    deleted items can always be restored
      bl label GAME "Combat" [--color #2b6cb0]  new label
      bl profile "My game" GAME [--template game|application|simple] [--color #2b6cb0]

      bl git                                    state of the Git copy
      bl git on [ADDRESS]                       copy every change to a Git repository; without address only on this PC
      bl git off | bl git sync                  stop copying | copy now
      bl import FOLDER                          fill an empty backlog from a clone of the Git copy

    Fields: --type Bug  --priority none|low|medium|high|urgent  --column Backlog
            --label A --label B  (add)   --unlabel A  (remove)
            --body "text"   --body-file notes.md   --body-file -  (reads standard input)
            --append        adds the body to the description instead of replacing it

    Add --json to any command for JSON. The database is %USERPROFILE%\.config\backlog\backlog.db,
    or the file in BACKLOG_DB.
    """;

Console.OutputEncoding = new UTF8Encoding(false);
string[] flags = ["json", "all", "deleted", "append"], repeat = ["label", "unlabel"];
var words = new List<string>();
var options = new Dictionary<string, List<string>>();
try
{
    for (var i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--")) { words.Add(args[i]); continue; }
        var name = args[i][2..];
        var list = options.TryGetValue(name, out var l) ? l : options[name] = [];
        if (flags.Contains(name)) list.Add("");
        else if (list.Count > 0 && !repeat.Contains(name)) throw new BacklogException($"--{name} is given twice.");
        else list.Add(++i < args.Length ? args[i] : throw new BacklogException($"--{name} needs a value."));
    }
    if (words.Count == 0 || words[0] == "help" || Has("help")) { Console.WriteLine(Help); return 0; }
    var git = new GitCopy(Store.DefaultPath());
    if (words[0] == "git-sync-soon") { git.SyncSoon(5000); return 0; } // started by ourselves, below
    using var store = new Store(Store.DefaultPath());
    if (words[0] == "git") return Git(git);
    Run(store);
    if (words[0] is not ("profiles" or "info" or "list" or "show") && git.Settings.On && !WindowIsOpen())
        // In a process of its own, through the shell: it inherits no output, so nobody waits for it.
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "git-sync-soon") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden }); }
        catch (System.ComponentModel.Win32Exception) { } // the next sync catches up
    return 0;
}
catch (Exception e) when (e is BacklogException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
{
    Console.Error.WriteLine("Error: " + e.Message);
    return 1;
}

bool WindowIsOpen() // it notices the change and syncs by itself
{
    if (!EventWaitHandle.TryOpenExisting(GitCopy.Signal(Store.DefaultPath(), "show"), out var there)) return false;
    there.Dispose();
    return true;
}

int Git(GitCopy git)
{
    var what = words.Count > 1 ? words[1] : "";
    Expect(what == "on" && words.Count == 3 ? 3 : what == "" ? 1 : 2);
    switch (what)
    {
        case "on": git.Save(new(true, words.Count == 3 ? words[2] : git.Settings.Remote)); git.Sync(ask: true); break;
        case "off": git.Save(git.Settings with { On = false }); break;
        case "sync": if (!git.Settings.On) throw new BacklogException("The Git copy is off. See: bl help"); git.Sync(ask: true); break;
        case "": break;
        default: throw new BacklogException($"Unknown: git {what}. See: bl help");
    }
    var (s, now) = (git.Settings, git.Status);
    if (Has("json")) Json(new { s.On, s.Remote, now.Saved, now.Error });
    else Console.WriteLine(!s.On ? "The Git copy is off." : $"Copies to {(s.Remote == "" ? "this PC only" : s.Remote)}\nLast complete: {now.Saved ?? "never"}" + (now.Error == null ? "" : "\nProblem: " + now.Error));
    return s.On && now.Error != null ? 1 : 0;
}

bool Has(string o) => options.ContainsKey(o);
string? Opt(string o) => options.TryGetValue(o, out var v) ? v[0] : null;
string[] Opts(string o) => options.TryGetValue(o, out var v) ? [.. v] : [];

void Expect(int count, params string[] allowed)
{
    if (words.Count != count) throw new BacklogException($"\"{words[0]}\" expects {count - 1} value(s) and got {words.Count - 1}. Put titles in quotes; see: bl help");
    if (options.Keys.Except([.. allowed, "json"]).FirstOrDefault() is { } odd) throw new BacklogException($"\"{words[0]}\" doesn't know --{odd}. See: bl help");
}

long Find<T>(IEnumerable<T> all, string name, string what, Func<T, string> nameOf, Func<T, long> id)
{
    foreach (var x in all) if (nameOf(x).Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) return id(x);
    throw new BacklogException($"No {what} \"{name}\". Choose: {string.Join(", ", all.Select(nameOf))}.");
}
long ColumnId(Board b, string name) => Find(b.Columns, name, "column", c => c.Name, c => c.Id);
long TypeId(Board b, string name) => name.Equals("none", StringComparison.OrdinalIgnoreCase) ? 0 : Find(b.Types, name, "type", t => t.Name, t => t.Id);
long LabelId(Board b, string name) => Find(b.Labels, name, "label", t => t.Name, t => t.Id);
int PriorityOf(string name) => (int)Find(Priorities.Names.Index(), name, "priority", p => p.Item, p => p.Index);

string? Body()
{
    if (Opt("body") is { } text) return Has("body-file") ? throw new BacklogException("Give --body or --body-file, not both.") : text;
    if (Opt("body-file") is not { } file) return Has("append") ? throw new BacklogException("--append needs --body or --body-file.") : null;
    if (file != "-") return File.ReadAllText(file);
    using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
    return input.ReadToEnd();
}

void Json(object o) => Console.WriteLine(JsonSerializer.Serialize(o, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

object Readable(Board b, Item i) => new
{
    i.Ref, i.Title, Column = b.Columns.First(c => c.Id == i.ColumnId).Name, Type = b.Types.FirstOrDefault(t => t.Id == i.TypeId)?.Name,
    Priority = Priorities.Names[i.Priority], Labels = b.Labels.Where(l => i.Labels.Contains(l.Id)).Select(l => l.Name), i.Body, i.Created, i.Updated, i.Closed, i.Deleted
};

string Line(Board b, Item i)
{
    var facts = new List<string> { b.Columns.First(c => c.Id == i.ColumnId).Name };
    if (b.Types.FirstOrDefault(t => t.Id == i.TypeId) is { } type) facts.Add(type.Name);
    if (i.Priority > 0) facts.Add(Priorities.Names[i.Priority]);
    facts.AddRange(b.Labels.Where(l => i.Labels.Contains(l.Id)).Select(l => "#" + l.Name));
    if (i.Deleted != null) facts.Add("DELETED");
    return $"{i.Ref}  {i.Title}  [{string.Join(", ", facts)}]";
}

void Show(Store store, Item i, string? did = null)
{
    var b = store.Load(store.ProfileOf(i.Id));
    if (Has("json")) { Json(Readable(b, i)); return; }
    Console.WriteLine((did == null ? "" : did + " ") + Line(b, i));
    if (did == null && i.Body != "") Console.WriteLine("\n" + i.Body);
}

void Run(Store store)
{
    string[] fields = ["type", "priority", "column", "label", "unlabel", "body", "body-file"];
    switch (words[0])
    {
        case "profiles":
            Expect(1);
            var all = store.Profiles();
            if (Has("json")) Json(all.Select(p => new { p.Key, p.Name, p.Open }));
            else Console.WriteLine(all.Length == 0 ? "No profiles yet." : string.Join("\n", all.Select(p => $"{p.Key}  {p.Name}  ({p.Open} open)")));
            break;
        case "info":
        {
            Expect(2);
            var b = store.Load(store.FindProfile(words[1]).Id);
            if (Has("json")) Json(new { b.Profile.Key, b.Profile.Name, Columns = b.Columns.Select(c => new { c.Name, c.Done }), Types = b.Types.Select(t => t.Name), Labels = b.Labels.Select(t => t.Name) });
            else Console.WriteLine($"{b.Profile.Key}  {b.Profile.Name}\nColumns: {string.Join(", ", b.Columns.Select(c => c.Name + (c.Done ? " (done)" : "")))}\nTypes: {string.Join(", ", b.Types.Select(t => t.Name))}\nLabels: {string.Join(", ", b.Labels.Select(t => t.Name))}");
            break;
        }
        case "list":
        {
            Expect(2, "column", "type", "label", "priority", "search", "all", "deleted");
            var b = store.Load(store.FindProfile(words[1]).Id);
            var items = b.Items.Where(i => (i.Deleted != null) == Has("deleted"));
            if (Opt("column") is { } c) { var id = ColumnId(b, c); items = items.Where(i => i.ColumnId == id); }
            else if (!Has("all") && !Has("deleted")) items = items.Where(i => i.Closed == null);
            if (Opt("type") is { } t) { var id = TypeId(b, t); items = items.Where(i => (i.TypeId ?? 0) == id); }
            if (Opt("priority") is { } p) { var n = PriorityOf(p); items = items.Where(i => i.Priority == n); }
            foreach (var l in Opts("label")) { var id = LabelId(b, l); items = items.Where(i => i.Labels.Contains(id)); }
            foreach (var w in (Opt("search") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
                items = items.Where(i => $"{i.Ref} {i.Title} {i.Body}".Contains(w, StringComparison.OrdinalIgnoreCase));
            var found = items.ToArray();
            if (Has("json")) Json(found.Select(i => Readable(b, i)));
            else Console.WriteLine(found.Length == 0 ? "No items." : string.Join("\n", found.Select(i => Line(b, i))));
            break;
        }
        case "import":
        {
            Expect(2);
            Console.WriteLine($"Imported {store.Import(words[1])} items.");
            break;
        }
        case "show": Expect(2); Show(store, store.Get(words[1])); break;
        case "add":
        {
            Expect(3, fields);
            if (Has("unlabel")) throw new BacklogException("--unlabel is for \"edit\".");
            var b = store.Load(store.FindProfile(words[1]).Id);
            Show(store, store.Add(b.Profile.Id, words[2], Body() ?? "", Opt("column") is { } c ? ColumnId(b, c) : null, Opt("type") is { } t ? TypeId(b, t) : null,
                Opt("priority") is { } p ? PriorityOf(p) : 0, [.. Opts("label").Select(l => LabelId(b, l))]), "Added");
            break;
        }
        case "edit":
        {
            Expect(2, [.. fields, "title", "append"]);
            if (options.Keys.All(k => k == "json")) throw new BacklogException("Nothing to change. See: bl help");
            var i = store.Get(words[1]);
            var b = store.Load(store.ProfileOf(i.Id));
            var body = Body();
            if (body != null && Has("append") && i.Body != "") body = i.Body.TrimEnd() + "\n\n" + body;
            var labels = Has("label") || Has("unlabel") ? i.Labels.Union(Opts("label").Select(l => LabelId(b, l)).ToArray()).Except(Opts("unlabel").Select(l => LabelId(b, l)).ToArray()).ToArray() : null;
            var change = new ItemChange { Title = Opt("title"), Body = body, TypeId = Opt("type") is { } t ? TypeId(b, t) : null, Priority = Opt("priority") is { } p ? PriorityOf(p) : null, Labels = labels, BasedOn = i.Rev };
            long? column = Opt("column") is { } c ? ColumnId(b, c) : null;
            i = store.Update(i.Id, change);
            if (column is { } to && to != i.ColumnId) i = store.Move(i.Id, to);
            Show(store, i, "Changed");
            break;
        }
        case "move":
        {
            Expect(3);
            var i = store.Get(words[1]);
            Show(store, store.Move(i.Id, ColumnId(store.Load(store.ProfileOf(i.Id)), words[2])), "Moved");
            break;
        }
        case "delete": Expect(2); Show(store, store.SetDeleted(store.Get(words[1]).Id, true), "Deleted"); break;
        case "restore": Expect(2); Show(store, store.SetDeleted(store.Get(words[1]).Id, false), "Restored"); break;
        case "label":
        {
            Expect(3, "color");
            var label = store.AddLabel(store.FindProfile(words[1]).Id, words[2], Opt("color") ?? "#4a5568");
            if (Has("json")) Json(label); else Console.WriteLine($"Label {label.Name} is there.");
            break;
        }
        case "profile":
        {
            Expect(3, "template", "color");
            var p = store.AddProfile(Templates.Make(Opt("template") ?? "application", words[2], words[1], Opt("color") ?? "#2c7a7b"));
            if (Has("json")) Json(new { p.Key, p.Name }); else Console.WriteLine($"Added profile {p.Key}  {p.Name}");
            break;
        }
        default: throw new BacklogException($"Unknown command \"{words[0]}\". See: bl help");
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Backlog;

/// <summary>
/// The backlog database. The window and the command line each open their own; SQLite keeps them apart (WAL mode).
/// One Store belongs to one thread.
/// </summary>
public sealed partial class Store : IDisposable
{
    const int SchemaVersion = 1;
    const string Schema = """
        CREATE TABLE profiles (id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE COLLATE NOCASE, name TEXT NOT NULL, color TEXT NOT NULL,
            position INTEGER NOT NULL, next_number INTEGER NOT NULL DEFAULT 1);
        CREATE TABLE columns (id INTEGER PRIMARY KEY, profile_id INTEGER NOT NULL REFERENCES profiles ON DELETE CASCADE,
            name TEXT NOT NULL, position INTEGER NOT NULL, done INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE types (id INTEGER PRIMARY KEY, profile_id INTEGER NOT NULL REFERENCES profiles ON DELETE CASCADE,
            name TEXT NOT NULL, position INTEGER NOT NULL, color TEXT NOT NULL);
        CREATE TABLE labels (id INTEGER PRIMARY KEY, profile_id INTEGER NOT NULL REFERENCES profiles ON DELETE CASCADE,
            name TEXT NOT NULL, position INTEGER NOT NULL, color TEXT NOT NULL);
        CREATE TABLE items (id INTEGER PRIMARY KEY, profile_id INTEGER NOT NULL REFERENCES profiles ON DELETE CASCADE,
            number INTEGER NOT NULL, title TEXT NOT NULL, body TEXT NOT NULL DEFAULT '',
            column_id INTEGER NOT NULL REFERENCES columns DEFERRABLE INITIALLY DEFERRED,
            type_id INTEGER REFERENCES types ON DELETE SET NULL, priority INTEGER NOT NULL DEFAULT 0 CHECK (priority BETWEEN 0 AND 4),
            position INTEGER NOT NULL, created TEXT NOT NULL, updated TEXT NOT NULL, closed TEXT, deleted TEXT, rev INTEGER NOT NULL DEFAULT 1,
            UNIQUE (profile_id, number));
        CREATE INDEX items_column ON items (column_id, position);
        CREATE TABLE item_labels (item_id INTEGER NOT NULL REFERENCES items ON DELETE CASCADE,
            label_id INTEGER NOT NULL REFERENCES labels ON DELETE CASCADE, PRIMARY KEY (item_id, label_id)) WITHOUT ROWID;
        """;

    readonly SqliteConnection db;
    SqliteTransaction? tx;
    public string FilePath { get; }

    public Store(string file)
    {
        FilePath = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = FilePath, ForeignKeys = true, DefaultTimeout = 10, Pooling = false }.ToString());
        try
        {
            db.Open();
            Exec("PRAGMA journal_mode = WAL");
            if (Version() < SchemaVersion) Write(() =>
            {
                if (Version() != 0) return 0; // another program made it while we waited
                Exec(Schema);
                return Exec($"PRAGMA user_version = {SchemaVersion}");
            });
            if (Version() > SchemaVersion) throw new BacklogException("This database was made by a newer version of Backlog.");
        }
        catch { db.Dispose(); throw; }
    }

    long Version() => Scalar<long>("PRAGMA user_version");

    /// <summary>Normally in the user's folder, not in AppData: programs in a Windows app container get a private copy of AppData, and two views of one database would damage it.</summary>
    public static string UserFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "backlog");

    /// <summary>BACKLOG_DB if set; data\ next to the program folder if a file called "portable" lies beside the program; otherwise the user's folder.</summary>
    public static string DefaultPath() =>
        Environment.GetEnvironmentVariable("BACKLOG_DB") is { Length: > 0 } p ? p
        : Path.Combine(File.Exists(Path.Combine(AppContext.BaseDirectory, "portable")) ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "data")) : UserFolder, "backlog.db");

    public void Dispose() => db.Dispose();

    /// <summary>A number that changes when another program has written to the database.</summary>
    public long OutsideChanges() => Scalar<long>("PRAGMA data_version");

    /// <summary>One copy per day in backups\, the newest <paramref name="keep"/> stay.</summary>
    public void BackupDaily(int keep = 14)
    {
        var dir = Path.Combine(Path.GetDirectoryName(FilePath)!, "backups");
        var file = Path.Combine(dir, $"backlog-{DateTime.Now:yyyy-MM-dd}.db");
        if (File.Exists(file)) return;
        Directory.CreateDirectory(dir);
        var part = file + ".part";
        File.Delete(part);
        Exec("VACUUM INTO $f", ("$f", part));
        File.Move(part, file);
        foreach (var old in Directory.GetFiles(dir, "backlog-????-??-??.db").OrderDescending().Skip(keep)) File.Delete(old);
    }

    // ---- reading ----

    public Profile[] Profiles() => Query("""
        SELECT p.id, p.key, p.name, p.color, (SELECT COUNT(*) FROM items i JOIN columns c ON c.id = i.column_id
            WHERE i.profile_id = p.id AND i.deleted IS NULL AND c.done = 0) FROM profiles p ORDER BY p.position, p.id
        """, r => new Profile(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4)));

    public Profile FindProfile(string keyOrName)
    {
        var all = Profiles();
        return all.FirstOrDefault(p => Same(p.Key, keyOrName)) ?? all.FirstOrDefault(p => Same(p.Name, keyOrName))
            ?? throw new BacklogException($"No profile \"{keyOrName}\". " + (all.Length == 0 ? "There are no profiles yet." : "Profiles: " + string.Join(", ", all.Select(p => p.Key)) + "."));
    }

    public Board Load(long profileId) => Read(() => new Board(
        Profiles().FirstOrDefault(p => p.Id == profileId) ?? throw new BacklogException("This profile no longer exists."),
        Columns(profileId), Tags("types", profileId), Tags("labels", profileId), Items("i.profile_id = $v", profileId)));

    public Item Get(long id) => Items("i.id = $v", id).FirstOrDefault() ?? throw new BacklogException("This item no longer exists.");

    /// <summary>An item by its reference, such as GAME-12.</summary>
    public Item Get(string reference)
    {
        var m = RefPattern().Match(reference);
        if (!m.Success) throw new BacklogException($"\"{reference}\" is not an item reference. It should look like GAME-12.");
        var id = Scalar<long?>("SELECT i.id FROM items i JOIN profiles p ON p.id = i.profile_id WHERE p.key = $k AND i.number = $n", ("$k", m.Groups[1].Value), ("$n", long.Parse(m.Groups[2].Value)));
        return id is { } found ? Get(found) : throw new BacklogException($"No item {reference.ToUpperInvariant()}.");
    }

    public long ProfileOf(long itemId) => Scalar<long?>("SELECT profile_id FROM items WHERE id = $i", ("$i", itemId)) ?? throw new BacklogException("This item no longer exists.");

    Column[] Columns(long profile) => Query("SELECT id, name, done FROM columns WHERE profile_id = $p ORDER BY position", r => new Column(r.GetInt64(0), r.GetString(1), r.GetBoolean(2)), ("$p", profile));
    Tag[] Tags(string table, long profile) => Query($"SELECT id, name, color FROM {table} WHERE profile_id = $p ORDER BY position", r => new Tag(r.GetInt64(0), r.GetString(1), r.GetString(2)), ("$p", profile));

    Item[] Items(string where, long value)
    {
        var labels = Query($"SELECT l.item_id, l.label_id FROM item_labels l JOIN items i ON i.id = l.item_id WHERE {where}", r => (Item: r.GetInt64(0), Label: r.GetInt64(1)), ("$v", value)).ToLookup(x => x.Item, x => x.Label);
        return Query($"""
            SELECT i.id, p.key || '-' || i.number, i.number, i.title, i.body, i.column_id, i.type_id, i.priority, i.created, i.updated, i.closed, i.deleted, i.rev
            FROM items i JOIN profiles p ON p.id = i.profile_id JOIN columns c ON c.id = i.column_id WHERE {where} ORDER BY c.position, i.position, i.id
            """, r => new Item(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.GetInt32(7),
            [.. labels[r.GetInt64(0)]], r.GetString(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : r.GetString(11), r.GetInt64(12)), ("$v", value));
    }

    // ---- items ----

    /// <summary>Adds an item at the top of a column (the first one if none is given).</summary>
    public Item Add(long profileId, string title, string body = "", long? columnId = null, long? typeId = null, int priority = 0, long[]? labels = null) => Write(() =>
    {
        var number = Scalar<long?>("UPDATE profiles SET next_number = next_number + 1 WHERE id = $p RETURNING next_number - 1", ("$p", profileId)) ?? throw new BacklogException("This profile no longer exists.");
        var column = columnId is { } c ? ColumnIn(profileId, c) : Columns(profileId)[0];
        var id = Scalar<long>("""
            INSERT INTO items (profile_id, number, title, column_id, position, created, updated, closed)
            VALUES ($p, $n, $t, $c, (SELECT COALESCE(MIN(position), 1) - 1 FROM items WHERE column_id = $c), $now, $now, $closed) RETURNING id
            """, ("$p", profileId), ("$n", number), ("$t", CleanTitle(title)), ("$c", column.Id), ("$now", Now()), ("$closed", column.Done ? Now() : null));
        Apply(id, profileId, new ItemChange { Body = body, TypeId = typeId, Priority = priority, Labels = labels });
        return Get(id);
    });

    public Item Update(long id, ItemChange change) => Write(() =>
    {
        var old = Get(id);
        if (change.BasedOn is { } rev && rev != old.Rev) throw new ConflictException();
        Apply(id, ProfileOf(id), change);
        Touch(id);
        return Get(id);
    });

    void Apply(long id, long profileId, ItemChange c)
    {
        if (c.Title != null) Exec("UPDATE items SET title = $v WHERE id = $i", ("$v", CleanTitle(c.Title)), ("$i", id));
        if (c.Body != null) Exec("UPDATE items SET body = $v WHERE id = $i", ("$v", c.Body.ReplaceLineEndings("\n")), ("$i", id));
        if (c.TypeId is { } type)
        {
            if (type != 0) Belongs("types", type, profileId);
            Exec("UPDATE items SET type_id = NULLIF($v, 0) WHERE id = $i", ("$v", type), ("$i", id));
        }
        if (c.Priority is { } priority)
        {
            if (priority is < 0 or > 4) throw new BacklogException("Priority goes from 0 (none) to 4 (urgent).");
            Exec("UPDATE items SET priority = $v WHERE id = $i", ("$v", priority), ("$i", id));
        }
        if (c.Labels != null)
        {
            Exec("DELETE FROM item_labels WHERE item_id = $i", ("$i", id));
            foreach (var label in c.Labels.Distinct())
            {
                Belongs("labels", label, profileId);
                Exec("INSERT INTO item_labels VALUES ($i, $l)", ("$i", id), ("$l", label));
            }
        }
    }

    /// <summary>Moves an item to a column: right before or after another item there, or to the top.</summary>
    public Item Move(long id, long columnId, long? before = null, long? after = null) => Write(() =>
    {
        var item = Get(id);
        var column = ColumnIn(ProfileOf(id), columnId);
        var order = Query("SELECT id FROM items WHERE column_id = $c AND id <> $i ORDER BY position, id", r => r.GetInt64(0), ("$c", columnId), ("$i", id)).ToList();
        var at = before is { } b ? order.IndexOf(b) : after is { } a ? order.IndexOf(a) + 1 : 0;
        order.Insert(Math.Max(at, 0), id);
        for (var n = 0; n < order.Count; n++) Exec("UPDATE items SET position = $n WHERE id = $i AND position <> $n", ("$n", n), ("$i", order[n]));
        if (item.ColumnId != columnId)
        {
            Exec("UPDATE items SET column_id = $c, closed = CASE WHEN $done THEN COALESCE(closed, $now) END WHERE id = $i", ("$c", columnId), ("$done", column.Done), ("$now", Now()), ("$i", id));
            Touch(id);
        }
        return Get(id);
    });

    /// <summary>Deleted items stay in the database and can be restored.</summary>
    public Item SetDeleted(long id, bool deleted) => Write(() =>
    {
        Get(id);
        Exec("UPDATE items SET deleted = $d WHERE id = $i", ("$d", deleted ? Now() : null), ("$i", id));
        Touch(id);
        return Get(id);
    });

    void Touch(long id) => Exec("UPDATE items SET updated = $now, rev = rev + 1 WHERE id = $i", ("$now", Now()), ("$i", id));

    // ---- profiles ----

    public Profile AddProfile(ProfileEdit edit) => Write(() =>
    {
        CheckKey(edit.Key, 0);
        var id = Scalar<long>("INSERT INTO profiles (key, name, color, position) VALUES ($k, $n, $c, (SELECT COALESCE(MAX(position), 0) + 1 FROM profiles)) RETURNING id",
            ("$k", edit.Key.Trim().ToUpperInvariant()), ("$n", CleanName(edit.Name, "profile")), ("$c", CleanColor(edit.Color)));
        SaveEntries(id, edit);
        return Profiles().First(p => p.Id == id);
    });

    public void SaveProfile(long id, ProfileEdit edit) => Write(() =>
    {
        CheckKey(edit.Key, id);
        if (Exec("UPDATE profiles SET key = $k, name = $n, color = $c WHERE id = $i", ("$k", edit.Key.Trim().ToUpperInvariant()), ("$n", CleanName(edit.Name, "profile")), ("$c", CleanColor(edit.Color)), ("$i", id)) == 0)
            throw new BacklogException("This profile no longer exists.");
        SaveEntries(id, edit);
        return 0;
    });

    public void DeleteProfile(long id) => Write(() => Exec("DELETE FROM items WHERE profile_id = $i", ("$i", id)) + Exec("DELETE FROM profiles WHERE id = $i", ("$i", id)));

    public Tag AddLabel(long profileId, string name, string color) => Write(() =>
    {
        if (Tags("labels", profileId).FirstOrDefault(l => Same(l.Name, name)) is { } there) return there;
        Exec("INSERT INTO labels (profile_id, name, color, position) VALUES ($p, $n, $c, (SELECT COALESCE(MAX(position), 0) + 1 FROM labels WHERE profile_id = $p))",
            ("$p", profileId), ("$n", CleanName(name, "label")), ("$c", CleanColor(color)));
        return Tags("labels", profileId).Last();
    });

    void SaveEntries(long profile, ProfileEdit edit)
    {
        if (edit.Columns.Length == 0) throw new BacklogException("A profile needs at least one column.");
        SaveList("types", "type", profile, edit.Types);
        SaveList("labels", "label", profile, edit.Labels);

        var before = Columns(profile);
        var removed = before.Where(c => edit.Columns.All(e => e.Id != c.Id)).ToArray();
        foreach (var c in removed)
        {
            if (Scalar<long>("SELECT COUNT(*) FROM items WHERE column_id = $c", ("$c", c.Id)) == 0) continue;
            if (edit.MoveTo is not { } to || edit.Columns.All(e => e.Id != to)) throw new BacklogException($"\"{c.Name}\" still has items. Choose a column to move them to.");
            Exec("UPDATE items SET position = position + (SELECT COALESCE(MAX(position), 0) + 1 FROM items WHERE column_id = $t) - (SELECT MIN(position) FROM items WHERE column_id = $c), column_id = $t, updated = $now, rev = rev + 1 WHERE column_id = $c",
                ("$t", ColumnIn(profile, to).Id), ("$c", c.Id), ("$now", Now()));
        }
        SaveList("columns", "column", profile, edit.Columns);
        // A column that became (or stopped being) a "done" column takes its items along.
        Exec("UPDATE items SET closed = $now WHERE closed IS NULL AND column_id IN (SELECT id FROM columns WHERE profile_id = $p AND done)", ("$now", Now()), ("$p", profile));
        Exec("UPDATE items SET closed = NULL WHERE closed IS NOT NULL AND column_id IN (SELECT id FROM columns WHERE profile_id = $p AND NOT done)", ("$p", profile));
    }

    void SaveList(string table, string what, long profile, EntryEdit[] entries)
    {
        if (entries.GroupBy(e => e.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new BacklogException($"There are two {what}s called \"{twice.Key}\".");
        var third = table == "columns" ? "done" : "color";
        var stay = entries.Where(e => e.Id != null).Select(e => e.Id!.Value).ToHashSet();
        foreach (var id in Query($"SELECT id FROM {table} WHERE profile_id = $p", r => r.GetInt64(0), ("$p", profile)))
            if (!stay.Contains(id)) Exec($"DELETE FROM {table} WHERE id = $i", ("$i", id));
        for (var n = 0; n < entries.Length; n++)
        {
            var e = entries[n];
            object value = table == "columns" ? e.Done : CleanColor(e.Color);
            var name = CleanName(e.Name, what);
            if (e.Id is not { } id) Exec($"INSERT INTO {table} (profile_id, name, position, {third}) VALUES ($p, $n, $o, $v)", ("$p", profile), ("$n", name), ("$o", n), ("$v", value));
            else if (Exec($"UPDATE {table} SET name = $n, position = $o, {third} = $v WHERE id = $i AND profile_id = $p", ("$n", name), ("$o", n), ("$v", value), ("$i", id), ("$p", profile)) == 0)
                throw new BacklogException($"The {what} \"{name}\" was removed somewhere else. Open the settings again.");
        }
    }

    // ---- checks ----

    static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    static string CleanTitle(string t) => WhiteSpace().Replace(t, " ").Trim() is { Length: > 0 } s ? s : throw new BacklogException("An item needs a title.");
    static string CleanName(string t, string what) => WhiteSpace().Replace(t, " ").Trim() is { Length: > 0 } s ? s : throw new BacklogException($"Every {what} needs a name.");
    static string CleanColor(string? c) => c != null && ColorPattern().IsMatch(c) ? c : throw new BacklogException("A color should look like #2b6cb0.");

    void CheckKey(string key, long self)
    {
        if (!KeyPattern().IsMatch(key.Trim())) throw new BacklogException("The short name needs 2 to 8 letters or digits, starting with a letter.");
        if (Profiles().Any(p => p.Id != self && Same(p.Key, key))) throw new BacklogException($"The short name {key.Trim().ToUpperInvariant()} is already used.");
    }

    Column ColumnIn(long profile, long column) => Columns(profile).FirstOrDefault(c => c.Id == column) ?? throw new BacklogException("This column no longer exists.");
    void Belongs(string table, long id, long profile)
    {
        if (Tags(table, profile).All(t => t.Id != id)) throw new BacklogException($"This {table.TrimEnd('s')} no longer exists.");
    }

    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9]{1,7})-(\d{1,9})\s*$")] private static partial Regex RefPattern();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]{1,7}$")] private static partial Regex KeyPattern();
    [GeneratedRegex(@"^#[0-9a-fA-F]{6}$")] private static partial Regex ColorPattern();
    [GeneratedRegex(@"\s+")] private static partial Regex WhiteSpace();

    // ---- SQLite ----

    /// <summary>All of it or nothing. Takes the write lock at the start, so what is read inside stays true.</summary>
    T Write<T>(Func<T> work) => InTransaction(work, deferred: false);
    T Read<T>(Func<T> work) => InTransaction(work, deferred: true);

    T InTransaction<T>(Func<T> work, bool deferred)
    {
        if (tx != null) return work();
        using var t = tx = db.BeginTransaction(deferred);
        try
        {
            var result = work();
            t.Commit();
            return result;
        }
        finally { tx = null; }
    }

    SqliteCommand Command(string sql, (string, object?)[] args)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        c.Transaction = tx;
        foreach (var (name, value) in args) c.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return c;
    }

    int Exec(string sql, params (string, object?)[] args) { using var c = Command(sql, args); return c.ExecuteNonQuery(); }

    T? Scalar<T>(string sql, params (string, object?)[] args)
    {
        using var c = Command(sql, args);
        return c.ExecuteScalar() is { } v and not DBNull ? (T)v : default;
    }

    T[] Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var c = Command(sql, args);
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return [.. list];
    }
}

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backlog;

/// <param name="Remote">Where to push: any address Git knows. Empty: only a local history.</param>
public sealed record GitSettings(bool On, string Remote);
/// <param name="Error">Why the last try failed; null if it worked.</param>
/// <param name="Saved">When the copy was last complete (and uploaded, if there is a remote).</param>
public sealed record GitStatus(string? Saved, string? Error);

/// <summary>
/// A one-way copy of the backlog in a Git repository: the folder git\ next to the database. Git is never read back into the database.
/// Any program may call Sync at any time; they take turns.
/// </summary>
public sealed partial class GitCopy(string database)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    readonly string dir = Path.GetDirectoryName(Path.GetFullPath(database))!;
    string Folder => Path.Combine(dir, "git");
    string SettingsFile => Path.Combine(dir, "git.json");
    string StatusFile => Path.Combine(dir, "git-status.json");

    public GitSettings Settings => Load<GitSettings>(SettingsFile) ?? new(false, "");
    public GitStatus Status => Load<GitStatus>(StatusFile) ?? new(null, null);

    static T? Load<T>(string file) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save(GitSettings s)
    {
        var remote = s.Remote.Trim();
        if (remote.StartsWith('-') || remote.Any(char.IsControl)) throw new BacklogException("This is not a Git address.");
        if (Uri.TryCreate(remote, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u!.UserInfo.Contains(':'))
            throw new BacklogException("Leave the password or token out of the address: it would be stored as plain text. Git asks for it once and keeps it safely.");
        if (remote != Settings.Remote) File.Delete(StatusFile);
        Replace(SettingsFile, JsonSerializer.Serialize(s with { Remote = remote }, Json));
    }

    /// <summary>A name for things programs share about one database.</summary>
    public static string Signal(string database, string what) =>
        "Backlog-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(database).ToLowerInvariant())))[..16] + "-" + what;

    /// <summary>For programs that are about to end: waits for more changes, then syncs. Does nothing if another one is already waiting.</summary>
    public void SyncSoon(int milliseconds)
    {
        using (var waiting = new Mutex(false, Signal(database, "git-waiting")))
        {
            if (!Take(waiting, 0)) return;
            Thread.Sleep(milliseconds);
            waiting.ReleaseMutex();
        }
        Sync();
    }

    /// <summary>Writes the files, commits what changed and pushes. Failing is kept in Status, not thrown.</summary>
    /// <param name="ask">Someone is watching: Git may show its sign-in window.</param>
    public GitStatus Sync(bool ask = false)
    {
        if (!Settings.On) return Status;
        using var turn = new Mutex(false, Signal(database, "git"));
        if (!Take(turn, 120_000)) return Status;
        try
        {
            GitStatus status;
            try
            {
                Work(Settings.Remote, ask);
                status = new(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), null);
            }
            catch (Exception e) when (e is BacklogException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { status = Status with { Error = e.Message }; }
            try { Replace(StatusFile, JsonSerializer.Serialize(status, Json)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return status;
        }
        finally { turn.ReleaseMutex(); }
    }

    static bool Take(Mutex m, int milliseconds)
    {
        try { return m.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; } // its owner was ended; it's ours now
    }

    void Work(string remote, bool ask)
    {
        Directory.CreateDirectory(Folder);
        if (!File.Exists(Path.Combine(Folder, ".git", "HEAD"))) Must("init", "-q", "-b", "main");
        File.Delete(Path.Combine(Folder, ".git", "index.lock")); // left by a sync that was ended; it's our turn, so nobody uses it

        SortedDictionary<string, string> files;
        using (var store = new Store(database)) files = store.Files();
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(Folder, name.Replace('/', '\\'));
            if (File.Exists(path) && File.ReadAllText(path) == text) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Replace(path, text);
        }
        foreach (var name in Must("ls-files", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (!files.ContainsKey(name)) File.Delete(Path.Combine(Folder, name.Replace('/', '\\')));
        Must("add", "-A");
        var changed = Must("diff", "--cached", "--name-only", "--no-renames", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (changed.Length > 0) Must("commit", "-q", "--no-verify", "-m", Message(changed, files));

        if (remote == "") return;
        if (Git(60, ask, "remote", "set-url", "origin", remote).Code != 0) Must("remote", "add", "origin", remote);
        var push = Git(ask ? 300 : 90, ask, "push", "-q", "origin", "HEAD:refs/heads/main");
        if (push.Code == 0) return;
        if (!push.Error.Contains("[rejected]")) throw new BacklogException("Git can't upload: " + Short(push.Error));

        // Something else is there. An edit on the website: ours wins, theirs stays in the history. A different project: hands off.
        var fetch = Git(90, ask, "fetch", "-q", "origin", "+refs/heads/main:refs/remotes/origin/main");
        if (fetch.Code != 0) throw new BacklogException("Git can't read the repository: " + Short(fetch.Error));
        CheckOurs(files);
        Must("merge", "-q", "-s", "ours", "--allow-unrelated-histories", "--no-verify", "-m", "Keep the program's version", "refs/remotes/origin/main");
        push = Git(90, ask, "push", "-q", "origin", "HEAD:refs/heads/main");
        if (push.Code != 0) throw new BacklogException("Git can't upload: " + Short(push.Error));
    }

    /// <summary>Only a copy of this very backlog may be continued: made by Backlog, and all its items are here too (same number, same moment of creation).</summary>
    void CheckOurs(SortedDictionary<string, string> files)
    {
        const string there = "refs/remotes/origin/main";
        if (Git(60, false, "cat-file", "-e", there + ":backlog.json").Code != 0) throw new BacklogException("The repository isn't empty and wasn't made by Backlog. Use a new, empty one.");
        var items = Must("ls-tree", "-r", "-z", "--name-only", there).Split('\0').Where(n => ItemName().IsMatch(n)).ToHashSet();
        var created = Git(60, false, "grep", "-m1", "-E", "^created: ", there, "--", "*.md").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l[(there.Length + 1)..].Split(':', 2)).ToDictionary(l => l[0], l => l[1]);
        if (items.All(n => created.TryGetValue(n, out var line) && files.TryGetValue(n, out var mine) && mine.Contains("\n" + line + "\n"))) return;
        throw new BacklogException("The repository holds a different backlog. Use a new, empty one.");
    }

    static string Message(string[] changed, SortedDictionary<string, string> files)
    {
        var items = changed.Where(n => ItemName().IsMatch(n)).ToArray();
        if (items.Length == 1)
        {
            var name = Path.GetFileNameWithoutExtension(items[0]);
            return files.TryGetValue(items[0], out var text) ? $"{name}: {JsonSerializer.Deserialize<string>(text.Split('\n')[1]["title: ".Length..])}" : $"{name} removed";
        }
        return items.Length > 0 ? $"{items.Length} items" : changed.Any(n => n.EndsWith("profile.json")) ? "Profile settings" : "Board order";
    }

    [GeneratedRegex(@"^[^/]+/[A-Z][A-Z0-9]+-\d+\.md$")] private static partial Regex ItemName();

    static void Replace(string file, string text)
    {
        File.WriteAllText(file + ".part", text);
        File.Move(file + ".part", file, true);
    }

    static string Short(string error)
    {
        var lines = error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("hint:")).ToArray();
        return lines.FirstOrDefault(l => l.StartsWith("fatal:") || l.StartsWith("remote:") || l.Contains("error:")) ?? lines.FirstOrDefault() ?? "no reason given";
    }

    string Must(params string[] args)
    {
        var r = Git(60, false, args);
        return r.Code == 0 ? r.Output : throw new BacklogException($"git {args[0]} failed: {Short(r.Error)}");
    }

    (int Code, string Output, string Error) Git(int seconds, bool ask, params string[] args)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Folder };
        // The folder is named outright, so Git can never end up in a repository around it. The user's own signing, hooks and name stay out of it.
        foreach (var a in (string[])["--git-dir=" + Path.Combine(Folder, ".git"), "--work-tree=" + Folder, "-c", "user.name=Backlog", "-c", "user.email=backlog@localhost", "-c", "commit.gpgSign=false",
            "-c", "core.hooksPath=/dev/null", "-c", "core.autocrlf=false", "-c", "core.quotePath=false", "-c", "core.excludesFile=", "-c", "push.gpgSign=false", "-c", "color.ui=false", .. args]) start.ArgumentList.Add(a);
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("GIT_") && k is not ("GIT_SSH" or "GIT_SSH_COMMAND" or "GIT_CONFIG_GLOBAL")).ToArray()) start.Environment.Remove(name);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        if (!ask) { start.Environment["GCM_INTERACTIVE"] = "never"; start.Environment["GIT_ASKPASS"] = "echo"; start.Environment.TryAdd("GIT_SSH_COMMAND", "ssh -o BatchMode=yes"); }
        Process p;
        try { p = Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception) { throw new BacklogException("Git isn't installed. Get it from https://git-scm.com and start Backlog again."); }
        using (p)
        {
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(seconds * 1000))
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                throw new BacklogException($"git {args[0]} took longer than {seconds} seconds.");
            }
            return (p.ExitCode, output.Result, error.Result);
        }
    }
}

using Backlog;

var dir = Path.Combine(Path.GetTempPath(), "backlog-test-" + Guid.NewGuid().ToString("n"));
var checks = 0;
void Is<T>(T got, T want, string what) { checks++; if (!Equals(got, want)) throw new Exception($"{what}: got {got}, want {want}"); }
void Fails(Action a, string part) { checks++; try { a(); } catch (BacklogException e) when (e.Message.Contains(part)) { return; } throw new Exception($"should fail with \"{part}\""); }
EntryEdit Keep(Column c) => new(c.Id, c.Name, null, c.Done);
EntryEdit KeepTag(Tag t) => new(t.Id, t.Name, t.Color);
try
{
    var file = Path.Combine(dir, "backlog.db");
    using (var s = new Store(file))
    {
        foreach (var t in Templates.Names) s.AddProfile(Templates.Make(t, t[..3], t, "#112233"));
        Fails(() => s.AddProfile(Templates.Make("game", "gam", "x", "#112233")), "already used");
        Fails(() => s.AddProfile(Templates.Make("game", "1x", "x", "#112233")), "2 to 8");
        var g = s.FindProfile("GAM");
        var b = s.Load(g.Id);
        var (ideas, done) = (b.Columns[0].Id, b.Columns[^1].Id);

        var one = s.Add(g.Id, "  one\n two ", "a\r\nb");
        Is(one.Title, "one two", "title cleaned"); Is(one.Body, "a\nb", "line endings"); Is(one.Ref, "GAM-1", "ref"); Is(one.ColumnId, ideas, "first column");
        var two = s.Add(g.Id, "two"); var three = s.Add(g.Id, "three");
        string Order(long column) => string.Join(",", s.Load(g.Id).Items.Where(i => i.ColumnId == column).Select(i => i.Number));
        Is(Order(ideas), "3,2,1", "newest on top");
        s.Move(three.Id, ideas, after: one.Id); Is(Order(ideas), "2,1,3", "after");
        s.Move(three.Id, ideas, before: one.Id); Is(Order(ideas), "2,3,1", "before");
        Is(s.Move(two.Id, done).Closed != null, true, "closed"); Is(s.Profiles()[0].Open, 2, "open count");
        Is(s.Move(two.Id, ideas).Closed, null, "reopened");
        Fails(() => s.Add(g.Id, " "), "title"); Is(s.Add(g.Id, "four").Number, 4L, "failed add uses no number");
        var other = s.Load(s.FindProfile("app").Id);
        Fails(() => s.Move(one.Id, other.Columns[0].Id), "column"); Fails(() => s.Update(one.Id, new() { TypeId = other.Types[0].Id }), "type");
        Fails(() => s.Update(one.Id, new() { Labels = [other.Labels[0].Id] }), "label");

        var e = s.Update(one.Id, new() { Priority = 3, TypeId = b.Types[1].Id, Labels = [b.Labels[0].Id, b.Labels[1].Id], BasedOn = one.Rev });
        Is(e.Priority, 3, "priority"); Is(e.Labels.Length, 2, "labels"); Is(e.Body, "a\nb", "body untouched");
        Fails(() => s.Update(one.Id, new() { Body = "x", BasedOn = one.Rev }), "changed somewhere else");

        // settings: drop a column with items, a used type and a used label
        b = s.Load(g.Id);
        ProfileEdit Edit(long? to) => new("GAME", "Game", "#445566", [.. b.Columns.Skip(1).Select(Keep), new(null, "Extra")], [.. b.Types.Skip(2).Select(KeepTag)], [.. b.Labels.Skip(1).Select(KeepTag)], to);
        Fails(() => s.SaveProfile(g.Id, Edit(null)), "still has items");
        Is(s.Load(g.Id).Types.Length, 5, "nothing half saved");
        s.SaveProfile(g.Id, Edit(b.Columns[1].Id));
        e = s.Get("game-1");
        Is(e.ColumnId, b.Columns[1].Id, "items moved"); Is(e.TypeId, null, "type cleared"); Is(e.Labels.Length, 1, "label gone");
        Is(s.Load(g.Id).Columns[^1].Name, "Extra", "column added");
        b = s.Load(g.Id);
        s.SaveProfile(g.Id, new("GAME", "Game", "#445566", [.. b.Columns.Select((c, i) => Keep(c) with { Done = i == 0 })], [], []));
        Is(s.Get("GAME-1").Closed != null, true, "column became done");

        s.SetDeleted(one.Id, true); Is(s.Get(one.Id).Deleted != null, true, "deleted"); s.SetDeleted(one.Id, false); Is(s.Get(one.Id).Deleted, null, "restored");

        // a second program
        var seen = s.OutsideChanges();
        s.Add(g.Id, "mine"); Is(s.OutsideChanges(), seen, "own change is not outside");
        using (var second = new Store(file)) second.Add(g.Id, "theirs");
        Is(s.OutsideChanges() != seen, true, "outside change seen");

        s.BackupDaily(); s.BackupDaily();
        using (var copy = new Store(Directory.GetFiles(Path.Combine(dir, "backups")).Single())) Is(copy.Load(g.Id).Items.Length, s.Load(g.Id).Items.Length, "backup complete");
        s.DeleteProfile(g.Id); Is(s.Profiles().Length, 2, "profile deleted");
    }
    // many programs at once, on a new file
    var race = Path.Combine(dir, "race.db");
    Parallel.For(0, 8, n => { using var s = new Store(race); });
    using (var s = new Store(race)) s.AddProfile(Templates.Make("simple", "RACE", "race", "#112233"));
    Parallel.For(0, 8, n => { using var s = new Store(race); for (var i = 0; i < 20; i++) s.Add(1, $"{n} {i}"); });
    using (var s = new Store(race)) Is(s.Load(1).Items.Select(i => i.Number).Distinct().Count(), 160, "no lost items");

    // the Git copy
    string Run(string folder, params string[] a) { using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", ["-C", folder, "-c", "user.name=t", "-c", "user.email=t@t", .. a]) { RedirectStandardOutput = true })!; var o = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(); return p.ExitCode == 0 ? o : throw new Exception($"git {a[0]}: {p.ExitCode}"); }
    string Dir(string name) => Directory.CreateDirectory(Path.Combine(dir, name)).FullName;
    var bare = Dir("remote.git"); Run(bare, "init", "-q", "--bare", "-b", "main");
    var mine = Path.Combine(Dir("mine"), "backlog.db");
    var git = new GitCopy(mine);
    using (var s = new Store(mine))
    {
        var g = s.AddProfile(Templates.Make("game", "GAME", "Game: \"quoted\" [x]", "#112233"));
        s.AddProfile(Templates.Make("simple", "CON", "Reserved name", "#112233"));
        var b = s.Load(g.Id);
        var one = s.Add(g.Id, "Tricky: \"q\" \\ åäö #1", "---\ncreated: \"x\"\n---\n\n  spaced \n\n", null, b.Types[2].Id, 4, [b.Labels[0].Id, b.Labels[2].Id]);
        var two = s.Add(g.Id, "two"); s.Add(g.Id, "three"); s.SetDeleted(s.Add(g.Id, "gone").Id, true); s.Move(two.Id, b.Columns[^1].Id);
        Is(git.Sync().Saved, null, "off does nothing"); Is(Directory.Exists(Path.Combine(dir, "mine", "git")), false, "off makes no folder");
        Fails(() => git.Save(new(true, "https://me:secret@example.com/x.git")), "token"); Fails(() => git.Save(new(true, "--upload-pack=x")), "address");
        git.Save(new(true, "")); Is(git.Sync().Error, null, "local only"); Is(git.Status.Saved != null, true, "time kept");
        var local = Path.Combine(dir, "mine", "git");
        Is(Run(local, "rev-list", "--count", "HEAD"), "1", "one commit"); git.Sync(); Is(Run(local, "rev-list", "--count", "HEAD"), "1", "nothing new, no commit");
        git.Save(new(true, bare)); Is(git.Sync().Error, null, "pushed"); Is(Run(bare, "rev-parse", "main"), Run(local, "rev-parse", "HEAD"), "remote has it");
        s.Update(two.Id, new() { Title = "Two better" }); git.Sync(); Is(Run(bare, "log", "-1", "--format=%an %s", "main"), "Backlog GAME-2: Two better", "message");

        // back from Git into an empty database: the same files come out
        var clone = Path.Combine(dir, "clone"); Run(dir, "clone", "-q", bare, clone);
        using (var back = new Store(Path.Combine(Dir("back"), "backlog.db")))
        {
            Is(back.Import(clone), 4, "imported");
            Is(string.Join("\u0001", back.Files().Select(f => f.Key + "\u0002" + f.Value)), string.Join("\u0001", s.Files().Select(f => f.Key + "\u0002" + f.Value)), "round trip");
            Is(back.Get("GAME-1").Body, one.Body, "body exact"); Is(back.Add(back.FindProfile("GAME").Id, "next").Number, 5L, "numbering goes on");
            Fails(() => back.Import(clone), "already has profiles");
        }
        Fails(() => s.Import(dir), "no backlog.json");
        // the restored one may go on in the same repository (it has all items); a different backlog may not
        var again = new GitCopy(Path.Combine(dir, "back", "backlog.db")); again.Save(new(true, bare)); Is(again.Sync().Error, null, "restored copy continues");
        s.Add(g.Id, "other five"); Is(git.Sync().Error!.Contains("different backlog"), true, "different backlog refused");
        Is(Run(bare, "log", "-1", "--format=%s", "main") != "GAME-5: other five", true, "nothing overwritten");

        // someone edits on the website
        var web = Dir("web.git"); Run(web, "init", "-q", "--bare", "-b", "main"); git.Save(new(true, web)); Is(git.Sync().Error, null, "second remote");
        var edit = Path.Combine(dir, "edit"); Run(dir, "clone", "-q", web, edit); File.WriteAllText(Path.Combine(edit, "README.md"), "web edit"); Run(edit, "commit", "-qam", "web edit"); Run(edit, "push", "-q");
        s.Update(one.Id, new() { Title = "after web edit" }); Is(git.Sync().Error, null, "website edit doesn't block"); Is(Run(web, "log", "--format=%s", "main").Contains("web edit"), true, "their edit stays in the history");
        Is(Run(web, "show", "main:README.md").StartsWith("# Backlog"), true, "ours wins");

        // a repository with something else in it, and one that isn't there
        var code = Dir("code.git"); Run(code, "init", "-q", "--bare", "-b", "main"); var src = Path.Combine(dir, "src"); Run(dir, "clone", "-q", code, src); File.WriteAllText(Path.Combine(src, "game.cs"), "code"); Run(src, "add", "."); Run(src, "commit", "-qm", "code"); Run(src, "push", "-q", "origin", "HEAD:main");
        git.Save(new(true, code)); Is(git.Sync().Error!.Contains("wasn't made by Backlog"), true, "code repository refused"); Is(Run(code, "ls-tree", "--name-only", "main"), "game.cs", "code untouched");
        git.Save(new(true, Path.Combine(dir, "nowhere"))); s.Add(g.Id, "offline"); Is(git.Sync().Error!.StartsWith("Git can't upload"), true, "unreachable"); Is(Run(local, "log", "-1", "--format=%s"), "GAME-6: offline", "still committed here");
        git.Save(new(true, web)); Is(git.Sync().Error, null, "catches up");
        s.DeleteProfile(g.Id); git.Sync(); Is(Run(web, "ls-tree", "--name-only", "main").Contains("GAME"), false, "deleted profile leaves");
        Parallel.For(0, 4, _ => new GitCopy(mine).Sync()); Is(git.Status.Error, null, "taking turns");
    }
    Console.WriteLine($"{checks} checks passed");
}
finally { foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories) : []) File.SetAttributes(f, FileAttributes.Normal); try { Directory.Delete(dir, true); } catch (DirectoryNotFoundException) { } }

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
    Console.WriteLine($"{checks} checks passed");
}
finally { try { Directory.Delete(dir, true); } catch (DirectoryNotFoundException) { } }

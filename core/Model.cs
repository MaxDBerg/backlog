namespace Backlog;

public sealed record Profile(long Id, string Key, string Name, string Color, int Open);
public sealed record Column(long Id, string Name, bool Done);
public sealed record Tag(long Id, string Name, string Color);

/// <summary>One backlog item. Rev goes up with every change, so a stale description can't overwrite a newer one.</summary>
public sealed record Item(long Id, string Ref, long Number, string Title, string Body, long ColumnId, long? TypeId, int Priority,
    long[] Labels, string Created, string Updated, string? Closed, string? Deleted, long Rev);

public sealed record Board(Profile Profile, Column[] Columns, Tag[] Types, Tag[] Labels, Item[] Items);

/// <summary>Changes to an item. Null means: leave as it is.</summary>
public sealed record ItemChange
{
    public string? Title { get; init; }
    public string? Body { get; init; }
    /// <summary>0 = no type.</summary>
    public long? TypeId { get; init; }
    public int? Priority { get; init; }
    public long[]? Labels { get; init; }
    /// <summary>The Rev the change was based on. Set it to be refused when someone else changed the item since.</summary>
    public long? BasedOn { get; init; }
}

/// <summary>A column, type or label as edited in the profile settings. Id null means new.</summary>
public sealed record EntryEdit(long? Id, string Name, string? Color = null, bool Done = false);

/// <param name="MoveTo">Where the items of removed columns go (a column id that stays).</param>
public sealed record ProfileEdit(string Key, string Name, string Color, EntryEdit[] Columns, EntryEdit[] Types, EntryEdit[] Labels, long? MoveTo = null);

/// <summary>An error whose text is meant for the user.</summary>
public class BacklogException(string message) : Exception(message);
public sealed class ConflictException() : BacklogException("This item was changed somewhere else in the meantime.");

public static class Priorities
{
    public static readonly string[] Names = ["none", "low", "medium", "high", "urgent"];
}

public static class Templates
{
    public static readonly string[] Names = ["game", "application", "simple"];
    static EntryEdit E(string name, string color) => new(null, name, color);
    static EntryEdit[] Columns(params string[] names) => [.. names.Select((n, i) => new EntryEdit(null, n, Done: i == names.Length - 1))];

    public static ProfileEdit Make(string template, string key, string name, string color) => template switch
    {
        "game" => new(key, name, color, Columns("Ideas", "Backlog", "Next up", "In progress", "Testing", "Done"),
            [E("Idea", "#b7791f"), E("Feature", "#2f855a"), E("Bug", "#c53030"), E("Balance", "#6b46c1"), E("Content", "#2b6cb0")],
            [E("Gameplay", "#2f855a"), E("Art", "#b83280"), E("Audio", "#6b46c1"), E("UI", "#2b6cb0"), E("Performance", "#c05621")]),
        "application" => new(key, name, color, Columns("Ideas", "Backlog", "In progress", "Review", "Done"),
            [E("Idea", "#b7791f"), E("Feature", "#2f855a"), E("Bug", "#c53030"), E("Chore", "#4a5568")],
            [E("UI", "#2b6cb0"), E("Data", "#2c7a7b"), E("Performance", "#c05621")]),
        "simple" => new(key, name, color, Columns("To do", "Doing", "Done"), [E("Task", "#2b6cb0"), E("Idea", "#b7791f")], []),
        _ => throw new BacklogException($"Unknown template \"{template}\". Choose: {string.Join(", ", Names)}.")
    };
}

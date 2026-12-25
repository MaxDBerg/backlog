using System.Text.Json;

namespace Backlog;

/// <summary>What the page can ask for. Arguments and answers are JSON.</summary>
sealed class Api(Store store)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    sealed record ById(long Id);
    sealed record NewProfile(string Template, string Key, string Name, string Color);
    sealed record SaveProfile(long Id, ProfileEdit Edit);
    sealed record NewItem(long ProfileId, string Title, string? Body, long? ColumnId, long? TypeId, int Priority, long[]? Labels);
    sealed record Update(long Id, ItemChange Change);
    sealed record Move(long Id, long ColumnId, long? Before, long? After);
    sealed record Delete(long Id, bool Deleted);

    public object? Call(string method, JsonElement args)
    {
        T A<T>() => args.Deserialize<T>(Json)!;
        switch (method)
        {
            case "profiles": return store.Profiles();
            case "board": return store.Load(A<ById>().Id);
            case "addProfile": { var a = A<NewProfile>(); return store.AddProfile(Templates.Make(a.Template, a.Key, a.Name, a.Color)); }
            case "saveProfile": { var a = A<SaveProfile>(); store.SaveProfile(a.Id, a.Edit); return null; }
            case "deleteProfile": store.DeleteProfile(A<ById>().Id); return null;
            case "addItem": { var a = A<NewItem>(); return store.Add(a.ProfileId, a.Title, a.Body ?? "", a.ColumnId, a.TypeId, a.Priority, a.Labels); }
            case "updateItem": { var a = A<Update>(); return store.Update(a.Id, a.Change); }
            case "moveItem": { var a = A<Move>(); return store.Move(a.Id, a.ColumnId, a.Before, a.After); }
            case "deleteItem": { var a = A<Delete>(); return store.SetDeleted(a.Id, a.Deleted); }
            default: throw new BacklogException($"Unknown request {method}.");
        }
    }
}

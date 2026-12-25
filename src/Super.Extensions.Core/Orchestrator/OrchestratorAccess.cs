using System.Text.Json;

namespace Super.Orchestrator;

internal sealed record FolderEntry(long Id, string Path);

/// <summary>An account or a group in one folder, with its own and its inherited roles.</summary>
internal sealed record FolderAccount(long Id, string Name, string? Type, IReadOnlyList<string> Roles);

/// <summary>An asset without its value. PerAccount means that only accounts with a value of their own can read it.</summary>
internal sealed record FolderAsset(long Id, string Name, string? Type, bool PerAccount);

// Reads for the access report. They only list names, never the value of an asset or a credential.
public sealed partial class OrchestratorClient
{
    private const string OData = "UiPath.Server.Configuration.OData.";

    internal async Task<IReadOnlyList<FolderEntry>> FoldersAsync(CancellationToken cancellation)
    {
        var folders = new List<FolderEntry>();
        await ReadPagesAsync("Folders", "Id,FullyQualifiedName", null, 100, 100,
            item => folders.Add(new(NextId(item, folders.LastOrDefault()?.Id), Name(item, "FullyQualifiedName"))), cancellation).ConfigureAwait(false);
        return folders;
    }

    internal async Task<IReadOnlyList<FolderAccount>> FolderAccountsAsync(FolderEntry folder, CancellationToken cancellation)
    {
        var accounts = new List<FolderAccount>();
        await ReadPagesAsync(FormattableString.Invariant($"Folders/{OData}GetUsersForFolder(key={folder.Id},includeInherited=true)"),
            null, OrchestratorFolder.ById(folder.Id), 100, 100, item =>
            {
                var user = item.GetProperty("UserEntity");
                accounts.Add(new(NextId(user, accounts.LastOrDefault()?.Id), Name(user, "UserName"), Optional(user, "Type"),
                    item.GetProperty("Roles").EnumerateArray().Select(role => Name(role, "Name")).ToArray()));
            }, cancellation, expand: "UserEntity,Roles").ConfigureAwait(false);
        return accounts;
    }

    internal async Task<IReadOnlyList<FolderAsset>> FolderAssetsAsync(FolderEntry folder, CancellationToken cancellation)
    {
        var assets = new List<FolderAsset>();
        await ReadPagesAsync("Assets", "Id,Name,ValueType,ValueScope,HasDefaultValue", OrchestratorFolder.ById(folder.Id), 100, 100,
            item => assets.Add(new(NextId(item, assets.LastOrDefault()?.Id), Name(item, "Name"), Optional(item, "ValueType"),
                Optional(item, "ValueScope") is { } scope && scope != "Global" &&
                !(item.TryGetProperty("HasDefaultValue", out var shared) && shared.ValueKind == JsonValueKind.True))),
            cancellation).ConfigureAwait(false);
        return assets;
    }

    /// <summary>IDs of the accounts that have a value of their own, by asset ID.</summary>
    internal async Task<IReadOnlyDictionary<long, long[]>> AssetAccountsAsync(FolderEntry folder, CancellationToken cancellation)
    {
        var accounts = new Dictionary<long, long[]>();
        await ReadPagesAsync("Assets", "Id", OrchestratorFolder.ById(folder.Id), 100, 100,
            item => accounts.Add(NextId(item, null), item.GetProperty("UserValues").EnumerateArray()
                .Select(value => value.GetProperty("UserId").GetInt64()).ToArray()),
            // The entries hold the values too. The nested selection keeps them out of the answer.
            cancellation, "ValueScope eq 'PerRobot'", expand: "UserValues($select=UserId)").ConfigureAwait(false);
        return accounts;
    }

    // Pages that overlap can also have a gap, so the IDs must keep growing.
    private static long NextId(JsonElement item, long? last)
    {
        long id = item.GetProperty("Id").GetInt64();
        return id > (last ?? 0) ? id : throw OrchestratorException.InvalidResponse();
    }

    private static string Name(JsonElement item, string property) =>
        item.GetProperty(property).GetString() is { Length: > 0 } name ? name : throw OrchestratorException.InvalidResponse();

    private static string? Optional(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

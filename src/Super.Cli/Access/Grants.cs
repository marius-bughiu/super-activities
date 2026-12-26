using System.Text.Json;
using System.Text.Json.Serialization;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Cli.Access;

internal sealed record GrantedAccount(string Name, IReadOnlyList<string> Roles, string? Type = null)
{
    /// <summary>The collector writes this if Orchestrator did not say what the account is.</summary>
    internal const string UnknownType = "Unknown";

    // A file written by hand does not have to name the type.
    internal bool IsRobot => Type is null or "DirectoryRobot" or "Robot";
}

/// <summary>Accounts is null if every account of the folder can read the asset.</summary>
internal sealed record GrantedAsset(string Name, string? Type = null, IReadOnlyList<string>? Accounts = null);

/// <summary>Unread names the lists that Orchestrator refused or that failed. The others are complete.</summary>
internal sealed record GrantedFolder(string Path, IReadOnlyList<string> Unread, IReadOnlyList<GrantedAccount> Accounts, IReadOnlyList<GrantedAsset> Assets);

/// <summary>Who can work in which folder and which assets are there, as of one moment.</summary>
internal sealed record Grants(string Type, string SchemaVersion, string Collected, IReadOnlyList<GrantedFolder> Folders)
{
    internal const string TypeName = "io.github.marius_bughiu.super.access.grants";
    private const int MaxBytes = 256 * 1024 * 1024;
    internal const string AccountList = "accounts", TypeList = "accountTypes";
    private const string AssetList = "assets", OwnValueList = "accountAssets";

    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    internal bool Complete => Folders.All(folder => folder.Unread.Count == 0);

    internal byte[] ToJson() => [.. JsonSerializer.SerializeToUtf8Bytes(this, Options), (byte)'\n'];

    internal static async Task<Grants> LoadAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException("The grants file is larger than 256 MiB.");
        Grants? grants;
        try { grants = await JsonSerializer.DeserializeAsync<Grants>(stream, Options, token); }
        // The message of the parser can repeat a part of the text.
        catch (JsonException) { throw new InvalidDataException("The grants file is not valid. Compare it with the schema."); }
        if (grants is not { Type: TypeName } || !grants.SchemaVersion.StartsWith("1.", StringComparison.Ordinal) ||
            !EventRecord.ZonedTime().IsMatch(grants.Collected) || grants.Folders.Any(static folder => folder is null ||
                string.IsNullOrWhiteSpace(folder.Path) || folder.Accounts.Any(static account => account is null || string.IsNullOrWhiteSpace(account.Name)) ||
                folder.Assets.Any(static asset => asset is null || string.IsNullOrWhiteSpace(asset.Name))))
            throw new InvalidDataException("The grants file is not valid. Compare it with the schema.");
        if (grants.Folders.GroupBy(folder => folder.Path, StringComparer.OrdinalIgnoreCase).Any(group => group.Skip(1).Any()))
            throw new InvalidDataException("The grants file names a folder twice.");
        return grants;
    }

    /// <summary>Reads all folders that the identity can see. A list that fails is named in the file, so that it is never taken for empty.</summary>
    internal static async Task<Grants> CollectAsync(OrchestratorClient client, DateTimeOffset now, CancellationToken token)
    {
        var folders = new List<GrantedFolder>();
        foreach (var folder in await client.FoldersAsync(token))
        {
            var unread = new List<string>();
            var accounts = await Try(AccountList, () => client.FolderAccountsAsync(folder, token), []);
            // The example of UiPath for this request has no type. Taking everybody for a robot would report people and groups.
            if (accounts.Any(account => account.Type == null)) unread.Add(TypeList);
            var assets = await Try(AssetList, () => client.FolderAssetsAsync(folder, token), []);
            var names = accounts.ToDictionary(account => account.Id, account => account.Name);
            IReadOnlyDictionary<long, long[]> owners = assets.Any(asset => asset.PerAccount)
                ? await Try(OwnValueList, () => client.AssetAccountsAsync(folder, token), new Dictionary<long, long[]>()) : new Dictionary<long, long[]>();
            // Without its accounts, such an asset would look like one for everybody.
            if (assets.Any(asset => asset.PerAccount && !owners.ContainsKey(asset.Id)) && !unread.Contains(OwnValueList)) unread.Add(OwnValueList);
            folders.Add(new(folder.Path, unread,
                accounts.OrderBy(account => account.Name, StringComparer.Ordinal)
                    .Select(account => new GrantedAccount(account.Name, account.Roles.Order(StringComparer.Ordinal).Distinct().ToArray(), account.Type ?? GrantedAccount.UnknownType)).ToArray(),
                assets.Where(asset => !asset.PerAccount || owners.ContainsKey(asset.Id)).OrderBy(asset => asset.Name, StringComparer.Ordinal)
                    .Select(asset => new GrantedAsset(asset.Name, asset.Type, asset.PerAccount
                        ? owners[asset.Id].Where(names.ContainsKey).Select(id => names[id]).Order(StringComparer.Ordinal).ToArray() : null)).ToArray()));

            async Task<T> Try<T>(string list, Func<Task<T>> read, T empty)
            {
                try { return await read(); }
                // After a refused sign-in every other request would fail too.
                catch (OrchestratorException failure) when (failure.StatusCode != System.Net.HttpStatusCode.Unauthorized)
                {
                    unread.Add(list);
                    return empty;
                }
            }
        }
        return new(TypeName, "1.0.0", now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            folders.OrderBy(folder => folder.Path, StringComparer.Ordinal).ToArray());
    }
}

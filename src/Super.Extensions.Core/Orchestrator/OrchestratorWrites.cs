using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Orchestrator;

// Changes stay internal until a user needs one. Each names the permission that it requires, and SendAsync
// states when a request is repeated.
public sealed partial class OrchestratorClient
{
    /// <summary>
    /// Replace the value of a text asset that has one value for all Robots. This needs Assets: View and Assets: Edit in the
    /// folder. The asset has to exist, so the identity never needs Assets: Create.
    /// </summary>
    /// <returns>
    /// False if the asset no longer holds <paramref name="expected"/>, and then nothing was changed. Orchestrator cannot
    /// compare and change in one request, so a writer between the two requests stays unnoticed.
    /// </returns>
    internal async Task<bool> ReplaceTextAssetAsync(OrchestratorFolder folder, string name, string expected, string value, CancellationToken cancellation)
    {
        JsonObject? asset = null;
        // PUT replaces the whole asset, so read all of its fields, such as the description and the tags.
        await ReadPagesAsync("Assets", null, folder, 2, 2, item =>
        {
            if (IsGlobalText(item, name)) asset = JsonNode.Parse(item.GetRawText())!.AsObject();
        }, cancellation, $"Name eq {Literal(name)}", 1).ConfigureAwait(false);
        if (asset?["Id"] is not JsonValue number || !number.TryGetValue(out long id)) throw NoTextAsset();
        var current = asset["StringValue"]?.GetValue<string>();
        // An earlier request without an answer can have arrived after all.
        if (current == value) return true;
        if (current != expected) return false;
        asset["StringValue"] = value;
        using var answer = await SendAsync(HttpMethod.Put, new Uri(_transport.Resource, FormattableString.Invariant($"odata/Assets({id})")),
            folder, Encoding.UTF8.GetBytes(asset.ToJsonString()), cancellation).ConfigureAwait(false);
        return true;
    }

    private static bool IsGlobalText(JsonElement item, string name) => item.GetProperty("Name").GetString() == name &&
        item.GetProperty("ValueType").GetString() == "Text" && item.GetProperty("ValueScope").GetString() == "Global";

    private static OrchestratorException NoTextAsset() => new("Expected one Text asset with a single value for all Robots.");
}

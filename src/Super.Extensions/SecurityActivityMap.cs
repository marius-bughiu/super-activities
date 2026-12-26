using System.Text.Json;

namespace Super.Extensions;

// Classify local operations by exact CLR type name. Keep the defaults to steps that
// run once per file, message or query. tools/siem checks each name against pinned UiPath archives.
internal sealed class SecurityActivityMap
{
    // The project setting of the Siem package. The audit trail follows it too, so that both name a step alike.
    internal const string SettingKey = "Super.Siem.ActivityMap";

    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["UiPath.Core.Activities.GetRobotCredential"] = "credential.read",
        ["UiPath.Activities.System.GetUsernamePasswordX"] = "credential.read",
        ["UiPath.Credentials.Activities.GetSecureCredential"] = "credential.read",
        ["UiPath.Credentials.Activities.GetCredential"] = "credential.read",
        ["UiPath.Core.Activities.GetRobotAsset"] = "asset.read",
        ["UiPath.Core.Activities.GetSecret"] = "secret.read",

        ["UiPath.Web.Activities.HttpClient"] = "http.request",
        ["UiPath.Web.Activities.Http.NetHttpRequest"] = "http.request",
        ["UiPath.Core.Activities.OrchestratorHttpRequest"] = "http.request",
        ["UiPath.Activities.System.FileOperations.DownloadFileFromUrl"] = "http.request",

        ["UiPath.Mail.SMTP.Activities.SendMail"] = "mail.send",
        ["UiPath.Mail.Outlook.Activities.SendOutlookMail"] = "mail.send",
        ["UiPath.Mail.Exchange.Activities.SendExchangeMail"] = "mail.send",
        ["UiPath.Mail.Activities.Business.SendMailX"] = "mail.send",
        ["UiPath.MicrosoftOffice365.Activities.Mail.SendMail"] = "mail.send",
        ["UiPath.MicrosoftOffice365.Activities.Mail.SendMailConnections"] = "mail.send",
        ["UiPath.GSuite.Activities.SendEmail"] = "mail.send",
        ["UiPath.GSuite.Activities.SendEmailConnections"] = "mail.send",

        ["UiPath.Core.Activities.WriteTextFile"] = "file.write",
        ["UiPath.Core.Activities.AppendLine"] = "file.write",
        ["UiPath.Core.Activities.MoveFile"] = "file.move",
        ["UiPath.Core.Activities.Delete"] = "file.delete",
        ["UiPath.Core.Activities.DeleteFileX"] = "file.delete",
        ["UiPath.Core.Activities.DeleteFolderX"] = "file.delete",

        ["UiPath.Core.Activities.StartProcess"] = "process.start",
        ["UiPath.Core.Activities.InvokeCode"] = "code.invoke",
        ["UiPath.Core.Activities.InvokeVBScript"] = "code.invoke",
        // Leave out the ExecutePowerShell step that this activity schedules inside itself.
        ["UiPath.Core.Activities.InvokePowerShell`1"] = "powershell.invoke",
        ["UiPath.Python.Activities.LoadScript"] = "python.invoke",
        ["UiPath.Python.Activities.RunScript"] = "python.invoke",
        ["UiPath.Python.Activities.InvokeMethod"] = "python.invoke",

        ["UiPath.Database.Activities.ExecuteQuery"] = "database.execute",
        ["UiPath.Database.Activities.ExecuteNonQuery"] = "database.execute",
        ["UiPath.Database.Activities.InsertDataTable"] = "database.execute",
        ["UiPath.Database.Activities.BulkInsert"] = "database.execute",
        ["UiPath.Database.Activities.BulkUpdate"] = "database.execute",

        // One event per application scope. Clicks and typing inside it would dominate the volume.
        ["UiPath.UIAutomationNext.Activities.NApplicationCard"] = "ui.target",

        ["UiPath.MLServices.Activities.MLSkills"] = "ai.invoke",
        ["UiPath.Semantic.Activities.NUITask"] = "ai.invoke",
        ["UiPath.OpenAI.IntegrationService.Activities.GenerateChatCompletion"] = "ai.invoke",
        ["UiPath.OpenAI.IntegrationService.Activities.GenerateTextCompletion"] = "ai.invoke",
        ["UiPath.MicrosoftAzureOpenAI.IntegrationService.Activities.GenerateChatCompletion"] = "ai.invoke",
        ["UiPath.MicrosoftAzureOpenAI.IntegrationService.Activities.GenerateTextCompletion"] = "ai.invoke",
    };

    internal static readonly SecurityActivityMap Default = new(new(StringComparer.Ordinal));
    private readonly Dictionary<string, string> _overrides;
    private SecurityActivityMap(Dictionary<string, string> overrides) => _overrides = overrides;

    internal static IReadOnlyDictionary<string, string> Defaults => Known;

    /// <summary>The full name, without the type arguments of a generic activity.</summary>
    internal static string TypeName(Type type) =>
        (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName ?? string.Empty;

    internal const string Secret = "secret.read", Credential = "credential.read", Asset = "asset.read";
    private static bool IsSecretRead(string? kind) => kind is Secret or Credential or Asset;

    /// <summary>
    /// How a step reads secrets, or null. A label that names more secret outputs wins over the one of the default map, and
    /// no label can hide that a step reads them.
    /// </summary>
    internal string? SecretKind(string clrType, string? rule)
    {
        string? own = _overrides.GetValueOrDefault(clrType), known = Known.GetValueOrDefault(clrType);
        // Each has a SecureString output for the secret. Their String outputs hold the same value or ordinary data.
        if (clrType is "Super.Http.Activities.GetOAuthToken" or "Super.Http.Activities.CreateJwt" or "Super.Config.Activities.GetConfigValue") known = Asset;
        bool Is(string kind) => rule == kind || own == kind || known == kind;
        return Is(Secret) ? Secret : Is(Credential) ? Credential : Is(Asset) ? Asset : null;
    }

    // No UiPath type identifies an MCP call by itself, so mcp.invoke is available to overrides only.
    internal static string Kind(string value) =>
        value is "off" or "mcp.invoke" || Known.ContainsValue(value)
            ? value : throw new FormatException("Choose a supported security event or off.");

    internal string? Classify(string clrType, string? rule = null)
    {
        string? kind = rule ?? _overrides.GetValueOrDefault(clrType) ?? Known.GetValueOrDefault(clrType);
        return kind == "off" ? null : kind;
    }

    // Relabeling an activity that reads credentials or assets must never widen which inputs it may record.
    internal bool ReadsSecret(string clrType, string kind) => IsSecretRead(kind) ||
        IsSecretRead(Known.GetValueOrDefault(clrType)) || IsSecretRead(_overrides.GetValueOrDefault(clrType));

    internal static string Validate(string? json)
    {
        if (json != null && RedactionSettings.IsAsset(json)) return string.Empty;
        try { Parse(json); return string.Empty; }
        catch (FormatException ex) { return ex.Message; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return "Enter a JSON object of type names and security events, or asset:Name.";
        }
    }

    internal static SecurityActivityMap Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        if (json.Length > 65536) throw new FormatException("Limit the activity map to 65,536 characters.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new FormatException("Enter a JSON object of type names and security events.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in document.RootElement.EnumerateObject())
        {
            // A type name has a namespace. A pattern or a typo should fail rather than match nothing.
            if (values.Count == 256 || item.Name.Length > 512 || !item.Name.Contains('.') ||
                item.Name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '*' or '?') ||
                item.Value.ValueKind != JsonValueKind.String || !values.TryAdd(item.Name, Kind(item.Value.GetString()!)))
                throw new FormatException("Map up to 256 full type names to security events.");
        }
        return new(values);
    }
}

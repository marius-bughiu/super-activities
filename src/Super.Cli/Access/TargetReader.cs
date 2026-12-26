using System.Data.Common;
using System.Text.RegularExpressions;

namespace Super.Cli.Access;

/// <summary>
/// One thing that a process reached. Without a name, Kind is the event that did not say what it reached. AnyKind is true
/// for an asset if nothing says whether it is a credential, a secret or another asset.
/// </summary>
internal readonly record struct Target(string Kind, string? Name, bool AnyKind = false);

/// <summary>
/// Finds the systems in the recorded inputs. Only the parts that name a system are copied, such as the host of a URL.
/// Paths, queries, user names, commands and connection strings stay out, so they cannot carry a secret into a report.
/// </summary>
internal static partial class TargetReader
{
    /// <summary>A read of the Windows Credential Manager. It says nothing about the assets in Orchestrator.</summary>
    internal const string WindowsCredential = "credential.read.windows";

    internal static IReadOnlyList<Target> Read(EventRecord record)
    {
        string kind = record.Event!;
        // A rule can give a step another event, but its class still says what it reads. An AI record is no action of the step itself.
        if (EventRecord.IsAction(kind) && kind != "ai.call") kind = ReadOf(record.ClrType) ?? kind;
        if (kind is "credential.read" or "asset.read" or "secret.read")
        {
            string? asset = record.Values.Find(value => Is(value.Name, "AssetName")).Value;
            if (!string.IsNullOrWhiteSpace(asset) && !SafeText.IsHidden(asset)) return [new(kind[..kind.IndexOf('.')], asset)];
            return [new(record.ClrType is "UiPath.Credentials.Activities.GetCredential" or "UiPath.Credentials.Activities.GetSecureCredential"
                ? WindowsCredential : kind, null)];
        }

        var targets = new List<Target>();
        // True if a field should name something, but does not.
        bool open = false;
        // Inputs that say where this action went.
        int places = 0;
        if (kind == "ai.call")
        {
            string? provider = Shown(record.AiProvider);
            if (record.AiServer is { } server) Add(new("ai", SafeText.IsHidden(server) ? null : Host(server) ?? (Plain().IsMatch(server) && !HasArguments(server) ? server : null)));
            else if (provider != null) Add(new("ai", provider));
            // A model alone does not say where it runs.
            if (targets.Count != 0) places++;
            if (Shown(record.AiModel) is { } model) targets.Add(new("model", provider != null ? $"{provider}/{model}" : model));
        }
        bool file = kind.StartsWith("file.", StringComparison.Ordinal);
        foreach (var (input, text) in record.Values)
        {
            string value = text.Trim();
            var target = Read(kind, input, value, out bool partly);
            if (target != null) Add(target.Value);
            open |= partly;
            // A share that nobody can read.
            if (value.StartsWith(@"\\", StringComparison.Ordinal) && !DrivePath().IsMatch(value) && target?.Kind != "share") open = true;
            // A local path is no other system, so a file operation needs no target if all its places are known.
            if (Leads(kind, input, target?.Kind) && (target?.Name != null || file && IsLocal(value))) places++;
            else if (file && IsPath(input)) open = true;
        }
        // Only an action has to name something. A field that is there and hidden counts for every event.
        if (open || EventRecord.IsAction(kind) && places < (file && HasTwoPlaces(kind, record.ClrType) ? 2 : 1)) targets.Add(new(kind, null));
        return targets.Distinct().ToArray();

        void Add(Target target)
        {
            if (target.Kind == "asset.read") targets.Add(target);
            else if (string.IsNullOrWhiteSpace(target.Name)) open = true;
            else targets.Add(target);
        }

        string? Shown(string? text)
        {
            if (text == null || !SafeText.IsHidden(text)) return text;
            open = true;
            return null;
        }
    }

    // Whether this input can say where an action went. A URL in the text for a file or in a mail does not.
    private static bool Leads(string kind, string input, string? target) => kind switch
    {
        _ when kind.StartsWith("file.", StringComparison.Ordinal) => IsPath(input),
        _ when kind == "mcp.invoke" || kind.StartsWith("ai.", StringComparison.Ordinal) => target == "ai",
        "database.execute" => target == "database",
        "process.start" => Is(input, "FileName") || Is(input, "Application"),
        "mail.send" => Is(input, "Server") || Is(input, "Host"),
        _ => true
    };

    // The default map of M.Super.Extensions has the same classes.
    private static string? ReadOf(string? type) => type switch
    {
        "UiPath.Core.Activities.GetRobotCredential" or "UiPath.Activities.System.GetUsernamePasswordX" or
            "UiPath.Credentials.Activities.GetCredential" or "UiPath.Credentials.Activities.GetSecureCredential" => "credential.read",
        "UiPath.Core.Activities.GetRobotAsset" => "asset.read",
        "UiPath.Core.Activities.GetSecret" => "secret.read",
        _ => null
    };

    // The inputs of the file activities of UiPath.
    private static bool IsPath(string name) => Is(name, "FileName") || Is(name, "FilePath") || Is(name, "Path") || Is(name, "Destination") ||
        Is(name, "From") || Is(name, "To") || Is(name, "Target");

    // A new name stays in the folder of the file.
    private static bool HasTwoPlaces(string kind, string? type) =>
        kind == "file.move" ? type != "UiPath.Core.Activities.RenameFileX" : type == "UiPath.Core.Activities.CopyFile";

    // A marker behind a drive does not hide the place. In any other path it can stand for a server.
    private static bool IsLocal(string path) => DrivePath().IsMatch(path) || LocalUrl().IsMatch(path) || LocalPath().IsMatch(path) && !SafeText.IsHidden(path);

    // Partly is true if the value names something else that nobody can read.
    private static Target? Read(string kind, string name, string value, out bool partly)
    {
        partly = false;
        // Super replaced the name. An unnamed read keeps every asset possible.
        if (SafeText.IsHidden(value) && IsName(name)) return Is(name, "AssetName") ? new("asset.read", null, AnyKind: true) : new(kind, null);
        if (Share(value) is { } share) return new("share", share);
        bool database = kind == "database.execute";
        if (Is(name, "ConnectionString")) return new("database", Database(value, out partly));
        if (Is(name, "QueueName") || Is(name, "QueueType")) return new("queue", value);
        if (Is(name, "BucketName") || Is(name, "StorageBucketName")) return new("bucket", value);
        if (Is(name, "AssetName")) return new("asset", value, AnyKind: true);
        if (Is(name, "Application")) return new("application", ApplicationName().IsMatch(value) && !HasArguments(value) ? value : Program(value));
        // file:/// has no server. With a fourth slash it can have one.
        if (LocalUrl().IsMatch(value)) return null;
        if (Scheme().IsMatch(value)) return new(kind.StartsWith("ai.", StringComparison.Ordinal) || kind == "mcp.invoke" ? "ai" : database ? "database" : "host", Host(value));
        if (kind == "process.start" && Is(name, "FileName")) return new("application", Program(value));
        if (Is(name, "Server") || Is(name, "Host")) return database ? new("database", Server(value)) : new("host", Host(value));
        return SafeText.IsHidden(value) && (Is(name, "RequestUrl") || Is(name, "EndPoint") || Is(name, "Url")) ? new("host", null) : null;
    }

    // The other inputs are addresses. A marker in their password does not hide the server.
    private static bool IsName(string name) => Is(name, "AssetName") || Is(name, "QueueName") || Is(name, "QueueType") ||
        Is(name, "BucketName") || Is(name, "StorageBucketName") || Is(name, "Application");

    private static bool Is(string name, string expected) => name.Equals(expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>Host and port of a URL or of a bare address, in one spelling. Null if the text is not clearly one.</summary>
    internal static string? Host(string text)
    {
        string scheme = "";
        if (text.IndexOf("://", StringComparison.Ordinal) is > 0 and var at) (scheme, text) = (text[..at].ToLowerInvariant(), text[(at + 3)..]);
        int end = text.IndexOfAny(['/', '\\', '?', '#', ';']);
        string authority = end < 0 ? text : text[..end];
        int user = authority.LastIndexOf('@');
        // A password with an unescaped separator ends the address too early. Its first part would look like a port.
        if (user < 0 && end >= 0 && authority.Contains(':') && text.IndexOf('@', end) >= 0) return null;
        authority = authority[(user + 1)..];
        // An address without a scheme has no user information.
        if (user >= 0 && scheme.Length == 0 || authority.Length > 260) return null;

        int colon = authority.LastIndexOf(':');
        string host = authority, port = "";
        if (colon >= 0 && colon > authority.LastIndexOf(']') && authority.IndexOf(':') == colon || colon >= 0 && authority.StartsWith('[') && colon > authority.LastIndexOf(']'))
            (host, port) = (authority[..colon], authority[(colon + 1)..]);
        // C:\Tools is a path and not the host c.
        if (scheme.Length == 0 && colon >= 0 && colon == authority.Length - 1) return null;
        if (port.Length != 0 && (!int.TryParse(port, System.Globalization.NumberStyles.None, null, out int number) || number is 0 or > 65535)) return null;
        host = host.TrimEnd('.');
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || !Uri.TryCreate("http://" + host, UriKind.Absolute, out var parsed)) return null;
        host = parsed.IdnHost.ToLowerInvariant();
        if (parsed.HostNameType == UriHostNameType.IPv6) host = $"[{host.Trim('[', ']')}]";
        port = port.TrimStart('0');
        return port.Length == 0 || (scheme, port) is ("http" or "ws", "80") or ("https" or "wss", "443") ? host : $"{host}:{port}";
    }

    /// <summary>Server and share of a UNC path or a file URL.</summary>
    internal static string? Share(string path)
    {
        bool url = path.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
        if (url)
        {
            path = path[7..].Replace('/', '\\');
            int end = path.IndexOf('\\');
            // A URL can carry a user name and a password in front of the server.
            path = @"\\" + path[((end < 0 ? path : path[..end]).LastIndexOf('@') + 1)..];
        }
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var parts = path[2..].Split('\\', '/');
        // \\server@SSL@8443\share is a WebDAV folder.
        string server = url ? parts[0] : WebFolder().Replace(parts[0], "");
        return parts.Length > 1 && server is not ("." or "?") && !server.AsSpan().ContainsAny(':', '@') && Host(server) is { } host && ShareName().IsMatch(parts[1])
            ? $@"\\{host}\{parts[1].ToLowerInvariant()}" : null;
    }

    /// <summary>Server, port and database of a connection string. Everything else in it stays out.</summary>
    /// <param name="text">The connection string.</param>
    /// <param name="hidden">The string names a database, but this name is withheld, cut or not valid.</param>
    internal static string? Database(string text, out bool hidden)
    {
        hidden = false;
        // mongodb://, postgresql:// and jdbc:sqlserver:// carry the server like a URL.
        if (text.Contains("://", StringComparison.Ordinal)) return Host(text);
        var builder = new DbConnectionStringBuilder();
        try { builder.ConnectionString = text; }
        // The message of the parser repeats the text.
        catch (ArgumentException) { return null; }
        string? Value(params string[] keys) => keys.Select(key => builder.TryGetValue(key, out object? value) ? value as string : null)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
        string? source = Value("data source", "server", "address", "addr", "network address", "host", "hostname");
        if (source == null) return Value("dsn") is { } dsn && DatabaseName().IsMatch(dsn) ? "dsn:" + dsn : null;
        string? name = Value("database", "initial catalog"), port = Value("port");
        if ((Share(source) ?? Server(source)) is not { } server) return null;
        // Two ports are two services. A share has none, and a server can already have its own.
        if (port != null && Port().IsMatch(port) && server.AsSpan().IndexOfAny(',', ':', '\\') < 0) server += ":" + port;
        hidden = name != null && !DatabaseName().IsMatch(name);
        return name == null || hidden ? server : $"{server}/{name}";
    }

    private static string? Server(string text)
    {
        // Oracle: (DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=db)(PORT=1521))...)
        if (OracleHost().Match(text) is { Success: true } oracle)
            return Host(oracle.Groups[1].Value + (OraclePort().Match(text) is { Success: true } port ? ":" + port.Groups[1].Value : ""));
        if (text.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) text = text[4..];
        return ServerName().IsMatch(text) ? text.ToLowerInvariant() : null;
    }

    [GeneratedRegex(@"\A[1-9][0-9]{0,4}\z")]
    private static partial Regex Port();
    [GeneratedRegex(@"\(\s*PORT\s*=\s*([0-9]{1,5})\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OraclePort();

    // The name of a program without its folder. A command line can contain anything, so it is no name.
    private static string? Program(string text)
    {
        if (HasArguments(text)) return null;
        string name = text.Trim('"').Split('\\', '/')[^1];
        return ProgramName().IsMatch(name) ? name : null;
    }

    private static bool HasArguments(string text) => Arguments().IsMatch(text);

    // An option, or anything after the name of a program. Both can carry a password.
    [GeneratedRegex(@"\s(?:/|-\S)|\.(?:exe|com|bat|cmd|ps1|vbs|msi|jar|py|sh|app)""?\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Arguments();
    [GeneratedRegex(@"(?:@SSL)?(?:@[0-9]{1,5})?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebFolder();
    [GeneratedRegex(@"\A(?:\\\\[?.]\\)?[A-Za-z]:(?!//)")]
    private static partial Regex DrivePath();
    // A relative path, or one from the root of the drive.
    [GeneratedRegex(@"\A(?![\\/]{2})[^:*?""<>|\x00-\x1F]+\z")]
    private static partial Regex LocalPath();
    [GeneratedRegex(@"\Afile:///(?![\\/])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocalUrl();
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9+.-]*://")]
    private static partial Regex Scheme();
    [GeneratedRegex(@"\A[\w .$-]{1,80}\z")]
    private static partial Regex ShareName();
    [GeneratedRegex(@"\A[\w .$-]{1,128}\z")]
    private static partial Regex DatabaseName();
    // Host, host\instance, host,port, host:port/service and (localdb)\instance. C:\data.mdb is a file.
    [GeneratedRegex(@"\A(?![A-Za-z]:)(?:\.|\((?:local|localdb)\)|[\w.-]{1,255})(?:\\[\w$-]{1,64})?(?:[,:][0-9]{1,5})?(?:/[\w.$-]{1,64})?\z", RegexOptions.IgnoreCase)]
    private static partial Regex ServerName();
    [GeneratedRegex(@"\(\s*HOST\s*=\s*([^()\s]{1,255})\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex OracleHost();
    [GeneratedRegex(@"\A(?:[\w.+()-]{1,128}|[\w.+() -]{1,120}\.(?:exe|com|bat|cmd|ps1|vbs|msi|jar|py|sh|app))\z", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramName();
    [GeneratedRegex(@"\A[\w .+()-]{1,128}\z")]
    private static partial Regex ApplicationName();
    // A label such as orders-mcp.
    [GeneratedRegex(@"\A[\w .:-]{1,128}\z")]
    private static partial Regex Plain();
}

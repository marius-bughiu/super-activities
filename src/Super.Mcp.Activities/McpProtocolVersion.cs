namespace Super.Mcp.Activities;

/// <summary>How a scope reaches its server.</summary>
public enum McpServerTransport
{
    /// <summary>Start a program on this machine and use its standard input and output.</summary>
    Stdio,
    /// <summary>Send HTTPS requests to a server that runs elsewhere.</summary>
    StreamableHttp
}

/// <summary>Protocol revision that a scope uses with its server.</summary>
public enum McpProtocolVersion
{
    /// <summary>Use the newest revision that the server and this client support.</summary>
    Automatic,
    /// <summary>Only 2026-07-28, in which each request stands alone.</summary>
    V2026_07_28,
    /// <summary>Only 2025-11-25, which starts with a handshake.</summary>
    V2025_11_25
}

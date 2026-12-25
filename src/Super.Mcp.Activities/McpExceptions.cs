namespace Super.Mcp.Activities;

/// <summary>
/// A problem with an MCP server or its settings. No message of these exceptions contains arguments, results, credentials
/// or text of the server, because workflows and Robots log them.
/// </summary>
public class McpException : Exception
{
    internal McpException(string message) : base(message) { }
}

/// <summary>The allow-list of the project does not name this server or tool. Nothing was started or sent.</summary>
public sealed class McpNotAllowedException : McpException
{
    internal McpNotAllowedException(string message) : base(message) { }
}

/// <summary>The server did not start, is not reachable, refused the credentials, ended or does not follow the protocol.</summary>
public sealed class McpConnectionException : McpException
{
    internal McpConnectionException(string message) : base(message) { }
}

/// <summary>The server did not answer in time. A tool may still have done its work.</summary>
public sealed class McpTimeoutException : McpException
{
    internal McpTimeoutException(string message) : base(message) { }
}

/// <summary>The server answered a request with an error instead of a result.</summary>
public sealed class McpRequestException : McpException
{
    internal McpRequestException(string message, int code, string? serverMessage) : base(message)
    {
        Code = code;
        ServerMessage = serverMessage;
    }

    /// <summary>Error code of the protocol, such as -32602 for invalid parameters.</summary>
    public int Code { get; }

    /// <summary>
    /// What the server says about the error, cut after 2,000 characters. It is not trusted and can repeat arguments,
    /// so it is not a part of <see cref="Exception.Message"/>. Check it before you log it or pass it to a model.
    /// </summary>
    public string? ServerMessage { get; }
}

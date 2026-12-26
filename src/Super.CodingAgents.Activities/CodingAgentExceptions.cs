namespace Super.CodingAgents.Activities;

/// <summary>
/// A problem with a coding agent or its settings. No message of these exceptions contains the prompt, the answer,
/// credentials or text of the agent, because workflows and Robots log them.
/// </summary>
public class CodingAgentException : Exception
{
    internal CodingAgentException(string message) : base(message) { }
}

/// <summary>The project or the operator does not permit this access. The agent did not start.</summary>
public sealed class CodingAgentNotAllowedException : CodingAgentException
{
    internal CodingAgentNotAllowedException(string message) : base(message) { }
}

/// <summary>The agent did not finish in time. Files that it changed before stay changed.</summary>
public sealed class CodingAgentTimeoutException : CodingAgentException
{
    internal CodingAgentTimeoutException(string message) : base(message) { }
}

/// <summary>The agent finished, but its answer is not the structured output that the step asked for.</summary>
public sealed class CodingAgentOutputException : CodingAgentException
{
    internal CodingAgentOutputException(string message) : base(message) { }
}

/// <summary>The agent did not start or ended with an error, for example at a limit or without valid credentials.</summary>
public sealed class CodingAgentFailedException : CodingAgentException
{
    internal CodingAgentFailedException(string message, string code, string? agentMessage = null) : base(message)
    {
        Code = code;
        AgentMessage = agentMessage;
    }

    /// <summary>What went wrong, such as error_max_turns, api_error, turn_failed, not_started or exit_code_1.</summary>
    public string Code { get; }

    /// <summary>
    /// What the agent says about the error, or the end of its error output if there was no result. It has up to 2,000
    /// characters without the API key and the secret variables. It is not trusted and can repeat the prompt or a file,
    /// so it is not a part of <see cref="Exception.Message"/> or of a log. Check it before you log it.
    /// </summary>
    public string? AgentMessage { get; }
}

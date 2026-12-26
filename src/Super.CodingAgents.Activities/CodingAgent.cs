namespace Super.CodingAgents.Activities;

/// <summary>The program that a Coding Agent Scope starts.</summary>
public enum CodingAgent
{
    /// <summary>Claude Code of Anthropic.</summary>
    ClaudeCode,
    /// <summary>The Codex CLI of OpenAI.</summary>
    Codex
}

/// <summary>What an agent may do in its working folder.</summary>
public enum CodingAgentAccess
{
    /// <summary>The agent can read files and cannot change them.</summary>
    ReadOnly,
    /// <summary>The agent can also create, change and delete files in the working folder. The project setting must permit it.</summary>
    EditFiles
}

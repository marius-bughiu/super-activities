using System.Diagnostics;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;

namespace Super.Governance.Activities;

/// <summary>Registers Workflow Analyzer rules for credentials, transport, SQL, commands, AI steps and package feeds and versions.</summary>
public sealed class SecurityAnalyzerRules : IRegisterAnalyzerConfiguration
{
    /// <summary>Registers SUPER-SEC-001 through SUPER-SEC-008, SUPER-SUP-001, SUPER-SUP-002 and SUPER-AI-003 through SUPER-AI-007 with the host's Workflow Analyzer.</summary>
    public void Initialize(IAnalyzerConfigurationService service)
    {
        service.AddWorkflowRule("SUPER-SEC-001", "Hardcoded secret in a workflow", TraceLevel.Warning,
            "Replace the exposed credential at its provider. Read the new one from an Orchestrator credential or secret asset.",
            HardcodedSecrets.Inspect, RuleSettings.SensitiveNames, RuleSettings.EntropyThreshold);
        service.AddProjectRule("SUPER-SEC-002", "Hardcoded secret in a project file", TraceLevel.Warning,
            "Replace the exposed credential at its provider. Store the name of an Orchestrator asset in the file.",
            SecretFiles.Inspect, RuleSettings.SensitiveNames, RuleSettings.EntropyThreshold);
        service.AddWorkflowRule("SUPER-SEC-003", "Insecure transport", TraceLevel.Warning,
            "Use https and keep certificate verification on. Install a missing root certificate on the Robot.",
            InsecureTransport.Inspect, RuleSettings.AllowedHosts);
        service.AddWorkflowRule("SUPER-SEC-004", "SQL query built from values", TraceLevel.Warning,
            "Write placeholders such as @customer in the query and add the values to Parameters. " +
            "Choose table and column names from a fixed list.",
            SqlConcatenation.Inspect);
        service.AddWorkflowRule("SUPER-SEC-005", "Command built at run time", TraceLevel.Info,
            "Keep the command, script or program path constant. Pass values through parameters and check them against a fixed list.",
            DynamicCommands.Inspect);
        service.AddWorkflowRule("SUPER-SEC-006", "Credential written to a log", TraceLevel.Warning,
            "Log the name of the asset or the result of the sign-in, not the credential. Private does not hide this value.",
            CredentialLogging.Inspect, RuleSettings.SensitiveNames);
        service.AddWorkflowRule("SUPER-SEC-007", "Credential activity is not Private", TraceLevel.Info,
            "Select Private in the properties of the activity, so that Verbose logs omit its values. If the activity has no such option, " +
            "put a word from excludedLoggedData in its display name, such as password.",
            PrivateCredentials.Inspect, RuleSettings.SensitiveNames);
        service.AddWorkflowRule("SUPER-SEC-008", "Protected credential converted to text", TraceLevel.Info,
            "Pass the SecureString or credential to an activity that accepts it. If an API needs text, convert it at the call and store no copy.",
            SecureStringConversion.Inspect);
        service.AddProjectRule("SUPER-SUP-001", "Unapproved package feed", TraceLevel.Warning,
            "Remove the feed from nuget.config, or ask the owner of the policy to approve it.",
            PackageSources.Inspect, RuleSettings.FeedsParameter);
        service.AddProjectRule("SUPER-SUP-002", "Prerelease dependency in a production project", TraceLevel.Warning,
            "Choose a stable version in Manage Packages.",
            PrereleasePackages.Inspect, RuleSettings.ProductionParameter);
        service.AddWorkflowRule("SUPER-AI-003", "AI output used as a command or query", TraceLevel.Warning,
            "Let the AI step choose from a fixed list and compare its answer with that list before you use it. " +
            "Pass values to a query or script through Parameters. In Invoke Code the rule follows a value only if the code sets it once.",
            UncheckedAiOutput.Inspect);
        service.AddWorkflowRule("SUPER-AI-004", "Untrusted text sent to an AI step", TraceLevel.Warning,
            "Check the text with Screen Prompt Injection, or pass it through Wrap Untrusted Text, before you add it to a prompt.",
            UntrustedAiInput.Inspect);
        service.AddWorkflowRule("SUPER-AI-005", "MCP server without a fixed version or approval", TraceLevel.Warning,
            "Write the exact version of the package or the digest of the image. Use only servers that the owner of the policy has approved.",
            McpServers.Inspect, RuleSettings.McpServers);
        service.AddWorkflowRule("SUPER-AI-006", "Coding agent without permission checks", TraceLevel.Warning,
            "Remove the option and allow only the tools that the task needs. If the agent runs in an isolated environment, " +
            "write that reason in the annotation of the activity. The rule does not read Python code and script files. " +
            "In Invoke Code it follows a value only if the code sets it once.",
            CodingAgents.Inspect);
        service.AddWorkflowRule("SUPER-AI-007", "AI step in a loop without a limit", TraceLevel.Warning,
            "Set the maximum number of iterations, put the loop into a Timeout Scope or " +
            "place Get AI Usage Summary with Fail if a budget is used up before the AI step.",
            UnlimitedAiLoops.Inspect);
    }
}

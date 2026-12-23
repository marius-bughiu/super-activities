using System.Diagnostics;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Analyzer;

namespace Super.Governance.Activities;

/// <summary>Registers Workflow Analyzer rules for credentials, transport, SQL and commands.</summary>
public sealed class SecurityAnalyzerRules : IRegisterAnalyzerConfiguration
{
    /// <summary>Registers SUPER-SEC-001 through SUPER-SEC-008 with the host's Workflow Analyzer.</summary>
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
    }
}

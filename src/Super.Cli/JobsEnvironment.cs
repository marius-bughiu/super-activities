using Super.Extensions;
using Super.Orchestrator;

namespace Super.Cli;

// The standalone tool has no Robot or workflow configuration. Never resolve a
// credential through the project being inspected or an arbitrary variable name.
#pragma warning disable SUPEREXP001
internal sealed class JobsEnvironment(Func<string, string?> read) : IConfigurationResolver
{
    public ConfigurationValue? Resolve(string key, bool secret = false, string? environmentVariable = null)
    {
        var variable = key switch
        {
            "Super.Orchestrator.ClientId" => "SUPER_ORCHESTRATOR_CLIENT_ID",
            OrchestratorTokens.SecretKey when secret => "SUPER_ORCHESTRATOR_CLIENT_SECRET",
            OrchestratorTokens.PatKey when secret => "SUPER_ORCHESTRATOR_PAT",
            HttpProfile.SettingsKey => "SUPER_EXTENSIONS_OUTBOUND_HTTP",
            HttpProfile.ProxyPasswordKey when secret => "SUPER_EXTENSIONS_PROXY_PASSWORD",
            _ => null
        };
        if (variable == null || environmentVariable != null && environmentVariable != variable) return null;
        string? value = read(variable);
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The standalone tool cannot resolve workflow assets.");
        return new ConfigurationValue(value, ConfigurationSource.Environment);
    }
}
#pragma warning restore SUPEREXP001

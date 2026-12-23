using System.Security;

namespace Super.Extensions;

// Filled by the optional Config package before the first binding. Only the run
// owns the inputs. A workflow-facing handle never serializes their contents.
#pragma warning disable SUPEREXP001
internal class ConfigurationLayers
{
    internal Guid Id { get; } = Guid.NewGuid();
    internal Dictionary<string, ConfigurationValue> Defaults { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> Overrides { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> Bindings { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> Assets { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, SecureString> Credentials { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> SecretKeys { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> SecretAssets { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> FolderAssets { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, ConfigurationValue?> Selections { get; } = new(StringComparer.Ordinal);
}
#pragma warning restore SUPEREXP001

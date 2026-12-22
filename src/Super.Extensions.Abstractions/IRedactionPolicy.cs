using System.Diagnostics.CodeAnalysis;

namespace Super.Extensions;

/// <summary>Offline privacy rules for one workflow binding. Never persist or export the policy itself.</summary>
[Experimental("SUPEREXP001")]
public interface IRedactionPolicy
{
    /// <summary>Public policy identifier suitable for diagnostics.</summary>
    string Id { get; }
    /// <summary>Whether arguments and custom properties require explicit permission.</summary>
    bool AllowListOnly { get; }
    /// <summary>Apply value detectors before truncation. Null means omit the field.</summary>
    string? Redact(string text);
    /// <summary>Snapshot of replacements or exclusions by detector. Missing entries mean zero.</summary>
    IReadOnlyDictionary<string, long> Counts { get; }
}

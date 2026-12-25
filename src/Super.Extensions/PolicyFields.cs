using System.Globalization;
using Super.Shared;
using static Super.Extensions.TelemetryConventions;

namespace Super.Extensions;

/// <summary>The policy of a run on its records and events.</summary>
internal static class PolicyFields
{
    /// <summary>A hash can contain digits that look like a card number, and an allow-list does not name these fields.</summary>
    internal static bool IsValid(string key, string? value) => value != null && key switch
    {
        PolicyId => SuperPolicy.ValidId(value),
        PolicyVersion => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _),
        PolicySha256 => SignedDocument.ValidPin(value),
        _ => false
    };

    internal static void AddTo(IDictionary<string, string> properties, PolicyStamp? policy)
    {
        if (policy == null) return;
        properties[PolicyId] = policy.Id;
        properties[PolicyVersion] = policy.Version.ToString(CultureInfo.InvariantCulture);
        properties[PolicySha256] = policy.Sha256;
    }

    internal static SinkEvent Stamp(SinkEvent item, PolicyStamp? policy)
    {
        if (policy == null) return item;
        var properties = new Dictionary<string, string>(item.Properties, StringComparer.Ordinal);
        AddTo(properties, policy);
        return new(item.Name, properties, item.EventTime);
    }
}

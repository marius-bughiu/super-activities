using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>What happened to a value between the expected and the actual document.</summary>
public enum JsonDifferenceKind
{
    /// <summary>The value exists only in the actual document.</summary>
    Added,
    /// <summary>The value exists only in the expected document.</summary>
    Removed,
    /// <summary>Both documents have the value, with different content or another type.</summary>
    Changed
}

/// <summary>One difference between two JSON documents. The values can be sensitive and are left out of <see cref="ToString"/>.</summary>
/// <param name="Pointer">JSON Pointer to the value. It refers to the actual document for an added value.</param>
/// <param name="Kind">Whether the value was added, removed or changed.</param>
/// <param name="Expected">Copy of the expected value, or null for an added value.</param>
/// <param name="Actual">Copy of the actual value, or null for a removed value.</param>
public sealed record JsonDifference(string Pointer, JsonDifferenceKind Kind, JToken? Expected, JToken? Actual)
{
    /// <summary>Returns the kind and the pointer without the values.</summary>
    public override string ToString() => $"{Kind} {(Pointer.Length == 0 ? "(document)" : Pointer)}";
}

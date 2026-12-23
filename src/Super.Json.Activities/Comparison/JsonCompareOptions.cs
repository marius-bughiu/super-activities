namespace Super.Json.Activities;

/// <summary>Choices for <see cref="JsonComparer.Compare"/>.</summary>
public sealed class JsonCompareOptions
{
    /// <summary>JSON Pointers such as /updatedAt or JSONPath expressions such as $..updatedAt. Empty by default.</summary>
    public IEnumerable<string> IgnoredPaths { get; init; } = [];

    /// <summary>Treat every array as an unordered collection that can contain duplicates. Off by default.</summary>
    public bool IgnoreArrayOrder { get; init; }
}

using System.Runtime.Serialization;

namespace Super.Json.Activities;

/// <summary>One validation error. Does not retain the input or the source schema.</summary>
/// <param name="Pointer">RFC 6901 path through the input. Empty at the root.</param>
/// <param name="Keyword">Failed assertion, or json for an unreadable input.</param>
/// <param name="Message">Explanation suitable for a dispatcher report.</param>
[DataContract]
public sealed record JsonValidationError(
    [property: DataMember] string Pointer,
    [property: DataMember] string Keyword,
    [property: DataMember] string Message);

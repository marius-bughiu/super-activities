namespace Super.Http.Activities;

/// <summary>A successful HTTP response contained GraphQL errors. Treat both JSON properties as sensitive.</summary>
public sealed class GraphQLException : Exception
{
    internal GraphQLException(string errors, string? partialData)
        : base("The GraphQL service returned errors. Check ErrorsJson and PartialDataJson in a private scope.")
    {
        ErrorsJson = errors;
        PartialDataJson = partialData;
    }

    /// <summary>The complete errors array, including each message, path and extensions supplied by the server.</summary>
    public string ErrorsJson { get; }

    /// <summary>The data value of the failing page as JSON, including literal null, or no string if absent.</summary>
    public string? PartialDataJson { get; }
}

using System.Activities;
using System.Net;
using System.Security;
using ActivityContext = System.Activities.ActivityContext;

namespace Super.Coordination.Activities;

/// <summary>Where one rate limit or circuit is kept, and how to reach it.</summary>
internal sealed record SharedState(LeaseTarget Target, Func<ICoordinationStore> Open, Clock Clock)
{
    internal const string SharedByDescription = "All jobs share the state on a server. This job keeps it in memory and needs no server.";
    internal const string ProviderDescription = "Server that keeps the state for all jobs. Azure Blob is not supported. Not used for This job.";
    internal const string ConnectionStringDescription = "Connection string of the server. Read it from a Credential asset and never store it in the project. Leave it empty for This job.";
    internal const string LimitDescription = "Name that all jobs with the same limit share. It is case-sensitive, and only its hash reaches the server and the log.";
    internal const string CircuitDescription = "Name of the dependency that all jobs share. It is case-sensitive, and only its hash reaches the server and the log.";

    private const string NoBlobs = "Azure Blob can keep locks but no limits or circuits. Select SQL Server, PostgreSQL or Redis.";

    /// <summary>A mistake that is visible without running the workflow.</summary>
    internal static string? Problem(string activity, StateSharing sharedBy, CoordinationProvider provider, Argument? connection) =>
        sharedBy == StateSharing.ThisJob ? null
        : provider == CoordinationProvider.AzureBlob ? $"'{activity}' does not support this provider. {NoBlobs}"
        : connection?.Expression is null ? $"'{activity}' needs a Connection string unless only this job shares its state."
        : null;

    internal static SharedState Create(ActivityContext context, string activity, string primitive, string? name,
        StateSharing sharedBy, CoordinationProvider provider, SecureString? connection)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException($"'{activity}' needs a resource name.");
        var services = context.GetExtension<CoordinationServices>() ?? CoordinationServices.Shared;
        var key = ResourceKey.Create(primitive, name);
        switch (sharedBy)
        {
            case StateSharing.ThisJob:
                // The process of one job could serve another one later. The ID keeps them apart.
                return new(new(null, primitive, $"{StepKey.GetJobId(context):N}:{key}"), () => services.Memory, services.Clock);
            case StateSharing.AllJobs when Enum.IsDefined(provider) && provider != CoordinationProvider.AzureBlob:
                var text = new NetworkCredential(string.Empty, connection).Password;
                if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException($"'{activity}' needs a connection string.");
                return new(new(provider, primitive, key), () => services.Open(provider, text), services.Clock);
            default:
                throw new ArgumentOutOfRangeException(sharedBy == StateSharing.AllJobs ? nameof(provider) : nameof(sharedBy));
        }
    }
}

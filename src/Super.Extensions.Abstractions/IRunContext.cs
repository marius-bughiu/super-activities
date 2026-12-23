using System.Diagnostics.CodeAnalysis;

namespace Super.Extensions;

/// <summary>
/// Identity shared by observations from one execution. The job and process fields are optional.
/// Treat these values as identifying data. A resumed workflow can run under a different job.
/// </summary>
[Experimental("SUPEREXP001")]
public interface IRunContext
{
    /// <summary>Workflow instance identifier, stable across persistence and reload.</summary>
    Guid WorkflowInstanceId { get; }
    /// <summary>
    /// Identifier reserved for this run's provenance record before the start callback.
    /// Only an active collector emits a record. A new host on reload reserves a new ID.
    /// Implementations without provenance support return <see cref="Guid.Empty"/>.
    /// </summary>
    Guid ProvenanceId => Guid.Empty;
    /// <summary>Lowercase trace ID in 32 hexadecimal digits.</summary>
    string TraceId { get; }
    /// <summary>Nonempty job identifier supplied by the executor, when available.</summary>
    Guid? JobId { get; }
    /// <summary>Name of the automation process, when available.</summary>
    string? ProcessName { get; }
    /// <summary>Version of the automation process, when available.</summary>
    string? ProcessVersion { get; }
    /// <summary>Identifier of the project, when available.</summary>
    string? ProjectId { get; }
}

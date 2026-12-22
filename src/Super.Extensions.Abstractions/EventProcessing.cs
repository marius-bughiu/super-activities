using System.Diagnostics.CodeAnalysis;

namespace Super.Extensions;

/// <summary>Add approved dimensions to an immutable event before final redaction.</summary>
[Experimental("SUPEREXP001")]
public interface IEventEnricher
{
    /// <summary>Return the original event or a replacement for this run.</summary>
    SinkEvent Enrich(IRunContext run, SinkEvent item);
}

/// <summary>Final privacy filter before queue admission. Implementations can drop the entire event.</summary>
[Experimental("SUPEREXP001")]
public interface IEventRedactor
{
    /// <summary>Return an approved event or null to discard it.</summary>
    SinkEvent? Redact(IRunContext run, SinkEvent item);
}

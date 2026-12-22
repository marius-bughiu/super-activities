using Azure.Core;
using Azure.Core.Pipeline;

namespace Super.AppInsights.Activities;

internal sealed class IngestionException(int status) : Exception
{
    internal int Status { get; } = status;
}

/// <summary>Records only the final HTTP status, including background sends and partial acceptance.</summary>
internal sealed class DeliveryDiagnostics : HttpPipelinePolicy
{
    private int _failure;

    public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        try { ProcessNext(message, pipeline); }
        catch
        {
            Record(-1);
            throw;
        }
        Record(message.Response.Status);
    }

    public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        try { await ProcessNextAsync(message, pipeline).ConfigureAwait(false); }
        catch
        {
            Record(-1);
            throw;
        }
        Record(message.Response.Status);
    }

    private void Record(int status)
    {
        if (status is < 200 or 206 or >= 300)
            Interlocked.CompareExchange(ref _failure, status, 0);
    }

    internal void CheckFlush(bool drained)
    {
        var failure = Interlocked.Exchange(ref _failure, 0);
        if (failure > 0) throw new IngestionException(failure);
        if (!drained || failure < 0) throw new InvalidOperationException("Azure Monitor could not send telemetry.");
    }
}

using System.Activities;
using Super.Orchestrator;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    /// <summary>
    /// Resolve the Robot's HTTPS Orchestrator resource for the caller's scope. The returned
    /// client asks this Robot for a token on demand, including a forced refresh after a 401.
    /// Dispose it within the current run. No application credentials are tried automatically.
    /// </summary>
    /// <param name="context">The activity currently executing on the workflow thread.</param>
    /// <param name="scope">The OAuth scope supported by the Robot for this operation.</param>
    /// <param name="cancellationToken">Stops waiting for the resource URL, even on an older Robot.</param>
    public static async Task<OrchestratorClient> OrchestratorForRunAsync(ActivityContext context, string scope,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Read all workflow services synchronously. Only the access provider and scope
            // belong in the token callback, never the activity context or settings reader.
            var run = Configuration(context);
            return await ConnectAsync(run.Runtime, OutboundHttp.Resolve(run).Profile, scope, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Host exceptions, even cancellation messages, can contain tokens or tenant details.
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Cannot connect to Orchestrator. Check the Robot access provider, scope and outbound HTTP settings.");
        }
    }

    // Reads the executor before the first await, so call it on the workflow thread. Its failures can hold tokens.
    internal static async Task<OrchestratorClient> ConnectAsync(IExecutorRuntime? runtime, HttpProfile profile, string scope,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsControl)) throw new ArgumentException();
        if (runtime == null || !runtime.HasFeature(ExecutorFeatureKeys.AccessProvider))
            throw new InvalidOperationException();
        bool v3 = runtime.HasFeature(ExecutorFeatureKeys.AccessProviderV3);
        if (!v3 && !runtime.HasFeature(ExecutorFeatureKeys.AccessProviderV2))
            throw new InvalidOperationException();
        var provider = runtime.AccessProvider ?? throw new InvalidOperationException();
        var lookup = v3 ? provider.GetResourceUrl(scope, cancellationToken) : provider.GetResourceUrl(scope);
        string address = await lookup.WaitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var resource) || resource.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException();
        return OrchestratorClient.FromRobot(resource, Token, profile);

        Task<string> Token(bool force, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var request = v3 ? provider.GetAccessToken(scope, force, token) : provider.GetAccessToken(scope, force);
            return request.WaitAsync(token);
        }
    }

    /// <summary>
    /// Explicitly use the run's external application credentials and outbound HTTP settings.
    /// This path does not request the Robot's access provider. Dispose the client within this run.
    /// </summary>
    /// <param name="context">The activity currently executing on the workflow thread.</param>
    /// <param name="deployment">The intended Orchestrator deployment.</param>
    /// <param name="scope">The OAuth scope granted to this application for the operation.</param>
    public static OrchestratorClient OrchestratorWithExternalApplicationForRun(ActivityContext context,
        OrchestratorDeployment deployment, string scope)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsControl)) throw new ArgumentException();
            var run = Configuration(context);
            var profile = OutboundHttp.Resolve(run).Profile;
#pragma warning disable SUPEREXP001
            return OrchestratorClient.WithExternalApplication(deployment, run, scope, profile);
#pragma warning restore SUPEREXP001
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new InvalidOperationException("Cannot configure Orchestrator. Check the external application, scope and outbound HTTP settings.");
        }
    }
}

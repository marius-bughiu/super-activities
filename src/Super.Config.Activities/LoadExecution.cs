using System.Activities;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Config.Activities;

public sealed partial class LoadConfiguration
{
    private readonly Variable<ConfigurationRequest> _request = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly ReadStep _sources;
    private readonly ReadStep _resources;

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        var reader = (RunConfiguration)SuperExtensions.SettingsForRun(context);
        var run = SuperExtensions.StateFor(context);
        var request = new ConfigurationRequest
        {
            Original = reader,
            Catalog = new() { EnvironmentName = EnvironmentName?.Get(context) },
            Scope = Scope?.Get(context),
            ProjectDirectory = JobInformation.Read(reader.Runtime).ProjectDirectory ?? Environment.CurrentDirectory,
            File = File?.Get(context),
            EnvironmentName = EnvironmentName?.Get(context),
            Workbook = Workbook?.Get(context),
            Rules = Rules?.Get(context),
            Prefix = AssetPrefix?.Get(context),
            RequiredQueues = RequiredQueues?.Get(context)?.ToArray() ?? [],
            AvailableQueues = AvailableQueues?.Get(context)?.ToArray(),
            FolderId = FolderId?.Get(context) ?? 0,
            RobotId = RobotId?.Get(context) ?? 0
        };
#pragma warning disable SUPEREXP001
        request.Reader = reader.WithLayers(request.Catalog, run,
            context.GetExtension<IConfigurationAssetProvider>(), context.GetExtension<IConfigurationPolicy>());
#pragma warning restore SUPEREXP001
        request.Supply(Overrides?.Get(context), Assets?.Get(context), Credentials?.Get(context));
        request.CheckAccess(request.Scope);
        _noPersist.Get(context).Enter(context);
        _request.Set(context, request);
        context.ScheduleActivity(_sources, OnSources);
    }

    private void OnSources(NativeActivityContext context, ActivityInstance child)
    {
        if (Canceled(context, child)) return;
        _request.Get(context).SelectBindings();
        context.ScheduleActivity(_resources, OnResources);
    }

    private void OnResources(NativeActivityContext context, ActivityInstance child)
    {
        if (Canceled(context, child)) return;
        var request = _request.Get(context);
        try
        {
            var catalog = request.Catalog;
            catalog.Validate(request.Reader, request.Errors, loading: true);
            ConfigurationCatalog.ThrowIfInvalid(request.Errors);
            SuperExtensions.InstallConfiguration(context, request.Original, request.Reader);
            Configuration?.Set(context, new LoadedConfiguration(catalog.Id));
            Provenance?.Set(context, new(catalog.Provenance, StringComparer.Ordinal));
        }
        finally { Finish(context); }
    }

    private bool Canceled(NativeActivityContext context, ActivityInstance child)
    {
        if (!context.IsCancellationRequested && child.State == ActivityInstanceState.Closed) return false;
        Finish(context);
        context.MarkCanceled();
        return true;
    }

    private void Finish(NativeActivityContext context)
    {
        _request.Set(context, null!);
        _noPersist.Get(context).Exit(context);
    }

    // File and HTTP work runs outside the workflow thread. Between the two
    // stages, select bindings on WF so no worker touches the settings reader.
    private sealed class ReadStep(Variable<ConfigurationRequest> input, bool sources)
        : AsyncCodeActivity, ISuppressArgumentCapture
    {
        public InArgument<ConfigurationRequest> Request { get; set; } = new(input);

        protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
        {
            var request = Request.Get(context);
            var stop = new CancellationTokenSource();
            context.UserState = stop;
            var completion = new TaskCompletionSource(state, TaskCreationOptions.RunContinuationsAsynchronously);
            var client = request.NeedsFolder(sources) ?
                SuperExtensions.OrchestratorForRunAsync(context, request.Scope!, stop.Token) : null;
            _ = Task.Run(() => PrepareAsync(request, client, completion, callback, stop.Token));
            return completion.Task;
        }

        private async Task PrepareAsync(ConfigurationRequest request, Task<OrchestratorClient>? connection,
            TaskCompletionSource completion, AsyncCallback callback, CancellationToken token)
        {
            try
            {
                using var client = await ConnectAsync(request, connection).ConfigureAwait(false);
                if (sources) await request.ReadSourcesAsync(client, token).ConfigureAwait(false);
                else await request.ReadResourcesAsync(client, token).ConfigureAwait(false);
                completion.TrySetResult();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                completion.TrySetCanceled(token);
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                completion.TrySetException(new InvalidOperationException(
                    "Cannot load configuration. Check the files, Robot access and folder settings."));
            }
            callback(completion.Task);
        }

        private async Task<OrchestratorClient?> ConnectAsync(ConfigurationRequest request, Task<OrchestratorClient>? connection)
        {
            if (connection == null) return null;
            try { return await connection.ConfigureAwait(false); }
            // The run then uses the default level and logs a warning, as for an asset that it cannot read.
            catch (InvalidOperationException) when (!sources && request.CanSkipFolder) { return null; }
        }

        protected override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();

        protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
        {
            using var stop = (CancellationTokenSource)context.UserState;
            if (context.IsCancellationRequested && stop.IsCancellationRequested) context.MarkCanceled();
            else ((Task)result).GetAwaiter().GetResult();
        }
    }
}

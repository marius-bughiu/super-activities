using System.Activities;

// Same names and property types as in UiPath.System.Activities 24.10 and 26.12, without installing it.
namespace UiPath.Core
{
    public enum ProcessingStatus { Successful, Failed }
}

namespace UiPath.Core.Activities
{
    public enum ErrorType { Business, Application }

    /// <summary>Up to 25.4 the status is a plain property.</summary>
    public sealed class SetTransactionStatus : CodeActivity
    {
        public ProcessingStatus Status { get; set; }
        public ErrorType ErrorType { get; set; }
        public InArgument<string> Reason { get; set; } = new();
        protected override void Execute(CodeActivityContext context)
        {
            if (Reason.Get(context) == "offline") throw new InvalidOperationException("Orchestrator is offline.");
        }
    }

    /// <summary>Runs its body again after a fault or while the condition is false.</summary>
    public sealed class RetryScope : NativeActivity
    {
        public ActivityDelegate? ActivityBody { get; set; }
        public int Attempts { get; set; }
        private readonly Variable<int> _attempt = new();

        protected override void CacheMetadata(NativeActivityMetadata metadata)
        {
            metadata.AddDelegate(ActivityBody);
            metadata.AddImplementationVariable(_attempt);
        }

        protected override void Execute(NativeActivityContext context) => Next(context, null);

        private void Next(NativeActivityContext context, ActivityInstance? completed)
        {
            int attempt = _attempt.Get(context);
            if (attempt == Attempts) return;
            _attempt.Set(context, attempt + 1);
            context.ScheduleAction((ActivityAction)ActivityBody!, Next);
        }
    }
}

namespace Super.Diagnostics.Activities.Tests
{
    /// <summary>From 25.10 on the status is an argument.</summary>
    public sealed class DynamicStatus
    {
        public InArgument<UiPath.Core.ProcessingStatus>? Status { get; set; }
        public InArgument<UiPath.Core.Activities.ErrorType>? ErrorType { get; set; }
    }
}

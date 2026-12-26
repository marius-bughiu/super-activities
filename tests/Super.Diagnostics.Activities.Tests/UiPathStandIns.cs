using System.Activities;

// Same names and property types as in UiPath.System.Activities 24.10 and 26.12, without installing it.
namespace UiPath.Core
{
    public enum ProcessingStatus { Successful, Failed }

    public sealed class QueueItem
    {
        public string? QueueName { get; set; }
    }
}

namespace UiPath.Core.Activities
{
    public enum ErrorType { Business, Application }

    /// <summary>The class of Get Transaction Item.</summary>
    public sealed class GetQueueItem : CodeActivity
    {
        internal Func<QueueItem?> Take { get; init; } = static () => null;
        public OutArgument<QueueItem> TransactionItem { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => TransactionItem.Set(context, Take());
    }

    // Numbers of the robot, where a lower one is more serious.
    public enum LogLevel { Fatal = 1, Error = 2, Warn = 4, Info = 8, Trace = 16 }

    /// <summary>The activity that writes to the Robot log.</summary>
    public sealed class LogMessage : CodeActivity
    {
        public InArgument<LogLevel>? Level { get; set; }
        public InArgument<object>? Message { get; set; }
        /// <summary>UiPath's class has no such property. Studio shows the mark in the display name. Super reads the property on any activity.</summary>
        public bool Private { get; set; }
        protected override void Execute(CodeActivityContext context) { }
    }

    /// <summary>Up to 25.4 the status is a plain property.</summary>
    public sealed class SetTransactionStatus : CodeActivity
    {
        public InArgument<QueueItem> TransactionItem { get; set; } = new();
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
        /// <summary>The scope fails before its first attempt, as with a negative number of retries.</summary>
        public InArgument<bool> Invalid { get; set; } = new();
        private readonly Variable<int> _attempt = new();

        protected override void CacheMetadata(NativeActivityMetadata metadata)
        {
            var invalid = new RuntimeArgument(nameof(Invalid), typeof(bool), ArgumentDirection.In);
            metadata.Bind(Invalid, invalid);
            metadata.AddArgument(invalid);
            metadata.AddDelegate(ActivityBody);
            metadata.AddImplementationVariable(_attempt);
        }

        protected override void Execute(NativeActivityContext context)
        {
            if (Invalid.Get(context)) throw new ArgumentException("Invalid number of retries.");
            Next(context, null);
        }

        private void Next(NativeActivityContext context, ActivityInstance? completed)
        {
            int attempt = _attempt.Get(context);
            if (attempt == Attempts) return;
            _attempt.Set(context, attempt + 1);
            context.ScheduleAction((ActivityAction)ActivityBody!, Next, Failed);
        }

        private void Failed(NativeActivityFaultContext context, Exception error, ActivityInstance source)
        {
            if (_attempt.Get(context) == Attempts) return;
            context.HandleFault();
            // The end of this attempt starts the next one.
            context.CancelChild(source);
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

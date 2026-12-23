using System.Diagnostics;
using System.Diagnostics.Tracing;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>Send a framework diagnostic to the current executor, with a code-only fallback by default.</summary>
internal static class DiagnosticLog
{
    [ThreadStatic] private static bool _writing;

    internal static bool IsCode(string? code) =>
        code is { Length: 10 } && code.StartsWith("SUPER-D", StringComparison.Ordinal)
        && code[7] is >= '0' and <= '9' && code[8] is >= '0' and <= '9' && code[9] is >= '0' and <= '9';

    internal static bool VerboseEnabled
    {
        get
        {
            try { return Environment.GetEnvironmentVariable("SUPER_DIAGNOSTICS") == "1"; }
            catch { return false; }
        }
    }

    // The fallback is an independently prepared, non-sensitive description. Never substitute
    // the Robot message here. EventSource listeners can observe diagnostics from other jobs.
    internal static void Write(IExecutorRuntime? runtime, string code, string message, TraceEventType level,
        string? fallback = null) =>
        WriteCore(runtime, code, message, level, fallback, scrub: true);

    // For composed startup and summary records only. Scrub free text and configured
    // labels before composition. A numeric asset can match any version or counter.
    internal static void WriteHealth(IExecutorRuntime? runtime, string code, string message, TraceEventType level,
        string fallback) =>
        WriteCore(runtime, code, message, level, fallback, scrub: false);

    private static void WriteCore(IExecutorRuntime? runtime, string code, string message, TraceEventType level,
        string? fallback, bool scrub)
    {
        // Both the Robot and in-process listeners can call Super again on the same thread.
        if (_writing) return;
        _writing = true;
        try
        {
            bool coded = IsCode(code);
            var settings = scrub && ReferenceEquals(runtime, RuntimeScope.Host) ? RuntimeScope.Settings as RunConfiguration : null;
            if (runtime != null && TryLogTo(runtime, settings?.Scrub(message) ?? message, level, coded ? code : null))
                return;
            if (!coded) return;

            var source = FallbackSource.Instance;
            if (!source.IsEnabled()) return;
            string text = fallback == null ? code : settings?.Scrub(fallback) ?? fallback;
            switch (level)
            {
                case TraceEventType.Critical: source.Critical(code, text, nameof(TraceEventType.Critical)); break;
                case TraceEventType.Error: source.Error(code, text, nameof(TraceEventType.Error)); break;
                case TraceEventType.Warning: source.Warning(code, text, nameof(TraceEventType.Warning)); break;
                case TraceEventType.Verbose: source.Verbose(code, text, nameof(TraceEventType.Verbose)); break;
                default: source.Information(code, text, nameof(TraceEventType.Information)); break;
            }
        }
        catch
        {
            // A trace provider or listener must never break workflow execution.
        }
        finally { _writing = false; }
    }

    internal static bool TrySummary(IExecutorRuntime? runtime, string summary)
    {
        if (runtime == null || _writing) return false;
        _writing = true;
        try { return TryLogTo(runtime, summary, TraceEventType.Warning, null); }
        finally { _writing = false; }
    }

    private static bool TryLogTo(IExecutorRuntime runtime, string message, TraceEventType level, string? code)
    {
        try
        {
            if (!runtime.HasFeature(ExecutorFeatureKeys.LogMessage)) return false;
            string line = code == null ? message : $"{message} [{code}]";
            runtime.LogMessage(new LogMessage { EventType = level, Message = "[SuperExtensions] " + line });
            return true;
        }
        catch { return false; }
    }

    [EventSource(Name = "M.Super.Extensions")]
    private sealed class FallbackSource : EventSource
    {
        internal static readonly FallbackSource Instance = new();

        [Event(1, Level = EventLevel.Critical)]
        public void Critical(string code, string text, string severity) => WriteEvent(1, code, text, severity);

        [Event(2, Level = EventLevel.Error)]
        public void Error(string code, string text, string severity) => WriteEvent(2, code, text, severity);

        [Event(3, Level = EventLevel.Warning)]
        public void Warning(string code, string text, string severity) => WriteEvent(3, code, text, severity);

        [Event(4, Level = EventLevel.Informational)]
        public void Information(string code, string text, string severity) => WriteEvent(4, code, text, severity);

        [Event(5, Level = EventLevel.Verbose)]
        public void Verbose(string code, string text, string severity) => WriteEvent(5, code, text, severity);
    }
}

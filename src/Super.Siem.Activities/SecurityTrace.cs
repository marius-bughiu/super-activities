using System.Diagnostics.Tracing;
using Super.Extensions;

namespace Super.Siem.Activities;

// ETW needs no registration. Write sends every event. The methods below it declare the events for the manifest
// that the runtime gives to a listener.
[EventSource(Name = SecurityEventLogSink.Source)]
internal sealed class SecurityTrace : EventSource
{
    internal static readonly SecurityTrace Log = new();

    [NonEvent]
    internal void Write(SinkEvent item)
    {
        if (!IsEnabled()) return;
        try
        {
            var entry = SecurityLogEntry.From(item);
            WriteEvent(entry.Id, entry.Message, entry.Record);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { /* A listener must never break the job. */ }
    }

    [Event(100, Level = EventLevel.Informational)]
    public void RunStarted(string Message, string Record) => WriteEvent(100, Message, Record);

    [Event(101, Level = EventLevel.Informational)]
    public void RunCompleted(string Message, string Record) => WriteEvent(101, Message, Record);

    [Event(102, Level = EventLevel.Error)]
    public void RunFaulted(string Message, string Record) => WriteEvent(102, Message, Record);

    [Event(103, Level = EventLevel.Error)]
    public void RunAborted(string Message, string Record) => WriteEvent(103, Message, Record);

    [Event(110, Level = EventLevel.Informational)]
    public void CredentialRead(string Message, string Record) => WriteEvent(110, Message, Record);

    [Event(111, Level = EventLevel.Informational)]
    public void AssetRead(string Message, string Record) => WriteEvent(111, Message, Record);

    [Event(112, Level = EventLevel.Informational)]
    public void SecretRead(string Message, string Record) => WriteEvent(112, Message, Record);

    [Event(120, Level = EventLevel.Informational)]
    public void HttpRequest(string Message, string Record) => WriteEvent(120, Message, Record);

    [Event(121, Level = EventLevel.Informational)]
    public void MailSend(string Message, string Record) => WriteEvent(121, Message, Record);

    [Event(130, Level = EventLevel.Informational)]
    public void FileWrite(string Message, string Record) => WriteEvent(130, Message, Record);

    [Event(131, Level = EventLevel.Informational)]
    public void FileMove(string Message, string Record) => WriteEvent(131, Message, Record);

    [Event(132, Level = EventLevel.Informational)]
    public void FileDelete(string Message, string Record) => WriteEvent(132, Message, Record);

    // Without an explicit opcode the suffix Start would begin a traced activity that never ends.
    [Event(140, Level = EventLevel.Informational, Opcode = EventOpcode.Info)]
    public void ProcessStart(string Message, string Record) => WriteEvent(140, Message, Record);

    [Event(141, Level = EventLevel.Informational)]
    public void CodeInvoke(string Message, string Record) => WriteEvent(141, Message, Record);

    [Event(142, Level = EventLevel.Informational)]
    public void PowershellInvoke(string Message, string Record) => WriteEvent(142, Message, Record);

    [Event(143, Level = EventLevel.Informational)]
    public void PythonInvoke(string Message, string Record) => WriteEvent(143, Message, Record);

    [Event(150, Level = EventLevel.Informational)]
    public void DatabaseExecute(string Message, string Record) => WriteEvent(150, Message, Record);

    [Event(160, Level = EventLevel.Informational)]
    public void UiTarget(string Message, string Record) => WriteEvent(160, Message, Record);

    [Event(170, Level = EventLevel.Informational)]
    public void AiInvoke(string Message, string Record) => WriteEvent(170, Message, Record);

    [Event(171, Level = EventLevel.Informational)]
    public void McpInvoke(string Message, string Record) => WriteEvent(171, Message, Record);

    [Event(172, Level = EventLevel.Informational)]
    public void AiCall(string Message, string Record) => WriteEvent(172, Message, Record);

    [Event(190, Level = EventLevel.Informational)]
    public void AiBudget(string Message, string Record) => WriteEvent(190, Message, Record);

    [Event(191, Level = EventLevel.Informational)]
    public void AiUsage(string Message, string Record) => WriteEvent(191, Message, Record);

    [Event(200, Level = EventLevel.Informational)]
    public void Business(string Message, string Record) => WriteEvent(200, Message, Record);

    [Event(201, Level = EventLevel.Informational)]
    public void Test(string Message, string Record) => WriteEvent(201, Message, Record);

    [Event(202, Level = EventLevel.Error)]
    public void PolicyRejected(string Message, string Record) => WriteEvent(202, Message, Record);

    [Event(203, Level = EventLevel.Error)]
    public void PolicyUnavailable(string Message, string Record) => WriteEvent(203, Message, Record);

    [Event(204, Level = EventLevel.Error)]
    public void PolicyGap(string Message, string Record) => WriteEvent(204, Message, Record);

    [Event(210, Level = EventLevel.Informational)]
    public void OrchestratorAudit(string Message, string Record) => WriteEvent(210, Message, Record);

    [Event(211, Level = EventLevel.Informational)]
    public void OrchestratorOrganizationAudit(string Message, string Record) => WriteEvent(211, Message, Record);

    [Event(212, Level = EventLevel.Informational)]
    public void JobCreated(string Message, string Record) => WriteEvent(212, Message, Record);

    [Event(213, Level = EventLevel.Informational)]
    public void JobStarted(string Message, string Record) => WriteEvent(213, Message, Record);

    [Event(214, Level = EventLevel.Informational)]
    public void JobCompleted(string Message, string Record) => WriteEvent(214, Message, Record);

    [Event(215, Level = EventLevel.Informational)]
    public void JobFaulted(string Message, string Record) => WriteEvent(215, Message, Record);

    [Event(216, Level = EventLevel.Informational)]
    public void JobStopped(string Message, string Record) => WriteEvent(216, Message, Record);
}

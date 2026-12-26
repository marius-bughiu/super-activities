using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-AI-004. Text that somebody else wrote reaches a model or an agent, and no guardrail screens it.
internal static class UntrustedAiInput
{
    // tools/siem/check.py looks each of these types up in the pinned archives of UiPath.
    internal static readonly Dictionary<string, string> Sources = new[]
    {
        (What: "mail", Types: new[]
        {
            "UiPath.Mail.POP3.Activities.GetPOP3MailMessages", "UiPath.Mail.IMAP.Activities.GetIMAPMailMessages",
            "UiPath.Mail.Outlook.Activities.GetOutlookMailMessages", "UiPath.Mail.Exchange.Activities.GetExchangeMailMessages",
            "UiPath.Mail.LotusNotes.Activities.GetLotusNotesMailMessages", "UiPath.Mail.Activities.GetMailMessageFromFile",
            "UiPath.Mail.Activities.Business.ForEachEmailX", "UiPath.Mail.Activities.Business.GetEmailById",
            "UiPath.MicrosoftOffice365.Activities.Mail.GetMail", "UiPath.MicrosoftOffice365.Activities.Mail.ForEachEmailConnections",
            "UiPath.MicrosoftOffice365.Activities.Mail.GetEmailByIdConnections", "UiPath.MicrosoftOffice365.Activities.Mail.GetEmailListConnections",
            "UiPath.MicrosoftOffice365.Activities.Mail.GetEmailThreadConnections", "UiPath.MicrosoftOffice365.Activities.Mail.GetNewestEmail",
            "UiPath.MicrosoftOffice365.Activities.Mail.Triggers.NewEmailReceived", "UiPath.GSuite.Activities.GetMailMessages",
            "UiPath.GSuite.Activities.ForEachEmailConnections", "UiPath.GSuite.Activities.GetEmailByIdConnections",
            "UiPath.GSuite.Activities.GetEmailListConnections", "UiPath.GSuite.Activities.GetEmailThreadConnections",
            "UiPath.GSuite.Activities.Gmail.Triggers.NewEmailReceived",
        }),
        (What: "a document", Types:
        [
            "UiPath.PDF.Activities.ReadPDFText", "UiPath.PDF.Activities.ReadPDFWithOCR", "UiPath.XPS.Activities.ReadXPSText",
            "UiPath.XPS.Activities.ReadXPSWithOCR", "UiPath.Word.Activities.DocumentReadText", "UiPath.Word.Activities.WordReadText",
            "UiPath.GSuite.Activities.ReadTextConnections", "UiPath.GSuite.Activities.ReadAllText",
        ]),
    }.SelectMany(group => group.Types, (group, type) => (type, group.What)).ToDictionary(entry => entry.type, entry => entry.What, StringComparer.Ordinal);

    // They read any application. Only the scope around them tells that it is a browser.
    internal static readonly string[] Readers =
    [
        "UiPath.UIAutomationNext.Activities.NGetText", "UiPath.UIAutomationNext.Activities.NExtractData",
        "UiPath.UIAutomationNext.Activities.NExtractDataGeneric`1", "UiPath.Core.Activities.GetValue", "UiPath.Core.Activities.GetFullText",
        "UiPath.Core.Activities.GetVisibleText", "UiPath.Core.Activities.GetOCRText", "UiPath.Core.Activities.ExtractData",
    ];
    private static readonly string[] Guardrails =
        ["Super.Guardrails.Activities.ScreenPromptInjection", "Super.Guardrails.Activities.WrapUntrustedText"];

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        ValueFlow? flow = null;
        HashSet<IActivityModel>? pages = null;
        foreach (var activity in scan.Activities)
        {
            if (!AiSteps.WritesText(scan, activity))
                continue;
            flow ??= new(scan, step => Origin(step) is not null, Checked);
            foreach (var input in WorkflowScan.Members(activity))
                if (input.Model is IArgumentModel { Direction: ArgumentDirection.In or ArgumentDirection.InOut } model && !ValueFlow.IsElement(model.Type)
                    && flow.Find(activity, scan.Read(activity, model)) is { } found)
                {
                    yield return new($"{input.Path} sends {found.Variable} to an AI step. It holds text from {Origin(found.Source)} that " +
                        $"\"{found.Source.DisplayName}\" read, and no guardrail screens it.", activity, input.Model);
                    // One finding for a step is enough, because one guardrail can cover all of its inputs.
                    break;
                }
        }

        string? Origin(IActivityModel step)
        {
            string type = AnalyzerModels.TypeName(step);
            return Sources.GetValueOrDefault(type) ?? (Readers.Contains(type) && (pages ??= InBrowsers(scan)).Contains(step) ? "a web page" : null);
        }

        // An invoked workflow or code can contain the guardrail. The rule does not see it.
        IEnumerable<Expression> Checked(IActivityModel step) => Guardrails.Concat(UncheckedAiOutput.Unseen).Contains(AnalyzerModels.TypeName(step))
            ? WorkflowScan.Members(step).Where(member => member.Model is IArgumentModel { Direction: not ArgumentDirection.Out }).Select(member => scan.Read(step, member.Model)) : [];
    }

    private static HashSet<IActivityModel> InBrowsers(WorkflowScan scan)
    {
        var inside = new HashSet<IActivityModel>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<IActivityModel>(scan.Activities.Where(IsBrowser));
        while (pending.TryPop(out var parent))
            foreach (var child in parent.Children ?? [])
                if (child is not null && inside.Add(child))
                    pending.Push(child);
        return inside;
    }

    // Use Application/Browser has a target with a URL for a browser and with a file path for an application.
    private static bool IsBrowser(IActivityModel activity) => AnalyzerModels.TypeName(activity) switch
    {
        "UiPath.Core.Activities.OpenBrowser" or "UiPath.Core.Activities.BrowserScope" => true,
        "UiPath.UIAutomationNext.Activities.NApplicationCard" => WorkflowScan.Members(activity).Any(member =>
            WorkflowScan.SameName(member.Name.Split('.')[^1], "Url") && WorkflowScan.Unquote(member.Model.DefinedExpression ?? "").Length > 0),
        _ => false,
    };
}

using System.Activities;
using System.Activities.XamlIntegration;
using System.Xml.Linq;

namespace Super.Activities.Tests;

/// <summary>Loads a Robot check or sample from the output folder and compiles its expressions.</summary>
internal static class WorkflowFile
{
    private static readonly XNamespace Wf = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static string Read(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path));

    internal static Activity Compile(XDocument workflow)
    {
        try { return Load(workflow); }
        // The compiler itself occasionally fails while it reads metadata. On a busy ARM64 machine
        // this hit about one in a thousand compilations, before any workflow ran.
        catch (NullReferenceException error) when (error.Source == "Microsoft.CodeAnalysis") { return Load(workflow); }
    }

    private static Activity Load(XDocument workflow)
    {
        using var reader = workflow.CreateReader();
        return ActivityXamlServices.Load(reader, new ActivityXamlServicesSettings { CompileExpressions = true });
    }

    // Only a connected Robot can receive the actual signal. Report it at the first check,
    // while the other branch of the workflow waits.
    internal static XDocument StopAtFirstCheck(string path)
    {
        var workflow = XDocument.Parse(Read(path));
        var check = workflow.Descendants(XName.Get("ShouldStop", "http://schemas.uipath.com/workflow/activities")).Single();
        check.ReplaceWith(new XElement(Wf + "Assign", new XAttribute(X + "TypeArguments", "x:Boolean"),
            new XAttribute("To", check.Attribute("Result")!.Value), new XAttribute("Value", "True")));
        return workflow;
    }
}

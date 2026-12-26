using System.Activities;
using System.Activities.XamlIntegration;
using System.Text;

namespace Super.Banking.Activities.Tests;

/// <summary>Loads workflow XAML and compiles its expressions.</summary>
internal static class WorkflowFile
{
    internal static Activity Compile(string xaml)
    {
        try { return Load(xaml); }
        // The Visual Basic compiler occasionally fails on Arm64 while it reads metadata, before any workflow runs.
        catch (NullReferenceException error) when (error.Source == "Microsoft.CodeAnalysis") { return Load(xaml); }
    }

    private static Activity Load(string xaml) =>
        ActivityXamlServices.Load(new MemoryStream(Encoding.UTF8.GetBytes(xaml)), new ActivityXamlServicesSettings { CompileExpressions = true });
}

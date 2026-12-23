using System.Activities;
using System.Activities.XamlIntegration;
using System.Xaml;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities.Tests;

/// <summary>Loads workflow XAML and compiles its expressions.</summary>
internal static class WorkflowFile
{
    internal static Activity Compile(string name) => Compile(Path.Combine(AppContext.BaseDirectory, name), File.OpenRead);

    internal static Activity Compile(string source, Func<string, Stream> open)
    {
        try { return Load(open(source)); }
        // The Visual Basic compiler occasionally fails on Arm64 while it reads metadata, before any workflow runs.
        catch (NullReferenceException error) when (error.Source == "Microsoft.CodeAnalysis") { return Load(open(source)); }
    }

    private static Activity Load(Stream source)
    {
        // BusinessFailureTests loads additional copies of the package into isolated hosts.
        // Bind the typed arguments of a sample to this test host's copy.
        var schema = new XamlSchemaContext([
            typeof(object).Assembly, typeof(XamlXmlReader).Assembly, typeof(Activity).Assembly,
            typeof(ActivityXamlServices).Assembly, typeof(ValidateJsonSchema).Assembly, typeof(JToken).Assembly
        ]);
        using var content = source;
        using var reader = new XamlXmlReader(content, schema);
        return ActivityXamlServices.Load(reader, new ActivityXamlServicesSettings { CompileExpressions = true });
    }
}

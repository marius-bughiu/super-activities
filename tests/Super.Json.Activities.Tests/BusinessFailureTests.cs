using System.Activities;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Super.Json.Activities.Tests;

public sealed class BusinessFailureTests
{
    private const string Package = "UiPath.System.Activities";
    private const string Compatible = """
        public class BusinessRuleException : System.Exception
        {
            public BusinessRuleException() { }
            public BusinessRuleException(string message) : base(message) { }
            public BusinessRuleException(string message, System.Exception inner) : base(message, inner) { }
        }
        """;

    [Fact]
    public void InvalidSpecificContentProducesOneBusinessExceptionFromTheWorkflowHost()
    {
        using var host = new WorkflowHost();
        var package = host.Define(Package, Compatible);
        var error = host.Validate();

        Assert.Same(package.GetType("UiPath.Core.BusinessRuleException"), error.GetType());
        Assert.Contains("/quantity", error.Message);
        Assert.Contains("/approved", error.Message);
        Assert.Contains(@"/line\nbreak", error.Message);
        Assert.DoesNotContain("many", error.Message);
        Assert.Equal(4, error.Message.Split(Environment.NewLine).Length);
    }

    [Fact]
    public void UndefinedElementUsesBusinessExceptionMode()
    {
        using var host = new WorkflowHost();
        var package = host.Define(Package, Compatible);
        var error = host.Validate(default(System.Text.Json.JsonElement));
        Assert.Same(package.GetType("UiPath.Core.BusinessRuleException"), error.GetType());
        Assert.Contains("\"\" [json]", error.Message);
        Assert.Equal(2, error.Message.Split(Environment.NewLine).Length);
    }

    [Theory]
    [InlineData("Other.Activities", Compatible)]
    [InlineData(Package, "public class BusinessRuleException : System.Exception { public BusinessRuleException(object value) { } }")]
    [InlineData(Package, "public class BusinessRuleException { public BusinessRuleException(string value) { } }")]
    [InlineData(Package, "public class BusinessRuleException : System.Exception { public BusinessRuleException(string value) { throw new System.Exception(value); } }")]
    public void LookalikeOrIncompatibleTypeReturnsActionableErrorWithoutValidationDetails(string assembly, string source)
    {
        using var host = new WorkflowHost();
        host.Define(assembly, source);
        var error = Assert.IsType<InvalidOperationException>(host.Validate());
        Assert.Contains(Package, error.Message);
        Assert.Contains("Throw on invalid", error.Message);
        Assert.DoesNotContain("quantity", error.ToString());
        Assert.DoesNotContain("approved", error.ToString());
        Assert.Null(error.InnerException);
    }

    // Use the workflow runtime's Roslyn dependency to model the host's public
    // exception contract in memory. Keep each stand-in out of the default context.
    private sealed class WorkflowHost() : AssemblyLoadContext("json-workflow", isCollectible: true), IDisposable
    {
        internal Assembly Define(string assembly, string source)
        {
            var compilation = CSharpCompilation.Create(assembly,
                [CSharpSyntaxTree.ParseText("namespace UiPath.Core { " + source + " }")],
                [MetadataReference.CreateFromFile(typeof(Exception).Assembly.Location)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            stream.Position = 0;
            return LoadFromStream(stream);
        }

        internal Exception Validate(object? data = null)
        {
            var type = typeof(ValidateJsonSchema);
            var activity = (Activity)LoadFromAssemblyPath(type.Assembly.Location).CreateInstance(type.FullName!)!;
            var inputs = new Dictionary<string, object>
            {
                [nameof(ValidateJsonSchema.Data)] = data ?? new Dictionary<string, object> { ["quantity"] = "many", ["approved"] = 1 },
                [nameof(ValidateJsonSchema.Schema)] = """
                    {"type":"object","required":["line\nbreak"],"properties":{"quantity":{"type":"integer"},"approved":{"type":"boolean"}}}
                    """,
                [nameof(ValidateJsonSchema.ThrowOnInvalid)] = true
            };
            return Assert.ThrowsAny<Exception>(() => new WorkflowInvoker(activity).Invoke(inputs, TimeSpan.FromSeconds(15)));
        }

        public void Dispose() => Unload();
    }
}

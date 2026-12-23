using System.Activities;
using Xunit;

namespace Super.Json.Activities.Tests;

public sealed class DispatcherTests
{
    [Fact]
    public void ValidOrderReachesTheEnqueueStepOnce()
    {
        var (valid, errors, output) = Dispatch(new() { ["orderId"] = "A17", ["quantity"] = 2 });
        Assert.True(valid);
        Assert.Empty(errors);
        Assert.Equal("Ready to enqueue" + Environment.NewLine, output);
    }

    [Fact]
    public void InvalidOrderReturnsBothViolationsAndSkipsTheEnqueueStep()
    {
        var (valid, errors, output) = Dispatch(new() { ["orderId"] = "", ["quantity"] = 0 });
        Assert.False(valid);
        Assert.Empty(output);
        Assert.Equal(2, errors.Length);
        Assert.Contains(errors, error => error.Pointer == "/orderId" && error.Keyword == "minLength");
        Assert.Contains(errors, error => error.Pointer == "/quantity" && error.Keyword == "minimum");
    }

    [Fact]
    public void MissingQuantityAlsoSkipsTheEnqueueStep()
    {
        var (valid, errors, output) = Dispatch(new() { ["orderId"] = "A17" });
        Assert.False(valid);
        Assert.Empty(output);
        Assert.Equal("required", Assert.Single(errors).Keyword);
    }

    private static (bool Valid, JsonValidationError[] Errors, string Output) Dispatch(Dictionary<string, object> content)
    {
        var workflow = WorkflowFile.Compile("Dispatch.xaml");
        using var writer = new StringWriter();
        var invoker = new WorkflowInvoker(workflow);
        invoker.Extensions.Add(writer);
        var outputs = invoker.Invoke(new Dictionary<string, object> { ["SpecificContent"] = content }, TimeSpan.FromSeconds(15));
        return (Assert.IsType<bool>(outputs["IsValid"]), Assert.IsType<JsonValidationError[]>(outputs["Errors"]), writer.ToString());
    }
}

using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Xaml;
using Super.TestFixtures;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class LegacyPropertyTests
{
    private sealed class Observer : IActivityExtension
    {
        public string Name => nameof(Observer);
        public bool AppliesTo(Activity activity) => activity is WriteLine;
        public void OnBeforeExecute(ExtensionExecutionContext context) { }
        public void OnAfterExecute(ExtensionExecutionContext context) => Completed = true;
        public bool Completed { get; private set; }
    }

#pragma warning disable CS0618 // Exercise the compatibility surface that remains available to old hosts.
    [Fact]
    public void ExtensionsCanObserveWorkflowsWithoutDeclaringAttachedMembers()
    {
        var observer = new Observer();
        IActivityExtension extension = observer;
        Assert.Equal(typeof(Observer), extension.DeclaringType);
        Assert.Empty(extension.XmlNamespace);
        Assert.Empty(extension.Properties);

        var workflow = new Sequence { Activities = { new WriteLine() } };
        new WorkflowInvoker(workflow).UseSuperExtensions(workflow, [observer]).Invoke();
        Assert.True(observer.Completed);
    }

    [Fact]
    public void StandardWorkflowReaderCannotResolveLegacyDynamicMembers()
    {
        SuperExtensions.Clear();
        try
        {
            var extension = new RecordingExtension();
            SuperExtensions.Register(extension);
            var target = new WriteMessage { Message = "hello" };
            var workflow = new Sequence { Activities = { target } };
            using var plain = new StringReader(SuperXaml.Save(workflow));
            Assert.IsType<Sequence>(ActivityXamlServices.Load(plain));

            ActivityExtensionData.Set(target, extension, "MaxRetries", 2);
            var xaml = SuperXaml.Save(workflow);
            Assert.IsType<Sequence>(SuperXaml.Load(xaml));
            using var custom = new StringReader(xaml);
            var error = Assert.Throws<XamlObjectWriterException>(() => ActivityXamlServices.Load(custom));
            Assert.Contains("MaxRetries", error.Message);
        }
        finally
        {
            SuperExtensions.Clear();
        }
    }
#pragma warning restore CS0618
}

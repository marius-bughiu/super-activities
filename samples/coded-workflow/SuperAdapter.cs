#nullable enable
using Super.Extensions;
using UiPath.CodedWorkflows;
using UiPath.Robot.Activities.Api;

// Use the namespace of the CodedWorkflow class that Studio generated for your project.
namespace InvoiceProcess;

// Extends every coded workflow and coded test case of the project.
public partial class CodedWorkflow : IBeforeAfterRun
{
    private CodedRun? _superRun;

    public void Before(BeforeRunContext context) => _superRun = SuperCode.Begin(
        context.RelativeFilePath, services.Container.Resolve<IExecutorRuntime>(), workflowInstanceId);

    public void After(AfterRunContext context) => _superRun?.Complete(context.Exception);
}

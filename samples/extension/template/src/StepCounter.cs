//-:cnd:noEmit
#if MISSING_SUPER_SOURCE
#error Set -p:SuperActivitiesRoot to the absolute path of a trusted Super Activities source checkout.
#else
using Super.Extensions;

[assembly: SuperExtension(typeof(SampleCompany.Observer.StepCounter))]

namespace SampleCompany.Observer;

#pragma warning disable SUPEREXP001
public sealed class StepCounter : IActivityObserver
{
    public string Name => "SampleCompany.Observer";
    public ObserverCapabilities Capabilities =>
        ObserverCapabilities.Activities | ObserverCapabilities.Lifecycle;

    public int CompletedSteps { get; private set; }

    public void OnActivityClosed(ActivityObservation activity)
    {
        if (!activity.IsRoot && activity.State == ActivityState.Closed) CompletedSteps++;
    }

    public void OnRun(RunObservation observation)
    {
        if (observation.Stage == RunStage.Completed)
            Console.WriteLine($"Completed steps {CompletedSteps}");
    }
}
#pragma warning restore SUPEREXP001
#endif
//+:cnd:noEmit

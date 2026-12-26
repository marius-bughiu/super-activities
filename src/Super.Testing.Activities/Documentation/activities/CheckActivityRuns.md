## Check a run

1. Install M.Super.Diagnostics.Activities and put **Super Initialize** first in the workflow.
2. Turn on **Project Settings > Super Extensions > Test profile**. The flight recorder then keeps the whole run without argument values.
3. After the steps, bind **JSON** of **Get Flight Recorder** to a String. Pass it as **Recording**.
4. Set **Activity** to the display name of a step and choose a **Check**.
5. Pass **Passed** and **Message** to UiPath's **Verify Expression**.

| Check | Passes if |
| --- | --- |
| Ran N times | The step ran exactly **Times** times. Each loop and each retry counts. |
| Never ran | The step did not run. |
| Ran before | The first run of the step started before the first run of **Other activity**, and both ran. |

An empty recording never passes, not even for **Never ran**. The same holds if the recorder dropped transitions, a capture level hid a
step, a name or designer ID was too long, or the recording does not start with the workflow. A recorder without the test profile never passes, because it does
not count hidden steps. **Message** says why.

Names must have the same case. Steps with the same name count together. **Match by** Designer ID uses the ID that Studio writes into the
XAML, such as `Sequence_1`. The host does not always keep it. The check does not pass and says so if the recording
has no designer IDs, or if a step of the same type has none and could be the one you look for.

The recorder applies the redaction rules of the run to names. If they change the name you look for, such as one with an email
address, the check does not pass and says so. Give the step another display name.

## Minimal XAML

There is no recording, so **Passed** is false.

```xml
<super:CheckActivityRuns
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Testing.Activities;assembly=Super.Testing.Activities"
    Recording="" Activity="Send order" Check="RanTimes" Times="1" />
```

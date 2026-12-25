## Test a failure

1. Put the step that should fail into a **Super Scope**. Add **Inject Fault** before it.
2. Set **Exception type** to a full type name, such as `System.TimeoutException` or
   `UiPath.Core.BusinessRuleException`.
3. Set **Times** to the number of executions that should fail. With 2 the third attempt of a retry works.
4. Turn on **Project Settings > Super Extensions > Test profile**.

**While the test profile is off, which is the default, the activity does nothing.** It does not even evaluate its
inputs, so an expression that fails has no effect. An environment
variable, a machine file or a workflow input can turn the profile off but not on.

Each run with the profile logs a warning with code `SUPER-D023`, and each fault one with `SUPER-D025`. Turn the profile off before
you publish a production process. Set `Super.Extensions.TestProfile` to `false` in the machine file of production Robots.

The type must be a public exception class of an assembly that is already loaded. The activity uses its constructor for a
message. The Robot can log the **Message**, so use test data only.

The count goes on across loops and retries of the same step and starts again with the next workflow run or when a suspended job continues. The activity
throws an ordinary exception. Catch blocks, Retry With Backoff and extensions see it like a real failure.

## Minimal XAML

With the default settings this step does nothing.

```xml
<super:InjectFault
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Testing.Activities;assembly=Super.Testing.Activities"
    ExceptionType="System.TimeoutException" Times="2" />
```

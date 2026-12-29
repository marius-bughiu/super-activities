# Wait until a file is complete

[WaitForFile.xaml](WaitForFile.xaml) reads the size immediately, then waits two seconds
between checks. It returns the first positive size it sees twice in a row.

[Poll Until](../../src/Super.Activities/Documentation/activities/PollUntil.md#timeout)
counts reads and waits against a five-minute budget. It shortens the last wait and
starts no new check at or after five minutes. It lets a running read finish.
For example, a read that starts 04:58 into the wait and returns the same positive size at
05:01 [still succeeds](../../tests/Super.Activities.Tests/PollTests.cs). If the size
changed, the wait times out.

1. [Set up the local build](../README.md) of `M.Super.Activities`. Copy
   `WaitForFile.xaml` into the project and call it with **Invoke Workflow File**.
2. Import the arguments. Pass the full path as `in_FilePath` and bind `out_FileSize`
   to an `Int64` variable.
3. Try each situation below.

| Situation | Result |
| --- | --- |
| The file appears later and grows for a while | A missing or empty file counts as not ready. Two matching positive sizes end the wait. |
| The file disappears or a read raises an `IOException` | The comparison starts over. Two new matching reads are needed. |
| The file never appears in an existing folder | The workflow raises `System.TimeoutException` with the last `FileNotFoundException` as its inner exception. |

**Not ready on** matches `System.IO.IOException`, including inner exceptions. Other
errors end the wait immediately. On Linux and macOS an access error can wrap an
`IOException` and lead to a timeout. Check the inner exception for the cause.

A program that pauses for more than two seconds while writing can look finished. If you
control that program, let it write to a temporary name and rename the file at the end.
Then `currentSize > 0` is enough as the condition.

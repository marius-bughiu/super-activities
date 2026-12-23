# Wait until a file is complete

[WaitForFile.xaml](WaitForFile.xaml) waits for a file that another program creates. It
reads the size every two seconds with [Poll Until](../../src/Super.Activities/Documentation/activities/PollUntil.md).
Once two checks in a row find the same size above zero, it returns that size. The wait
ends after five minutes at the latest.

1. Install `M.Super.Activities` in a Visual Basic UiPath project. Copy
   `WaitForFile.xaml` into the project and call it with **Invoke Workflow File**.
2. Import the arguments. Pass the full path as `in_FilePath` and bind `out_FileSize`
   to an `Int64` variable.
3. Try each situation below.

| Situation | Result |
| --- | --- |
| The file appears later and grows for a while | The workflow returns the final size. A missing file raises an `IOException`, which **Not ready on** lists. |
| The file disappears and comes back, or one read fails | The comparison starts over. The workflow still needs two checks in a row that find the same size. |
| The file never appears | After five minutes the workflow raises `System.TimeoutException`. The inner exception is the last `FileNotFoundException`. |

Any other error ends the wait at once. **Not ready on** also matches inner exceptions. On
Linux and macOS the .NET error for a denied access contains an `IOException`, so a missing
permission leads to the timeout there. The inner exception then names the cause.

A program that pauses for more than two seconds while writing can look finished. If you
control that program, let it write to a temporary name and rename the file at the end.
Then `currentSize > 0` is enough as the condition.

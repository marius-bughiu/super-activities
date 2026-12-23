using Xunit;

namespace Super.Governance.Activities.Tests;

// The code of Invoke Code starts programs in many forms. "command" comes from outside in all of
// them. An expected null means that only constants decide what runs.
public sealed class ProcessCodeTests
{
    [Theory]
    [InlineData("Process.Start(command)", "Start")]
    [InlineData("process.start(command)", "start")]
    [InlineData("If ready Then Process.Start(\"cmd.exe\", \"/c \" & command)", "Start")]
    [InlineData("Dim id = Microsoft.VisualBasic.Interaction.Shell(command)", "Shell")]
    [InlineData("Dim info = New System.Diagnostics.ProcessStartInfo(command)\nProcess.Start(info)", "ProcessStartInfo")]
    [InlineData("Dim info As New ProcessStartInfo\ninfo.FileName = command\nProcess.Start(info)", "FileName")]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\ninfo.Arguments = \"/c \"\ninfo.Arguments &= command", "Arguments")]
    [InlineData("p.StartInfo.FileName = \"cmd.exe\"\np.StartInfo.Arguments = \"/c \" _\n  & command", "Arguments")]
    [InlineData("p.StartInfo = New ProcessStartInfo() With {\n  .FileName = \"cmd.exe\",\n  .Arguments = command\n}", "ProcessStartInfo")]
    [InlineData("Dim p = New Process With {.StartInfo = New ProcessStartInfo With {.FileName = command}}", "ProcessStartInfo")]
    [InlineData("With p.StartInfo : .FileName = command : End With", "FileName")]
    [InlineData("With New ProcessStartInfo(\"cmd.exe\")\n.Arguments = command\nEnd With", "Arguments")]
    // Another method can return any program.
    [InlineData("Dim info As ProcessStartInfo = Build(command)\nProcess.Start(info)", "Start")]
    [InlineData("Dim info = New ProcessStartInfo(\"a.exe\")\ninfo = Build(command)\nProcess.Start(info)", "Start")]
    [InlineData("Process.Start(in_Info)", "Start")]
    // VB ignores case, so these variables look like the types Path, File and Process.
    [InlineData("Dim path = command\nProcess.Start(path)", "Start")]
    [InlineData("Dim folder = command, file As String = folder & \"\\run.bat\"\nProcess.Start(file)", "Start")]
    [InlineData("For Each file In files\nShell(file)\nNext", "Shell")]
    [InlineData("Using process As New Process\nprocess.StartInfo.FileName = command\nEnd Using", "FileName")]
    [InlineData("Process.Start(File.ReadAllText(\"command.txt\"))", "Start")]
    [InlineData("Dim info As New ProcessStartInfo(Environment.GetEnvironmentVariable(\"COMMAND\"))", "ProcessStartInfo")]
    [InlineData("Process.Start(\"run.exe\", File.ReadAllText(\"command.txt\").Length.ToString)", null)]
    [InlineData("Const tool As String = \"notepad.exe\"\nProcess.Start(tool)", null)]
    [InlineData("Process.Start(Path.Combine(\"C:\\Tools\", \"run.exe\"))", null)]
    [InlineData("Process.Start(\"notepad.exe\")", null)]
    [InlineData("Shell(\"calc.exe\", AppWinStyle.Hide)", null)]
    [InlineData("Dim info = New ProcessStartInfo(\"notepad.exe\")\nProcess.Start(info)", null)]
    [InlineData("Dim info As ProcessStartInfo = New ProcessStartInfo(\"notepad.exe\")\ninfo.WorkingDirectory = folder\nProcess.Start(info)", null)]
    [InlineData("Process.Start(New ProcessStartInfo(\"notepad.exe\") With {.WorkingDirectory = folder})", null)]
    [InlineData("With New ProcessStartInfo(\"notepad.exe\")\n.WorkingDirectory = folder\nEnd With", null)]
    [InlineData("Const folder As String = \"C:\\Tools\", tool As System.String = \"notepad.exe\"\nProcess.Start(tool)", null)]
    [InlineData("Const tool = \"notepad.exe\"\nDim other = command\nProcess.Start(other)", "Start")]
    [InlineData("Const tool = \"notepad.exe\" : Dim other = command : Process.Start(other)", "Start")]
    // Other types have members with these names.
    [InlineData("Dim dialog As New OpenFileDialog\ndialog.FileName = command", null)]
    [InlineData("With dialog\n.FileName = command\nEnd With", null)]
    [InlineData("With p.StartInfo\n.FileName = \"a.exe\"\nEnd With\nWith dialog\n.FileName = command\nEnd With", null)]
    public void FindsProgramsInVisualBasic(string code, string? call)
    {
        Assert.Equal(call, ProcessCode.Find(new(code, csharp: false)));
        Assert.All(Synthetic.Recase(code), other => Assert.Equal(call, ProcessCode.Find(new(other, csharp: false)), ignoreCase: true));
    }

    [Theory]
    [InlineData("Process.Start(command);", "Start")]
    [InlineData("shell.AddScript(command);", "AddScript")]
    [InlineData("Process.Start(new ProcessStartInfo { FileName = command });", "ProcessStartInfo")]
    [InlineData("var p = new Process { StartInfo = new ProcessStartInfo { FileName = \"cmd.exe\", Arguments = command } }; p.Start();", "ProcessStartInfo")]
    [InlineData("var p = new Process { StartInfo = { FileName = \"cmd.exe\", Arguments = command } };", "StartInfo")]
    [InlineData("var p = new Process { StartInfo = new() { FileName = command } };", "ProcessStartInfo")]
    [InlineData("var info = new ProcessStartInfo(\"cmd.exe\", $\"/c {command}\") { UseShellExecute = false };", "ProcessStartInfo")]
    [InlineData("ProcessStartInfo info = new(command); Process.Start(info);", "ProcessStartInfo")]
    [InlineData("ProcessStartInfo info = new(\"cmd.exe\"); info.Arguments += command; Process.Start(info);", "Arguments")]
    [InlineData("p.StartInfo.FileName = command; p.Start();", "FileName")]
    [InlineData("info = other; Process.Start(info);", "Start")]
    [InlineData("var path = command; Process.Start(path);", "Start")]
    [InlineData("Process.Start(File.ReadAllText(\"command.txt\"));", "Start")]
    [InlineData("p.StartInfo.Arguments = Environment.GetEnvironmentVariable(\"COMMAND\");", "Arguments")]
    [InlineData("const string tool = \"notepad.exe\"; Process.Start(tool);", null)]
    [InlineData("const System.String tool = \"notepad.exe\"; Process.Start(tool);", null)]
    [InlineData("const global::System.String tool = \"notepad.exe\"; Process.Start(tool);", null)]
    [InlineData("const string folder = \"C:\\\\Tools\", tool = \"notepad.exe\"; Process.Start(tool);", null)]
    [InlineData("const string tool = \"notepad.exe\"; var other = command; Process.Start(other);", "Start")]
    [InlineData("var info = new ProcessStartInfo(\"notepad.exe\"); Process.Start(info);", null)]
    [InlineData("var info = new System.Diagnostics.ProcessStartInfo(\"a.exe\") { WorkingDirectory = folder }; Process.Start(info);", null)]
    [InlineData("var p = new Process { StartInfo = new() { FileName = \"a.exe\", WorkingDirectory = folder } }; p.Start();", null)]
    [InlineData("var p = new Process { StartInfo = new ProcessStartInfo(\"a.exe\") { Arguments = \"/c dir\" }, EnableRaisingEvents = wait };", null)]
    [InlineData("dialog.FileName = command; report.Arguments = command;", null)]
    // C# distinguishes case.
    [InlineData("process.start(command);", null)]
    public void FindsProgramsInCSharp(string code, string? call) => Assert.Equal(call, ProcessCode.Find(new(code, csharp: true)));
}

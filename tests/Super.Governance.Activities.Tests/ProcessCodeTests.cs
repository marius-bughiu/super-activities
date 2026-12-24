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
    // More places that declare a name.
    [InlineData("Dim first = \"a.exe\", path = command\nProcess.Start(path)", "Start")]
    [InlineData("Static path = command\nProcess.Start(path)", "Start")]
    [InlineData("files.ForEach(Sub(file) Process.Start(file))", "Start")]
    [InlineData("Run(Function(folder, file) Process.Start(file))", "Start")]
    [InlineData("Dim ids = From folder In folders, file In folder Select Process.Start(file)", "Start")]
    [InlineData("Dim ids = From item In items Let path = item.Name Select Process.Start(path)", "Start")]
    [InlineData("For Each file As String In files\nProcess.Start(\"a.exe\", String.Empty)\nNext", null)]
    // A number cannot change the command.
    [InlineData("Dim copies As Integer = Read()\nProcess.Start(\"print.exe\", \"-n \" & copies)", null)]
    [InlineData("Dim day As System.DateTime = Read()\nProcess.Start(\"print.exe\", day.ToString(\"yyyy\"))", null)]
    [InlineData("Dim copies = Read()\nProcess.Start(\"print.exe\", \"-n \" & copies)", "Start")]
    [InlineData("Dim copies As String() = Read()\nProcess.Start(\"print.exe\", copies(0))", "Start")]
    [InlineData("If ready Then\nDim copies As Integer = Read()\nElse\nDim copies As String = Read()\nProcess.Start(copies)\nEnd If", "Start")]
    // A comment never runs.
    [InlineData("Rem Process.Start(command)", null)]
    [InlineData("Process.Start(\"a.exe\") Rem Process.Start(command)", null)]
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
    [InlineData("ProcessStartInfo info = new(\"a.exe\"); info ??= other; Process.Start(info);", "Start")]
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
    // A local variable can still have the name of a type.
    [InlineData("var Path = command; Process.Start(Path);", "Start")]
    [InlineData("System.String Path = command; Process.Start(Path);", "Start")]
    [InlineData("string? Path = command; Process.Start(Path);", "Start")]
    [InlineData("string[] Path = Read(); Process.Start(Path[0]);", "Start")]
    [InlineData("Dictionary<string, List<string>> Path = Read(); Process.Start(Path[\"a\"][0]);", "Start")]
    [InlineData("string first = \"a.exe\", Path = command; Process.Start(Path);", "Start")]
    [InlineData("string first, Path; Path = command; Process.Start(Path);", "Start")]
    [InlineData("foreach (var Path in files) Process.Start(Path);", "Start")]
    [InlineData("if (Find(out string Path)) Process.Start(Path);", "Start")]
    [InlineData("if (value is string Path) Process.Start(Path);", "Start")]
    [InlineData("switch (value) { case string Path: Process.Start(Path); break; }", "Start")]
    [InlineData("switch (value) { case string Path when ready: Process.Start(Path); break; }", "Start")]
    [InlineData("var (folder, Path) = Read(); Process.Start(Path);", "Start")]
    [InlineData("void Open(string Path) { Process.Start(Path); }", "Start")]
    [InlineData("files.ForEach(Path => Process.Start(Path));", "Start")]
    [InlineData("Run((folder, Path) => Process.Start(Path));", "Start")]
    [InlineData("var ids = from Path in files select Process.Start(Path);", "Start")]
    [InlineData("var ids = from item in items let Path = item.Name select Process.Start(Path);", "Start")]
    [InlineData("ProcessStartInfo info = new(\"cmd.exe\"); info.Arguments ??= command; Process.Start(info);", "Arguments")]
    // Nothing here declares Path or DateTime.
    [InlineData("var tool = Path.Combine(\"C:\\Tools\", \"a.exe\"); Process.Start(\"a.exe\", Path.DirectorySeparatorChar.ToString());", null)]
    [InlineData("var folder = ready ? Path : other; Process.Start(\"a.exe\", Path.DirectorySeparatorChar.ToString());", null)]
    [InlineData("bool more = count > Path; Process.Start(\"a.exe\", Path.DirectorySeparatorChar.ToString());", null)]
    [InlineData("if (value is not Path) return; Process.Start(\"a.exe\", Path.DirectorySeparatorChar.ToString());", null)]
    [InlineData("var first = value as Func<string, DateTime, bool>; Process.Start(\"a.exe\", DateTime.Now.ToString(\"yyyy\"));", null)]
    [InlineData("Run((Func<string, DateTime, bool> check) => Process.Start(\"a.exe\", DateTime.Now.ToString(\"yyyy\")));", null)]
    [InlineData("var name = value switch { DateTime => 1, _ => 2 }; Process.Start(\"a.exe\", DateTime.Now.ToString(\"yyyy\"));", null)]
    // A number cannot change the command.
    [InlineData("int copies = Read(); Process.Start(\"print.exe\", \"-n \" + copies);", null)]
    [InlineData("var copies = Read(); Process.Start(\"print.exe\", \"-n \" + copies);", "Start")]
    [InlineData("{ int copies = Read(); } { string copies = Read(); Process.Start(copies); }", "Start")]
    public void FindsProgramsInCSharp(string code, string? call) => Assert.Equal(call, ProcessCode.Find(new(code, csharp: true)));
}

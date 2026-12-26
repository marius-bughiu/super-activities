using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

// The prompt is a script for this program: what to write, how to end and what to start. The tests decide what an agent
// would say, so this program knows no agent.
if (args is ["sleep"])
{
    Thread.Sleep(TimeSpan.FromMinutes(5));
    return 0;
}

using var input = Console.OpenStandardInput();
using var copy = new MemoryStream();
input.CopyTo(copy);
var prompt = Encoding.UTF8.GetString(copy.ToArray());
var script = JsonSerializer.Deserialize<Script>(prompt)!;

int schema = Array.IndexOf(args, "--output-schema");
Write(script.Log, JsonSerializer.Serialize(new
{
    arguments = args,
    folder = Environment.CurrentDirectory,
    prompt,
    schema = schema < 0 ? null : File.ReadAllText(args[schema + 1]),
    variables = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(item => (string)item.Key, item => (string?)item.Value)
}));

if (script.Child != null)
{
    bool session = script.Session && OperatingSystem.IsLinux();
    string[] child = session ? ["/usr/bin/setsid", Environment.ProcessPath!, "sleep"] : [Environment.ProcessPath!, "sleep"];
    // Its own streams, so that it does not hold the output of this program.
    var start = new ProcessStartInfo(child[0], child[1..]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
    using var started = Process.Start(start)!;
    Write(script.Child, $"{Environment.ProcessId} {started.Id}");
}
if (script.Error != null) Console.Error.Write(script.Error);
using (var output = Console.OpenStandardOutput())
{
    foreach (var line in script.Lines ?? []) output.Write(Encoding.UTF8.GetBytes(line + "\n"));
    if (script.LongLine > 0)
    {
        var part = new byte[1024 * 1024];
        Array.Fill(part, (byte)'x');
        for (int i = 0; i < script.LongLine; i++) output.Write(part);
    }
}
if (script.Wait) Thread.Sleep(TimeSpan.FromMinutes(5));
return script.Exit;

// A reader never sees half of the text.
static void Write(string file, string text)
{
    File.WriteAllText(file + ".new", text);
    File.Move(file + ".new", file, overwrite: true);
}

internal sealed record Script(string Log, string[]? Lines, int Exit, string? Error, string? Child, bool Session, bool Wait, int LongLine);

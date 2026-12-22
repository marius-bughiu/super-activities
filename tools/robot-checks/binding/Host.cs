using System.Activities;
using System.Runtime.Loader;

// Load the host's DiagnosticSource before making the candidate's dependencies visible.
using var trace = new System.Diagnostics.Activity("host").Start();
Console.Write($"DiagnosticSource={typeof(System.Diagnostics.Activity).Assembly.GetName().Version} ");
var context = AssemblyLoadContext.Default;
var folder = Path.GetDirectoryName(args[0]);
context.Resolving += (current, name) =>
{
    var file = Path.Combine(folder, name.Name + ".dll");
    return File.Exists(file) ? current.LoadFromAssemblyPath(file) : null;
};

try
{
    var probe = context.LoadFromAssemblyPath(args[0]).GetType("Probe", throwOnError: true);
    new WorkflowInvoker((Activity)Activator.CreateInstance(probe)).Invoke();
    Console.WriteLine("Workflow completed");
    return 0;
}
catch (FileLoadException error)
{
    Console.WriteLine($"FileLoadException requested {error.FileName}");
    return 2;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

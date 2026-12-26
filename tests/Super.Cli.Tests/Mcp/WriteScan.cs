using System.Reflection;
using System.Reflection.Emit;

namespace Super.Cli.Tests.Mcp;

/// <summary>Follows all calls inside the CLI and finds those that could change a file, a process, a server or a setting.</summary>
internal static class WriteScan
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    // The members of each type that only read. Every other member of these types counts as a write.
    private static readonly Dictionary<string, string[]> Reading = new()
    {
        ["System.IO.File"] = ["Exists", "ReadAllBytes", "ReadAllBytesAsync", "ReadAllText", "ReadAllTextAsync", "GetAttributes", "OpenRead"],
        ["System.IO.Directory"] = ["Exists", "EnumerateFiles", "EnumerateDirectories", "GetCurrentDirectory"],
        ["System.IO.FileInfo"] = [".ctor", "get_Length", "get_Exists", "get_Attributes"],
        ["System.IO.FileStream"] = [],
        ["System.IO.StreamWriter"] = [],
        ["System.Diagnostics.Process"] = [],
        ["System.Net.Http.HttpMethod"] = ["get_Get", "get_Post"],
        ["System.Net.Http.HttpClient"] = ["SendAsync", "get_BaseAddress"]
    };

    private static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes).GetFields().Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(code => (ushort)code.Value);

    internal static string[] Find(Func<Type, bool> start)
    {
        var assembly = typeof(Program).Assembly;
        var waiting = new Stack<MethodBase>(assembly.GetTypes().Where(start).SelectMany(Members));
        var seen = new HashSet<MethodBase>();
        var found = new SortedSet<string>();
        while (waiting.TryPop(out var method))
        {
            if (!seen.Add(method)) continue;
            foreach (var called in Calls(method))
            {
                if (called.Module.Assembly == assembly)
                {
                    waiting.Push(called);
                    // The body of an async method or iterator is in a nested type.
                    foreach (var nested in called.DeclaringType!.GetNestedTypes(All).Where(type => type.Name.StartsWith($"<{called.Name}>")))
                        foreach (var body in Members(nested)) waiting.Push(body);
                }
                else if (called.DeclaringType?.FullName is { } type && Reading.TryGetValue(type, out var reading) && !reading.Contains(called.Name) ||
                    called is { Name: nameof(Environment.SetEnvironmentVariable) })
                    found.Add($"{method.DeclaringType}.{method.Name} calls {called.DeclaringType}.{called.Name}");
            }
        }
        return [.. found];
    }

    private static IEnumerable<MethodBase> Members(Type type) => type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All));

    private static IEnumerable<MethodBase> Calls(MethodBase method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il) yield break;
        var types = method.DeclaringType!.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
        var methods = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int i = 0; i < il.Length;)
        {
            ushort value = il[i++];
            if (value == 0xFE) value = (ushort)(value << 8 | il[i++]);
            var code = Codes[value];
            if (code.OperandType is OperandType.InlineMethod && method.Module.ResolveMethod(BitConverter.ToInt32(il, i), types, methods) is { } called) yield return called;
            i += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4
            };
        }
    }
}

using System.Reflection;

namespace Super.Extensions;

/// <summary>
/// Finds the CoreWF members the live hook needs. Tests replace it (see
/// <see cref="LiveExecutionHook.Resolver"/>) to simulate a runtime build where a member is missing.
/// </summary>
internal interface IHookMemberResolver
{
    FieldInfo? FindField(Type type, string name);

    PropertyInfo? FindProperty(Type type, string name);

    MethodInfo? FindMethod(Type type, string name);
}

/// <summary>Reflection over instance members, public or not, searching base types too.</summary>
internal sealed class ReflectionHookMemberResolver : IHookMemberResolver
{
    public static readonly ReflectionHookMemberResolver Instance = new();

    private const BindingFlags InstanceAny = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public FieldInfo? FindField(Type type, string name)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            var field = t.GetField(name, InstanceAny | BindingFlags.DeclaredOnly);
            if (field is not null)
            {
                return field;
            }
        }
        return null;
    }

    public PropertyInfo? FindProperty(Type type, string name)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            var property = t.GetProperty(name, InstanceAny | BindingFlags.DeclaredOnly);
            if (property is not null)
            {
                return property;
            }
        }
        return null;
    }

    public MethodInfo? FindMethod(Type type, string name) => type.GetMethod(name, InstanceAny);
}

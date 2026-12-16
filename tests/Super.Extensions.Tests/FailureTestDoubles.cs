using System.Activities;
using System.Reflection;
using Super.Activities;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Extensions.Tests;

[Flags]
public enum FailAt
{
    None = 0,
    AppliesTo = 1,
    OnBeforeExecute = 2,
    OnAfterExecute = 4,
    Callbacks = OnBeforeExecute | OnAfterExecute,
}

/// <summary>
/// Applies to <see cref="WriteMessage"/> (unless told otherwise) and throws from the chosen calls. It
/// has no parameterless constructor, so extension discovery never picks it up in other tests.
/// </summary>
public sealed class ThrowingExtension : IActivityExtension
{
    private readonly FailAt _failAt;
    private readonly Func<int, bool> _shouldFail;
    private readonly Func<Activity, bool> _appliesTo;
    private readonly Func<string, Exception> _createException;
    private readonly string _name;
    private readonly IReadOnlyList<ExtensionPropertyDefinition> _properties;
    private int _calls;

    public ThrowingExtension(
        string name,
        FailAt failAt,
        Func<int, bool>? shouldFail = null,
        Func<Activity, bool>? appliesTo = null,
        Func<string, Exception>? createException = null,
        IReadOnlyList<ExtensionPropertyDefinition>? properties = null)
    {
        _name = name;
        _failAt = failAt;
        _shouldFail = shouldFail ?? (_ => true);
        _appliesTo = appliesTo ?? (activity => activity is WriteMessage);
        _createException = createException ?? (message => new InvalidOperationException(message));
        _properties = properties ?? Array.Empty<ExtensionPropertyDefinition>();
    }

    /// <summary>Calls made to the failing callbacks (whether or not they threw).</summary>
    public int Calls => _calls;

    /// <summary>Make the Name, Properties, DeclaringType or CapturesArguments getters throw.</summary>
    public bool ThrowOnName { get; set; }
    public bool ThrowOnCapturesArguments { get; init; }

    public bool CapturesArguments => ThrowOnCapturesArguments ? throw new InvalidOperationException("CapturesArguments unavailable") : false;
    public bool ThrowOnProperties { get; init; }
    public bool ThrowOnDeclaringType { get; init; }

    public string Name => ThrowOnName ? throw new InvalidOperationException("Name unavailable") : _name;

    public Type DeclaringType => ThrowOnDeclaringType ? throw new InvalidOperationException("DeclaringType unavailable") : typeof(ThrowingExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => ThrowOnProperties ? throw new InvalidOperationException("Properties unavailable") : _properties;

    public bool AppliesTo(Activity activity)
    {
        MaybeFail(FailAt.AppliesTo);
        return _appliesTo(activity);
    }

    public void OnBeforeExecute(ExtensionExecutionContext context) => MaybeFail(FailAt.OnBeforeExecute);

    public void OnAfterExecute(ExtensionExecutionContext context) => MaybeFail(FailAt.OnAfterExecute);

    private void MaybeFail(FailAt stage)
    {
        if ((_failAt & stage) == 0)
        {
            return;
        }

        var call = Interlocked.Increment(ref _calls);
        if (_shouldFail(call))
        {
            throw _createException($"{_name} failed in {stage} (call {call}).");
        }
    }
}

/// <summary>An exception whose <see cref="Exception.Message"/> getter throws.</summary>
public sealed class HostileException : Exception
{
    public override string Message => throw new HostileException();
}

/// <summary>Discoverable extension whose constructor always throws; discovery must skip it.</summary>
public sealed class ThrowingConstructorExtension : IActivityExtension
{
    /// <summary>When set, the constructor throws this instead (on this thread only).</summary>
    [ThreadStatic]
    public static Func<Exception>? NextException;

    public ThrowingConstructorExtension() => throw (NextException?.Invoke() ?? new InvalidOperationException("constructor failure"));

    public string Name => "ThrowingConstructor";

    public Type DeclaringType => typeof(ThrowingConstructorExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => true;

    public void OnBeforeExecute(ExtensionExecutionContext context) { }

    public void OnAfterExecute(ExtensionExecutionContext context) { }
}

/// <summary>Project settings reader backed by a dictionary.</summary>
public sealed class DictionarySettingsReader : IActivitiesSettingsReader
{
    private readonly Dictionary<string, object> _values;

    public DictionarySettingsReader(Dictionary<string, object> values) => _values = values;

    public bool TryGetValue<T>(string key, out T value)
    {
        if (_values.TryGetValue(key, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }
        value = default!;
        return false;
    }
}

/// <summary>Captures what a design registration adds to Project Settings.</summary>
public sealed class StubSettingsService : IActivitiesSettingsService
{
    public List<SettingsCategory> Categories { get; } = new();
    public List<SettingDescriptionBase> Settings { get; } = new();

    public void AddCategory(SettingsCategory category) => Categories.Add(category);

    public void AddSection(SettingsCategory category, SettingsSection section) { }

    public void AddSetting(SettingsEditorControlContainer parent, SettingDescriptionBase setting) => Settings.Add(setting);

    public void AddSetting(SettingsEditorControlContainer parent, SettingsEditorControl setting) { }

    public bool TrySetValue(string key, string value) => true;

    public Task<bool> TrySetValueAsync(string key, string value) => Task.FromResult(true);

    public IDisposable RegisterValueChangedObserver(SettingsObserver observer) => new Noop();

    public bool TryGetValue<T>(string key, out T value)
    {
        value = default!;
        return false;
    }

    private sealed class Noop : IDisposable
    {
        public void Dispose() { }
    }
}

/// <summary>
/// Robot host stand-in that records what Super logs. Create it with
/// <c>DispatchProxy.Create&lt;IExecutorRuntime, RecordingExecutorRuntime&gt;()</c>.
/// </summary>
public class RecordingExecutorRuntime : DispatchProxy
{
    public List<string> Messages { get; } = new();

    /// <summary>Every logged line with its level.</summary>
    public List<(System.Diagnostics.TraceEventType Level, string Message)> Entries { get; } = new();

    /// <summary>What the runtime returns as the run's project settings, as the Robot does.</summary>
    public IActivitiesSettingsReader? Settings { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(IExecutorRuntime.LogMessage) && args?.Length > 0 && args[0] is LogMessage message)
        {
            Messages.Add(message.Message);
            Entries.Add((message.EventType, message.Message));
        }

        if (targetMethod?.Name == "get_" + nameof(IExecutorRuntime.Settings))
        {
            return Settings;
        }

        var returnType = targetMethod?.ReturnType;
        return returnType is not null && returnType.IsValueType && returnType != typeof(void)
            ? Activator.CreateInstance(returnType)
            : null;
    }
}

/// <summary>
/// Resolves CoreWF members like the real hook, except that one member can be reported missing and
/// <c>TrackingProvider.AddParticipant</c> can be replaced.
/// </summary>
internal sealed class FaultyResolver : IHookMemberResolver
{
    private static readonly IHookMemberResolver Real = ReflectionHookMemberResolver.Instance;
    private readonly string? _missing;
    private readonly MethodInfo? _addParticipant;
    private readonly PropertyInfo? _trackingFlag;
    private readonly Action? _beforeLookup;

    /// <param name="beforeLookup">Runs before every field lookup, for example to simulate another workflow binding meanwhile.</param>
    public FaultyResolver(string? missing = null, MethodInfo? addParticipant = null, PropertyInfo? trackingFlag = null, Action? beforeLookup = null)
    {
        _missing = missing;
        _addParticipant = addParticipant;
        _trackingFlag = trackingFlag;
        _beforeLookup = beforeLookup;
    }

    public FieldInfo? FindField(Type type, string name)
    {
        _beforeLookup?.Invoke();
        return name == _missing ? null : Real.FindField(type, name);
    }

    public PropertyInfo? FindProperty(Type type, string name)
    {
        if (name == _missing)
        {
            return null;
        }
        return name == "HasTrackingParticipant" && _trackingFlag is not null ? _trackingFlag : Real.FindProperty(type, name);
    }

    public MethodInfo? FindMethod(Type type, string name)
    {
        if (name == _missing)
        {
            return null;
        }
        return name == "AddParticipant" && _addParticipant is not null ? _addParticipant : Real.FindMethod(type, name);
    }
}

/// <summary>Stands in for a tracking provider whose AddParticipant throws.</summary>
public static class RejectingTrackingProvider
{
    public static void AddParticipant(System.Activities.Tracking.TrackingParticipant participant)
        => throw new InvalidOperationException("the tracking provider rejected the participant");
}

/// <summary>Records that it ran, so a test can see which branch of a workflow executed.</summary>
public sealed class Mark : CodeActivity
{
    public static readonly List<string> Marks = new();

    public string Label { get; set; } = string.Empty;

    protected override void Execute(CodeActivityContext context) => Marks.Add(Label);
}

/// <summary>A host-side tracking participant that only counts the records it receives.</summary>
public sealed class CountingTrackingParticipant : System.Activities.Tracking.TrackingParticipant
{
    public int Records { get; private set; }

    protected override void Track(System.Activities.Tracking.TrackingRecord record, TimeSpan timeout) => Records++;
}

/// <summary>Stands in for a HasTrackingParticipant whose setter has no effect.</summary>
public static class IgnoredTrackingFlag
{
    public static bool HasTrackingParticipant
    {
        get => false;
        set { }
    }
}

/// <summary>Stands in for a WorkflowInstance whose HasTrackingParticipant setter throws.</summary>
public static class RejectingTrackingFlag
{
    public static bool HasTrackingParticipant
    {
        get => false;
        set => throw new InvalidOperationException("the tracking flag cannot be set");
    }
}

/// <summary>Records, from inside the running workflow, whether its host has a tracking provider installed.</summary>
public sealed class ProbeTrackingProvider : CodeActivity
{
    public static readonly List<bool> Installed = new();

    protected override void Execute(CodeActivityContext context)
    {
        var resolver = ReflectionHookMemberResolver.Instance;
        var executor = resolver.FindField(typeof(ActivityContext), "_executor")!.GetValue(context)!;
        var host = resolver.FindField(executor.GetType(), "_host")!.GetValue(executor)!;
        Installed.Add(resolver.FindField(host.GetType(), "_trackingProvider")!.GetValue(host) is not null);
    }
}

/// <summary>Records the id of the workflow run it executes in.</summary>
public sealed class RecordInstanceId : CodeActivity
{
    public static readonly List<Guid> Ids = new();

    protected override void Execute(CodeActivityContext context) => Ids.Add(context.WorkflowInstanceId);
}

/// <summary>
/// HasTrackingParticipant with the real setter but a getter that throws, so the attach fails after
/// tracking was turned on.
/// </summary>
internal sealed class UnreadableTrackingFlag : PropertyInfo
{
    private readonly PropertyInfo _real;
    private readonly bool _cannotTurnOff;

    /// <param name="cannotTurnOff">Make setting the flag back to false throw as well.</param>
    public UnreadableTrackingFlag(PropertyInfo real, bool cannotTurnOff = false)
    {
        _real = real;
        _cannotTurnOff = cannotTurnOff;
    }

    public static bool ThrowingGetter() => throw new InvalidOperationException("the tracking flag cannot be read");

    public override MethodInfo? GetSetMethod(bool nonPublic)
    {
        var setter = _real.GetSetMethod(nonPublic);
        return _cannotTurnOff && setter is not null ? new OneWaySetter(setter) : setter;
    }

    public override MethodInfo? GetGetMethod(bool nonPublic) => typeof(UnreadableTrackingFlag).GetMethod(nameof(ThrowingGetter));

    public override PropertyAttributes Attributes => _real.Attributes;
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override Type PropertyType => typeof(bool);
    public override Type? DeclaringType => _real.DeclaringType;
    public override string Name => _real.Name;
    public override Type? ReflectedType => _real.ReflectedType;
    public override MethodInfo[] GetAccessors(bool nonPublic) => _real.GetAccessors(nonPublic);
    public override ParameterInfo[] GetIndexParameters() => Array.Empty<ParameterInfo>();
    public override object? GetValue(object? obj, BindingFlags invokeAttr, Binder? binder, object?[]? index, System.Globalization.CultureInfo? culture) => throw new NotSupportedException();
    public override void SetValue(object? obj, object? value, BindingFlags invokeAttr, Binder? binder, object?[]? index, System.Globalization.CultureInfo? culture) => throw new NotSupportedException();
    public override object[] GetCustomAttributes(bool inherit) => Array.Empty<object>();
    public override object[] GetCustomAttributes(Type attributeType, bool inherit) => Array.Empty<object>();
    public override bool IsDefined(Type attributeType, bool inherit) => false;
}

/// <summary>The real HasTrackingParticipant setter, except that setting it to false throws.</summary>
internal sealed class OneWaySetter : MethodInfo
{
    private readonly MethodInfo _real;

    public OneWaySetter(MethodInfo real) => _real = real;

    public override object? Invoke(object? obj, BindingFlags invokeAttr, Binder? binder, object?[]? parameters, System.Globalization.CultureInfo? culture)
        => parameters?.Length == 1 && parameters[0] is false
            ? throw new TargetInvocationException(new InvalidOperationException("tracking cannot be turned off"))
            : _real.Invoke(obj, invokeAttr, binder, parameters, culture);

    public override ICustomAttributeProvider ReturnTypeCustomAttributes => _real.ReturnTypeCustomAttributes;
    public override MethodInfo GetBaseDefinition() => _real.GetBaseDefinition();
    public override MethodImplAttributes GetMethodImplementationFlags() => _real.GetMethodImplementationFlags();
    public override ParameterInfo[] GetParameters() => _real.GetParameters();
    public override RuntimeMethodHandle MethodHandle => _real.MethodHandle;
    public override MethodAttributes Attributes => _real.Attributes;
    public override Type? DeclaringType => _real.DeclaringType;
    public override string Name => _real.Name;
    public override Type? ReflectedType => _real.ReflectedType;
    public override object[] GetCustomAttributes(bool inherit) => _real.GetCustomAttributes(inherit);
    public override object[] GetCustomAttributes(Type attributeType, bool inherit) => _real.GetCustomAttributes(attributeType, inherit);
    public override bool IsDefined(Type attributeType, bool inherit) => _real.IsDefined(attributeType, inherit);
}

/// <summary>Stands in for a tracking provider whose AddParticipant throws an exception with an unreadable message.</summary>
public static class HostileTrackingProvider
{
    public static void AddParticipant(System.Activities.Tracking.TrackingParticipant participant) => throw new HostileException();
}

/// <summary>Reflection targets that throw a fatal exception.</summary>
public static class FatalReflectionTarget
{
    public static bool ThrowOutOfMemory() => throw new OutOfMemoryException("test: out of memory");
}

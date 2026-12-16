using System.Activities;
using Super.Activities;
using UiPath.Activities.Api.Base;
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
/// Applies to <see cref="WriteMessage"/> and throws from the chosen calls. It has no parameterless
/// constructor, so extension discovery never picks it up in other tests.
/// </summary>
public sealed class ThrowingExtension : IActivityExtension
{
    private readonly FailAt _failAt;
    private readonly Func<int, bool> _shouldFail;
    private int _calls;

    public ThrowingExtension(string name, FailAt failAt, Func<int, bool>? shouldFail = null)
    {
        Name = name;
        _failAt = failAt;
        _shouldFail = shouldFail ?? (_ => true);
    }

    /// <summary>Calls made to the failing callbacks (whether or not they threw).</summary>
    public int Calls => _calls;

    public string Name { get; }

    public Type DeclaringType => typeof(ThrowingExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties { get; } = Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity)
    {
        MaybeFail(FailAt.AppliesTo);
        return activity is WriteMessage;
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
            throw new InvalidOperationException($"{Name} failed in {stage} (call {call}).");
        }
    }
}

/// <summary>Discoverable extension whose constructor always throws; discovery must skip it.</summary>
public sealed class ThrowingConstructorExtension : IActivityExtension
{
    public ThrowingConstructorExtension() => throw new InvalidOperationException("constructor failure");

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

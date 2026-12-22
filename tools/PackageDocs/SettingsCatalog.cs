using System.Globalization;
using System.Reflection;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace PackageDocs;

internal sealed record Setting(string Key, string Label, string Description, string Type, string DefaultValue);

internal sealed record SettingsCatalog(string? Category, IReadOnlyList<Setting> Settings)
{
    internal static SettingsCatalog Read(Assembly assembly)
    {
        var types = assembly.GetExportedTypes();
        var api = DispatchProxy.Create<IWorkflowDesignApi, Capture>();
        var capture = (Capture)api;
        foreach (var type in types.Where(t => t.Name.EndsWith("SettingKeys", StringComparison.Ordinal)))
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!field.IsLiteral || field.Name == "Category") continue;
                if (field.GetRawConstantValue() is not string key || string.IsNullOrWhiteSpace(key))
                    throw new InvalidDataException($"Expected a nonempty string key for {type.Name}.{field.Name}.");
                if (!capture.Unregistered.Add(key))
                    throw new InvalidDataException($"Duplicate setting key '{key}'.");
            }
        }

        foreach (var type in types.Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(IRegisterWorkflowDesignApi))))
        {
            var registration = (IRegisterWorkflowDesignApi)Activator.CreateInstance(type)!;
            registration.Initialize(api);
        }

        if (capture.Unregistered.Count != 0)
            throw new InvalidDataException($"No Studio registration for {string.Join(", ", capture.Unregistered)}.");
        return new(capture.Category?.Header, capture.Settings);
    }

    // Run the same Initialize entry point as Studio. Only settings registration is available at pack time.
    private class Capture : DispatchProxy, IActivitiesSettingsService
    {
        public HashSet<string> Unregistered { get; } = new(StringComparer.Ordinal);
        public SettingsCategory? Category { get; private set; }
        public List<Setting> Settings { get; } = [];

        protected override object Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == "get_" + nameof(IWorkflowDesignApi.Settings)
                ? this
                : throw new NotSupportedException($"Unsupported Studio API during settings registration '{method?.Name}'.");

        public void AddCategory(SettingsCategory category)
        {
            if (Category != null || string.IsNullOrWhiteSpace(category.Header))
                throw new InvalidDataException("Package docs support one named settings category per package.");
            Category = category;
        }

        public void AddSetting(SettingsEditorControlContainer parent, SettingDescriptionBase setting)
        {
            if (Category == null || parent != Category)
                throw new InvalidDataException($"Setting '{setting.Key}' needs a registered category.");
            if (!Unregistered.Remove(setting.Key))
                throw new InvalidDataException($"Duplicate or undeclared Studio setting '{setting.Key}'.");
            if (string.IsNullOrWhiteSpace(setting.Label) || string.IsNullOrWhiteSpace(setting.Description))
                throw new InvalidDataException($"Setting '{setting.Key}' needs a label and description.");

            var (type, value) = setting switch
            {
                SingleValueEditorDescription<bool> b => ("bool", b.DefaultValue ? "true" : "false"),
                SingleValueEditorDescription<int> i => ("int", i.DefaultValue.ToString(CultureInfo.InvariantCulture)),
                SingleValueEditorDescription<string> s =>
                    ("string", s.DefaultValue switch { null => "null", "" => "empty", var text => text }),
                _ => throw new NotSupportedException($"Unsupported editor for '{setting.Key}' ({setting.GetType()}).")
            };
            Settings.Add(new(setting.Key, setting.Label, setting.Description, type, value));
        }

        public void AddSection(SettingsCategory category, SettingsSection section) =>
            throw new NotSupportedException("Package docs do not yet support settings sections.");
        public void AddSetting(SettingsEditorControlContainer parent, SettingsEditorControl setting) =>
            throw new NotSupportedException($"Unsupported settings control '{setting.GetType()}'.");
        public bool TrySetValue(string key, string value) => throw new NotSupportedException();
        public Task<bool> TrySetValueAsync(string key, string value) => throw new NotSupportedException();
        public bool TryGetValue<T>(string key, out T value) => throw new NotSupportedException();
        public IDisposable RegisterValueChangedObserver(SettingsObserver observer) => throw new NotSupportedException();
    }
}

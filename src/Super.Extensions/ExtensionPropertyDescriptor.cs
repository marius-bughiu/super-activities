using System.Activities;
using System.ComponentModel;
using System.Xaml;

namespace Super.Extensions;

/// <summary>
/// A synthetic <see cref="PropertyDescriptor"/> that exposes one extension property to any
/// <see cref="TypeDescriptor"/>-driven surface (e.g. a property grid). Get/Set are backed by the
/// same attached-property store the runtime reads, so design-time edits and runtime reads agree.
/// </summary>
[Obsolete("For legacy TypeDescriptor compatibility only.")]
internal sealed class ExtensionPropertyDescriptor : PropertyDescriptor
{
    private readonly ExtensionPropertyDefinition _definition;

    // Resolved once here (the caller guards construction), so reading or writing the value never calls
    // back into extension code. CoreWF validation reads every property through GetValue.
    private readonly AttachableMemberIdentifier _id;

    public ExtensionPropertyDescriptor(IActivityExtension extension, ExtensionPropertyDefinition definition)
        : base(definition.Name, BuildAttributes(definition))
    {
        _definition = definition;
        _id = ActivityExtensionData.Identifier(extension, definition.Name);
    }

    private static Attribute[] BuildAttributes(ExtensionPropertyDefinition def)
    {
        var attributes = new List<Attribute>();
        if (!string.IsNullOrEmpty(def.Category))
        {
            attributes.Add(new CategoryAttribute(def.Category));
        }
        if (!string.IsNullOrEmpty(def.Description))
        {
            attributes.Add(new DescriptionAttribute(def.Description));
        }
        attributes.Add(new BrowsableAttribute(def.Browsable));
        return attributes.ToArray();
    }

    public override Type ComponentType => typeof(Activity);

    public override Type PropertyType => _definition.Type;

    public override bool IsReadOnly => false;

    public override bool CanResetValue(object component) => GetValue(component) is not null;

    public override void ResetValue(object component)
    {
        if (component is Activity activity)
        {
            AttachablePropertyServices.RemoveProperty(activity, _id);
            OnValueChanged(component, EventArgs.Empty);
        }
    }

    public override bool ShouldSerializeValue(object component)
        => component is Activity activity && AttachablePropertyServices.TryGetProperty(activity, _id, out _);

    public override object? GetValue(object? component)
    {
        if (component is Activity activity && AttachablePropertyServices.TryGetProperty(activity, _id, out object? value))
        {
            return value;
        }
        return _definition.DefaultValue;
    }

    public override void SetValue(object? component, object? value)
    {
        if (component is Activity activity)
        {
            AttachablePropertyServices.SetProperty(activity, _id, value);
            OnValueChanged(component, EventArgs.Empty);
        }
    }
}

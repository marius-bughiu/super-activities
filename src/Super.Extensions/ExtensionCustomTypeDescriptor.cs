using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>
/// Wraps the activity's normal type descriptor and appends one property per applicable
/// extension property.
/// </summary>
internal sealed class ExtensionCustomTypeDescriptor : CustomTypeDescriptor
{
    private readonly Activity? _activity;

    public ExtensionCustomTypeDescriptor(ICustomTypeDescriptor? parent, Activity? activity)
        : base(parent)
    {
        _activity = activity;
    }

    public override PropertyDescriptorCollection GetProperties() => GetProperties(null);

    public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes)
    {
        var baseProperties = base.GetProperties(attributes);
        if (_activity is null)
        {
            return baseProperties;
        }

        var list = new List<PropertyDescriptor>(baseProperties.Count);
        foreach (PropertyDescriptor property in baseProperties)
        {
            list.Add(property);
        }

        foreach (var ext in SuperExtensions.ForActivity(_activity))
        {
            // Collect each extension's properties on their own, so one faulty extension cannot break the
            // property grid or the workflow validation that reads properties through this descriptor.
            var extensionProperties = new List<PropertyDescriptor>();
            try
            {
                foreach (var def in ext.Properties)
                {
                    extensionProperties.Add(new ExtensionPropertyDescriptor(ext, def));
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                SuperRuntime.Log($"extension {ext.GetType().FullName} threw {ex.GetType().FullName} while listing its properties; they are not shown.", System.Diagnostics.TraceEventType.Warning);
                continue;
            }

            list.AddRange(extensionProperties);
        }

        return new PropertyDescriptorCollection(list.ToArray());
    }
}

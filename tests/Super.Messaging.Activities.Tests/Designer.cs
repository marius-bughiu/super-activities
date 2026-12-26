using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Super.Messaging.Activities.Tests;

/// <summary>Checks an activity's catalog entry and binds every property through its Studio view model.</summary>
internal static class Designer
{
    internal sealed record Field(string Name, string Label, object Binding, bool Principal = false, bool Required = false);

    internal static InArgument<T> Input<T>(string name) => new(new Variable<T>(name));
    internal static OutArgument<T> Output<T>(string name) => new(new Variable<T>(name));

    internal static async Task Verify<TModel>(Activity activity, string title, params Field[] fields)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        var resource = type.Assembly.GetName().Name + ".Resources.ActivitiesMetadata.json";
        using var stream = type.Assembly.GetManifestResourceStream(resource);
        Assert.NotNull(stream);
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities"u8).EnumerateArray(),
            item => item.GetProperty("FullName"u8).GetString() == type.FullName);
        Assert.Equal("Messaging", entry.GetProperty("CategoryKey"u8).GetString());
        Assert.Equal(type.Name, entry.GetProperty("ShortName"u8).GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey"u8).GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(type.GetCustomAttribute<DescriptionAttribute>()?.Description, entry.GetProperty("DescriptionKey"u8).GetString());
        Assert.Equal("Private: " + title, activity.DisplayName);

        // Include the Body and Timeout that each connection inherits. Private has no setter to bind.
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.CanWrite && property.DeclaringType!.Namespace!.StartsWith("Super.")).ToArray();
        Assert.Equal(fields.Select(field => field.Name).Order(), properties.Select(property => property.Name).Order());
        foreach (var field in fields)
        {
            var property = type.GetProperty(field.Name)!;
            Assert.Equal(field.Binding.GetType(), property.PropertyType);
            property.SetValue(activity, field.Binding);
        }

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType"u8).GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        await model.InitializeAsync([.. properties.Select(property => new DisplayPropertyValue
        {
            Name = property.Name, Value = property.GetValue(activity), IsVisible = true
        })]);
        var controls = await model.GetBrowsablePropertiesAsync();
        var order = -1;
        foreach (var field in fields)
        {
            var property = type.GetProperty(field.Name)!;
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(field.Name)!.GetValue(model));
            var control = Assert.Single(controls, item => item.Name == field.Name);
            Assert.Equal(property.PropertyType, design.PropertyType);
            Assert.True(design.OrderIndex > order, $"{field.Name} is out of order.");
            order = design.OrderIndex;
            Assert.Equal(field.Label, control.DisplayName);
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.False(string.IsNullOrWhiteSpace(control.Tooltip));
            Assert.Equal(field.Required, control.IsRequired);
            if (field.Binding is Argument) Assert.Equal(field.Required, property.IsDefined(typeof(RequiredArgumentAttribute)));
            Assert.Equal(field.Principal, control.IsPrincipal);
            Assert.True(control.IsVisible);
            if (field.Binding is InArgument) Assert.True(control.SupportsExpressions);
            Assert.Equal(field.Binding, control.Value);
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}

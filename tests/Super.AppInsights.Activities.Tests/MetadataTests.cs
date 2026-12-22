using System.Activities;
using System.Activities.DesignViewModels;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class MetadataTests
{
    [Theory]
    [InlineData("Super.Activities")]
    [InlineData("Super.Extensions")]
    [InlineData("Super.AppInsights.Activities")]
    [InlineData("Super.TestFixtures")]
    public async Task EveryRegistrationResolvesAndMatchesItsDesigner(string assemblyName)
    {
        var assembly = Assembly.Load(assemblyName);
        var registrations = ActivityMetadata.Read(assembly);
        Assert.Distinct(registrations.Select(r => r.FullName));
        foreach (var registration in registrations)
            await Validate(assembly, registration);
    }

    [Theory]
    [InlineData("FullName")]
    [InlineData("ViewModelType")]
    [InlineData("IconKey")]
    public async Task RejectsMisspelledRegistration(string field)
    {
        var assembly = typeof(TrackEvent).Assembly;
        var entry = Assert.Single(ActivityMetadata.Read(assembly), r => r.FullName == typeof(TrackEvent).FullName);
        var broken = field switch
        {
            "FullName" => entry with { FullName = entry.FullName + "Typo" },
            "ViewModelType" => entry with { ViewModelType = entry.ViewModelType + "Typo" },
            _ => entry with { IconKey = "missing.png" },
        };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Validate(assembly, broken));
        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData("EventNam", typeof(InArgument<string>))]
    [InlineData("EventName", typeof(OutArgument<string>))]
    [InlineData("EventName", typeof(InArgument<int>))]
    [InlineData("EventProperties", typeof(InArgument<Dictionary<string, object>>))]
    public void RejectsMismatchedArgumentNameDirectionOrValueType(string name, Type designerType)
    {
        var error = Assert.Throws<InvalidDataException>(() => CheckBinding(typeof(TrackEvent), name, designerType));
        Assert.Contains(name, error.Message);
    }

    private static async Task Validate(Assembly assembly, ActivityMetadata.Entry entry)
    {
        var activity = assembly.GetType(entry.FullName);
        if (activity is not { IsPublic: true, IsAbstract: false } || !activity.IsAssignableTo(typeof(Activity)))
            throw new InvalidDataException($"Invalid FullName '{entry.FullName}' in {assembly.GetName().Name}.");

        var icon = $"{assembly.GetName().Name}.Resources.Icons.{entry.IconKey}";
        using var stream = assembly.GetManifestResourceStream(icon);
        if (stream == null || stream.Length == 0)
            throw new InvalidDataException($"{entry.FullName} has an unresolved IconKey '{entry.IconKey}'.");

        using var model = entry.CreateDesigner(assembly);
        await model.InitializeAsync([]);
        // Only explicit designer bindings need counterparts. Text blocks such as SuperInitialize.Note are labels.
        foreach (var property in model.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.PropertyType.IsAssignableTo(typeof(DesignProperty))) continue;
            var design = Assert.IsAssignableFrom<DesignProperty>(property.GetValue(model));
            if (design.IsNotMapped || design.Widget is TextBlockWidget) continue;
            var name = string.IsNullOrEmpty(design.ActivityPropertyName) ? property.Name : design.ActivityPropertyName;
            CheckBinding(activity, name, design.PropertyType);
        }
    }

    private static void CheckBinding(Type activity, string name, Type designerType)
    {
        var property = activity.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
        if (property?.PropertyType != designerType)
            throw new InvalidDataException(
                $"{activity.FullName}.{name} has type {property?.PropertyType.ToString() ?? "<missing>"}, " +
                $"designer expects {designerType}.");
    }
}

internal sealed record ActivityMetadata(string AssemblyRelativePath, ActivityMetadata.Entry[] Activities)
{
    internal sealed record Entry(string FullName, string IconKey, string ViewModelType)
    {
        internal DesignPropertiesViewModel CreateDesigner(Assembly assembly)
        {
            var type = assembly.GetType(ViewModelType);
            if (type is not { IsPublic: true, IsAbstract: false }
                || !type.IsAssignableTo(typeof(DesignPropertiesViewModel)))
                throw new InvalidDataException($"{FullName} has an invalid ViewModelType '{ViewModelType}'.");
            return Assert.IsAssignableFrom<DesignPropertiesViewModel>(
                Activator.CreateInstance(type, new DesignServices()));
        }
    }

    internal static Entry[] Read(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        using var stream = assembly.GetManifestResourceStream($"{name}.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        var manifest = JsonSerializer.Deserialize<ActivityMetadata>(stream);
        Assert.NotNull(manifest);
        Assert.Equal($"{name}.dll", manifest.AssemblyRelativePath);
        Assert.NotNull(manifest.Activities);
        return manifest.Activities;
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}

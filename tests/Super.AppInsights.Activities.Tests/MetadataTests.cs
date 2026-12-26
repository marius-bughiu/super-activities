using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.ComponentModel;
using System.Net;
using System.Reflection;
using System.Security;
using System.Text.Json;
using System.Xml.Linq;
using Super.Activities;
using Super.Extensions;
using Super.Json.Activities;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class MetadataTests
{
    /// <summary>Every package for UiPath projects. A new one needs a project reference in this test project.</summary>
    internal static readonly string[] ShippingAssemblies = ReadPackages();

    private static string[] ReadPackages()
    {
        using var release = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "release.json")));
        return [.. release.RootElement.GetProperty("packages").EnumerateObject().Select(package => package.Name[2..])
            .Except(["Super.Extensions.Abstractions", "Super.Extensions.Core", "Super.Cli"])];
    }

    [Fact]
    public async Task EveryShippingActivityHasARegistrationAndItsOwnIconAndDesignerHelp()
    {
        var icons = new HashSet<string>();
        foreach (var name in ShippingAssemblies)
        {
            var assembly = Assembly.Load(name);
            var activities = assembly.GetExportedTypes().Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(Activity)));
            var registrations = ActivityMetadata.Read(assembly);
            Assert.Equal(activities.Select(t => t.FullName).Order(), registrations.Select(r => r.FullName).Order());
            foreach (var registration in registrations)
                await Validate(assembly, registration, icons);
        }
    }

    // Super masks a secret only if it knows that the step returns one.
    [Fact]
    public void EveryActivityWithASecretOutputIsKnownToTheMasking()
    {
        var found = ShippingAssemblies.Select(Assembly.Load).SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(Activity)) && type.GetProperties().Any(property =>
                property.PropertyType == typeof(OutArgument<SecureString>) || property.PropertyType == typeof(OutArgument<NetworkCredential>)))
            .Select(type => type.FullName!).ToArray();
        Assert.Contains("Super.Http.Activities.GetOAuthToken", found);
        Assert.Empty(found.Where(type => SecurityActivityMap.Default.SecretKind(type, null) == null));
    }

    [Fact]
    public void EveryActivityOfAPackageThatUsesExtensionsRegistersTheProvider()
    {
        int found = 0;
        foreach (var assembly in ShippingAssemblies.Select(Assembly.Load))
        {
            bool uses = assembly == typeof(SuperExtensions).Assembly ||
                assembly.GetReferencedAssemblies().Any(name => name.Name == "Super.Extensions");
            foreach (var type in assembly.GetExportedTypes().Where(t => t is { IsAbstract: false, IsGenericType: false } &&
                t.IsAssignableTo(typeof(Activity)) && t.GetConstructor(Type.EmptyTypes) != null))
            {
                var activity = (Activity)Activator.CreateInstance(type)!;
                var root = new Sequence { Activities = { activity } };
                // A missing required input is a validation error, and the metadata is still complete.
                _ = System.Activities.Validation.ActivityValidationServices.Validate(root);
                Assert.True(uses == Providers(root).Contains(typeof(ExtensionDispatchTrackingParticipant)), type.FullName);
                if (uses) found++;
            }
        }
        Assert.InRange(found, 20, int.MaxValue);
    }

    // CoreWF has no public view of the extensions that a definition registers.
    private static IEnumerable<Type> Providers(Activity root)
    {
        object?[] results = [null, null];
        typeof(Activity).GetMethod("GetActivityExtensionInformation", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(root, results);
        return results[0] is System.Collections.IDictionary map ? map.Keys.Cast<Type>() : [];
    }

    [Fact]
    public void EveryMessagingActivityKeepsPayloadsAndSecretsOutOfCaptureAndVerboseLogs()
    {
        foreach (var type in ShippingAssemblies.Where(name => name.StartsWith("Super.Messaging.", StringComparison.Ordinal))
            .SelectMany(name => Assembly.Load(name).GetExportedTypes())
            .Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(Activity))))
        {
            var activity = Assert.IsAssignableFrom<Activity>(Activator.CreateInstance(type));
            var title = type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName;
            Assert.Equal("Private: " + title, activity.DisplayName);
            // Super reads this flag, also after a rename.
            Assert.Equal(true, type.GetProperty("Private")?.GetValue(activity));
        }
    }

    [Fact]
    public void ValidateJsonSchemaUsesTheJsonCategoryAndRegisteredDisplayName()
    {
        var type = typeof(ValidateJsonSchema);
        var registration = Assert.Single(ActivityMetadata.Read(type.Assembly), entry => entry.FullName == type.FullName);
        Assert.Equal("JSON", registration.CategoryKey);
        Assert.Equal("Validate JSON Schema", registration.DisplayNameKey);
        Assert.Equal(registration.DisplayNameKey, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
    }

    [Fact]
    public void SuperScopeLoadsDirectXamlChildrenInOrderWithItsRegisteredDisplayName()
    {
        var type = typeof(SuperScope);
        var registration = Assert.Single(ActivityMetadata.Read(type.Assembly), entry => entry.FullName == type.FullName);
        Assert.Equal("Super Scope", registration.DisplayNameKey);
        Assert.Equal(registration.DisplayNameKey, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);

        using var xaml = new StringReader("""
            <super:SuperScope xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions">
              <WriteLine DisplayName="First" Text="One" />
              <WriteLine DisplayName="Second" Text="Two" />
            </super:SuperScope>
            """);
        var scope = Assert.IsType<SuperScope>(ActivityXamlServices.Load(xaml));
        Assert.Equal(registration.DisplayNameKey, scope.DisplayName);
        Assert.Equal(new[] { "First", "Second" }, scope.Activities.Select(child => child.DisplayName));
        Assert.All(scope.Activities, child => Assert.IsType<WriteLine>(child));
    }

    [Fact]
    public async Task TestFixtureRegistrationResolvesAndMatchesItsDesigner()
    {
        var assembly = Assembly.Load("Super.TestFixtures");
        var registrations = ActivityMetadata.Read(assembly);
        Assert.Distinct(registrations.Select(r => r.FullName));
        foreach (var registration in registrations)
            await Validate(assembly, registration, shippingIcons: null);
    }

    [Theory]
    [InlineData("FullName")]
    [InlineData("ViewModelType")]
    [InlineData("IconKey")]
    [InlineData("DescriptionKey")]
    public async Task RejectsMisspelledRegistration(string field)
    {
        var assembly = typeof(TrackEvent).Assembly;
        var entry = Assert.Single(ActivityMetadata.Read(assembly), r => r.FullName == typeof(TrackEvent).FullName);
        var broken = field switch
        {
            "FullName" => entry with { FullName = entry.FullName + "Typo" },
            "ViewModelType" => entry with { ViewModelType = entry.ViewModelType + "Typo" },
            "DescriptionKey" => entry with { DescriptionKey = " " },
            _ => entry with { IconKey = "missing.png" },
        };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Validate(assembly, broken, []));
        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("System.Text")]
    public async Task GenericActivityNeedsADefaultArgumentTypeThatExists(string? type)
    {
        var assembly = typeof(PollUntil<>).Assembly;
        var entry = Assert.Single(ActivityMetadata.Read(assembly), r => r.FullName == typeof(PollUntil<>).FullName);
        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => Validate(assembly, entry with { DefaultArgumentType = type }, []));
        Assert.Contains("DefaultArgumentType", error.Message);
    }

    [Fact]
    public async Task RejectsASecondUseOfTheSameIcon()
    {
        var assembly = typeof(TrackEvent).Assembly;
        var entry = Assert.Single(ActivityMetadata.Read(assembly), r => r.FullName == typeof(TrackEvent).FullName);
        var icons = new HashSet<string>();
        await Validate(assembly, entry, icons);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Validate(assembly, entry, icons));
        Assert.Contains("IconKey", error.Message);
    }

    [Theory]
    [InlineData(typeof(UndocumentedStep), "Input", "An input")]
    [InlineData(typeof(TrackEvent), nameof(TrackEvent.EventName), null)]
    [InlineData(typeof(TrackEvent), nameof(TrackEvent.EventProperties), " ")]
    [InlineData(typeof(Super.Extensions.SuperInitialize), nameof(Activity.DisplayName), " ")]
    public void RejectsMissingPropertyHelp(Type activity, string name, string? tooltip)
    {
        var error = Assert.Throws<InvalidDataException>(() => CheckHelp(activity.GetProperty(name)!, tooltip));
        Assert.Contains(name, error.Message);
    }

    private sealed class UndocumentedStep
    {
        public InArgument<string> Input { get; set; } = new();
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

    private static async Task Validate(Assembly assembly, ActivityMetadata.Entry entry, HashSet<string>? shippingIcons)
    {
        var activity = entry.Close(assembly.GetType(entry.FullName));
        if (activity is not { IsPublic: true, IsAbstract: false } || !activity.IsAssignableTo(typeof(Activity)))
            throw new InvalidDataException($"Invalid FullName '{entry.FullName}' in {assembly.GetName().Name}.");

        var icon = $"{assembly.GetName().Name}.Resources.Icons.{entry.IconKey}";
        using var stream = assembly.GetManifestResourceStream(icon);
        if (stream == null || stream.Length == 0)
            throw new InvalidDataException($"{entry.FullName} has an unresolved IconKey '{entry.IconKey}'.");

        if (shippingIcons != null)
        {
            if (string.IsNullOrWhiteSpace(entry.DescriptionKey) ||
                activity.GetCustomAttribute<DescriptionAttribute>()?.Description != entry.DescriptionKey)
                throw new InvalidDataException($"{entry.FullName} needs matching DescriptionKey and activity description.");
            // Compare artwork across packages, including copies saved under another name.
            var svg = XElement.Load(stream);
            if (svg.Name != XName.Get("svg", "http://www.w3.org/2000/svg") || !svg.HasElements ||
                !shippingIcons.Add(svg.ToString(SaveOptions.DisableFormatting)))
                throw new InvalidDataException($"{entry.FullName} needs its own SVG IconKey.");
        }

        using var model = entry.CreateDesigner(assembly);
        await model.InitializeAsync([]);
        var mapped = new HashSet<string>();
        foreach (var property in model.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.PropertyType.IsAssignableTo(typeof(DesignProperty))) continue;
            var design = Assert.IsAssignableFrom<DesignProperty>(property.GetValue(model));
            if (design.IsNotMapped || design.Widget is TextBlockWidget) continue;
            var name = string.IsNullOrEmpty(design.ActivityPropertyName) ? property.Name : design.ActivityPropertyName;
            var binding = CheckBinding(activity, name, design.PropertyType);
            mapped.Add(name);
            if (shippingIcons != null) CheckHelp(binding, design.Tooltip);
        }
        foreach (var property in activity.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            if (!mapped.Contains(property.Name))
                throw new InvalidDataException($"{entry.FullName}.{property.Name} needs a designer binding.");
        }
    }

    private static void CheckHelp(PropertyInfo property, string? tooltip)
    {
        if (string.IsNullOrWhiteSpace(tooltip))
            throw new InvalidDataException($"{property.DeclaringType}.{property.Name} needs a designer tooltip.");
        // The workflow runtime owns the inherited DisplayName attribute metadata.
        if (property.DeclaringType != typeof(Activity) &&
            string.IsNullOrWhiteSpace(property.GetCustomAttribute<DescriptionAttribute>()?.Description))
            throw new InvalidDataException($"{property.DeclaringType}.{property.Name} needs a description.");
    }

    private static PropertyInfo CheckBinding(Type activity, string name, Type designerType)
    {
        var property = activity.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
        if (property?.PropertyType != designerType)
            throw new InvalidDataException(
                $"{activity.FullName}.{name} has type {property?.PropertyType.ToString() ?? "<missing>"}, " +
                $"designer expects {designerType}.");
        return property;
    }
}

internal sealed record ActivityMetadata(string AssemblyRelativePath, ActivityMetadata.Entry[] Activities)
{
    internal sealed record Entry(string FullName, string IconKey, string ViewModelType, string DescriptionKey,
        string DisplayNameKey, string CategoryKey, string? DefaultArgumentType)
    {
        // A generic activity and its designer share the registered type argument.
        internal Type? Close(Type? type) => type is not { IsGenericTypeDefinition: true } ? type
            : type.MakeGenericType(Type.GetType(DefaultArgumentType ?? "")
                ?? throw new InvalidDataException($"{FullName} needs a valid DefaultArgumentType."));

        internal DesignPropertiesViewModel CreateDesigner(Assembly assembly)
        {
            var type = Close(assembly.GetType(ViewModelType));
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

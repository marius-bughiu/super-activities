using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Activities.XamlIntegration;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PackageDocs;

internal sealed record ActivityCatalog(string AssemblyRelativePath, ActivityCatalog.Entry[] Activities)
{
    internal static Entry[] Read(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        using var stream = assembly.GetManifestResourceStream($"{name}.Resources.ActivitiesMetadata.json")
            ?? throw new InvalidDataException($"Missing ActivitiesMetadata.json in {name}.");
        var metadata = JsonSerializer.Deserialize<ActivityCatalog>(stream);
        if (metadata?.AssemblyRelativePath != $"{name}.dll" || metadata.Activities == null)
            throw new InvalidDataException($"Invalid ActivitiesMetadata.json in {name}.");

        var types = assembly.GetExportedTypes()
            .Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(Activity)))
            .Select(type => type.FullName).Order(StringComparer.Ordinal);
        var entries = metadata.Activities.OrderBy(entry => entry.FullName, StringComparer.Ordinal).ToArray();
        if (!types.SequenceEqual(entries.Select(entry => entry.FullName)) ||
            entries.Select(entry => entry.ShortName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new InvalidDataException($"Every public activity in {name} needs exactly one unique documentation page.");
        foreach (var entry in entries)
        {
            if (PlainName(assembly.GetType(entry.FullName)!) != entry.ShortName || string.IsNullOrWhiteSpace(entry.DisplayNameKey))
                throw new InvalidDataException($"Invalid activity name for {entry.FullName}.");
        }
        return entries;
    }

    // A generic type name ends with its number of type arguments, as in PollUntil`1.
    private static string PlainName(Type type) => type.Name.Split('`')[0];

    internal sealed record Entry(string FullName, string ShortName, string DisplayNameKey, string ViewModelType,
        string? DefaultArgumentType)
    {
        internal async Task<string> Render(Assembly assembly, string usage)
        {
            var declared = assembly.GetType(FullName, throwOnError: true)!;
            var type = Close(declared);
            var designer = Close(assembly.GetType(ViewModelType, throwOnError: true)!);
            var activity = Activator.CreateInstance(type)!;
            using var model = (DesignPropertiesViewModel)Activator.CreateInstance(designer, new DesignServices())!;
            await model.InitializeAsync([]);

            var page = new StringBuilder($"# {DisplayNameKey}\n\n`{declared.Namespace}.{TypeName(declared)}`\n\n## Properties\n\n");
            page.AppendLine("| Studio label | Property | Type | Required | Default |");
            page.AppendLine("| --- | --- | --- | --- | --- |");
            var bindings = new HashSet<string>();
            foreach (var member in designer.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!member.PropertyType.IsAssignableTo(typeof(DesignProperty))) continue;
                var design = (DesignProperty)member.GetValue(model)!;
                if (design.IsNotMapped || design.Widget is TextBlockWidget) continue;
                var name = string.IsNullOrEmpty(design.ActivityPropertyName) ? member.Name : design.ActivityPropertyName;
                var property = type.GetProperty(name);
                if (property?.PropertyType != design.PropertyType || !bindings.Add(name))
                    throw new InvalidDataException($"Invalid designer binding for {FullName}.{name}.");
                var required = design.IsRequired || property.IsDefined(typeof(RequiredArgumentAttribute));
                var label = string.IsNullOrEmpty(design.DisplayName) ? name : design.DisplayName;
                page.AppendLine($"| {label} | `{name}` | `{TypeName(declared.GetProperty(name)!.PropertyType)}` | {(required ? "Yes" : "No")} | `{Default(property.GetValue(activity))}` |");
            }
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (!bindings.Contains(property.Name))
                    throw new InvalidDataException($"No documented designer binding for {FullName}.{property.Name}.");
            }

            // Load the fragment with the same workflow runtime as the library. Never run the activity.
            var example = Regex.Match(usage, @"```xml\r?\n([\s\S]+?)\r?\n```");
            if (!example.Success)
                throw new InvalidDataException($"Expected a minimal XAML example for {FullName}.");
            var sample = ActivityXamlServices.Load(new StringReader(example.Groups[1].Value));
            // A sequence around the activity can declare the variables that it needs.
            if ((sample is Sequence { Activities: [var step] } ? step : sample).GetType() != type)
                throw new InvalidDataException($"Expected {FullName} in the XAML example.");
            // A root activity can receive required arguments from the host. A pasted step cannot.
            var validation = ActivityValidationServices.Validate(new Sequence { Activities = { sample } });
            if (validation.Errors.Count != 0)
                throw new InvalidDataException($"Invalid XAML example for {FullName}. {validation.Errors[0].Message}");
            page.AppendLine();
            page.AppendLine(usage);
            return page.ToString();
        }

        // A generic activity registers the type argument that its page and example start with.
        private Type Close(Type type) => !type.IsGenericTypeDefinition ? type
            : type.MakeGenericType(Type.GetType(DefaultArgumentType ?? "")
                ?? throw new InvalidDataException($"{FullName} needs a valid DefaultArgumentType."));

        private static string TypeName(Type type) => type.IsGenericType
            ? PlainName(type) + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">"
            : type == typeof(string) ? "string" : type.Name;

        private static string Default(object? value) => value switch
        {
            null or Argument { Expression: null } => "unset",
            // Read only literal expressions. Generating docs must never run workflow code.
            InArgument<int> { Expression: Literal<int> number } => number.Value.ToString(CultureInfo.InvariantCulture),
            InArgument<TimeSpan> { Expression: Literal<TimeSpan> duration } => duration.Value.ToString("c", CultureInfo.InvariantCulture),
            InArgument<bool> { Expression: Literal<bool> flag } => flag.Value.ToString(),
            InArgument<string> { Expression: Literal<string> text } => $"\"{text.Value}\"",
            ICollection { Count: 0 } => "empty",
            ActivityDelegate { Handler: Sequence { Activities.Count: 0 } } => "empty",
            Enum or string or IConvertible => Convert.ToString(value, CultureInfo.InvariantCulture)!,
            _ => throw new InvalidDataException($"Unsupported activity property default of type {value.GetType()}.")
        };
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}

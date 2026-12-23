using System.Activities;
using System.Activities.Expressions;
using System.Activities.Validation;
using System.Globalization;

namespace Super.Activities;

/// <summary>Reads the Rules grid and the culture that both validation activities share.</summary>
internal static class RuleGrid
{
    /// <summary>Binds the arguments and each row, and checks the rules whose text is already known in Studio.</summary>
    internal static void Register(CodeActivityMetadata metadata, CodeActivity activity, Dictionary<string, InArgument<string>> rules, bool table)
    {
        // The base class would name each row after its field. A column called Culture would clash with the argument.
        foreach (var property in activity.GetType().GetProperties().Where(property => property.PropertyType.IsSubclassOf(typeof(Argument))))
        {
            Bind(metadata, (Argument?)property.GetValue(activity), new RuntimeArgument(property.Name, property.PropertyType.GetGenericArguments()[0],
                property.PropertyType.IsSubclassOf(typeof(InArgument)) ? ArgumentDirection.In : ArgumentDirection.Out,
                isRequired: property.IsDefined(typeof(RequiredArgumentAttribute), inherit: false)));
        }
        var mistakes = new List<string>();
        if (rules.Count == 0) mistakes.Add("Rules needs at least one row.");
        foreach (var (field, rule) in rules)
        {
            // The text of any other expression is parsed when the activity runs.
            if (rule?.Expression is null or Literal<string>)
                RuleParser.Parse(field, (rule?.Expression as Literal<string>)?.Value, table, mistakes);
            if (rule != null) Bind(metadata, rule, new RuntimeArgument($"Rules[{field}]", typeof(string), ArgumentDirection.In));
        }
        foreach (var mistake in mistakes) metadata.AddValidationError(new ValidationError(mistake, isWarning: false, "Rules"));
    }

    private static void Bind(CodeActivityMetadata metadata, Argument? value, RuntimeArgument argument)
    {
        metadata.Bind(value, argument);
        metadata.AddArgument(argument);
    }

    /// <summary>
    /// Prepares a run before any data is read. Raises one error with every mistake in the settings.
    /// This is a defect in the workflow and never a business exception.
    /// </summary>
    internal static (FieldRules[] Fields, ValueReader Reader) Read(CodeActivityContext context, string activity,
        Dictionary<string, InArgument<string>> rules, InArgument<string>? culture, bool table, Func<string, bool>? exists = null)
    {
        var mistakes = new List<string>();
        var fields = rules.Select(row => RuleParser.Parse(row.Key, row.Value?.Get(context), table, mistakes)).ToArray();
        mistakes.AddRange(fields.Where(field => exists?.Invoke(field.Field) == false).Select(field => NotInScope(field.Field)));
        mistakes.AddRange(fields.Where(field => field.Key is { Length: > 0 }).GroupBy(field => field.Key, StringComparer.OrdinalIgnoreCase)
            .Where(key => key.Count() == 1).Select(key =>
                $"{ValueText.Describe(key.First().Field)}: no other column has the rule unique {ValueText.Describe(key.Key)}."));

        var name = culture?.Get(context)?.Trim();
        var reader = new ValueReader(CultureInfo.InvariantCulture);
        try
        {
            if (!string.IsNullOrEmpty(name)) reader = new(CultureInfo.GetCultureInfo(name, predefinedOnly: true));
        }
        catch (CultureNotFoundException) { mistakes.Add($"Culture: {ValueText.Describe(name)} is not a known name. Use one such as de-DE."); }

        if (mistakes.Count == 0) return (fields, reader);
        throw new ArgumentException($"{activity} has invalid settings." + string.Concat(mistakes.Select(mistake => Environment.NewLine + mistake)));
    }

    // Studio can keep a cleared field as null or as an empty argument. Neither may turn the exception off.
    internal static bool Throws(CodeActivityContext context, InArgument<bool>? throwOnInvalid) =>
        throwOnInvalid?.Expression == null || throwOnInvalid.Get(context);

    internal static string NotInScope(string name) => $"{ValueText.Describe(name)}: no argument or variable in scope has this name.";
}

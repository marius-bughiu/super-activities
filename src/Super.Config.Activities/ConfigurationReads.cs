using System.Activities;
using System.Security;
using Super.Extensions;

namespace Super.Config.Activities;

public sealed partial class GetConfigValue
{
    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var (reader, catalog) = ConfigurationCatalog.Current(context, Configuration?.Get(context));
        string key = Key.Get(context);
        if (!MachineConfiguration.ValidKey(key))
            throw new InvalidOperationException("Provide a valid logical setting name.");
        var declared = catalog.Rules.GetValueOrDefault(key);
        string? type = ValueType?.Get(context);
        string? fallback = DefaultValue?.Get(context);
        try
        {
            var rule = declared ?? new SettingRule(ValueRedaction.Default.IsSensitiveName(key) ? SettingType.Secret : SettingType.String);
            if (!string.IsNullOrWhiteSpace(type))
            {
                var requested = SettingRule.ParseType(type);
                if (requested != rule.Type && (requested == SettingType.Secret || rule.Type == SettingType.Secret))
                    throw new InvalidOperationException($"{key} cannot change secret handling.");
                if (requested != rule.Type) rule = new SettingRule(requested);
            }
            if (rule.Type == SettingType.Secret && fallback != null)
                throw new InvalidOperationException($"{key} cannot use a literal secret default.");

#pragma warning disable SUPEREXP001
            var value = declared == null ? null : reader.Resolve(key);
            string? text = value?.GetValue();
#pragma warning restore SUPEREXP001
            if (Required?.Get(context) == true && !rule.SatisfiesRequired(text))
                throw new InvalidOperationException($"{key} is required.");
            // A selected default has not passed the declaration checks performed at load.
            if (text == null && fallback != null && declared != null && declared.Type != rule.Type)
                _ = declared.ConvertValue(fallback);
            Found?.Set(context, text != null);
            text ??= fallback;
            object? parsed = text == null ? null : rule.ConvertValue(text);
            StringValue?.Set(context, (parsed as string)!);
            IntegerValue?.Set(context, parsed is int number ? number : default);
            DecimalValue?.Set(context, parsed is decimal amount ? amount : default);
            BooleanValue?.Set(context, parsed is true);
            SecretValue?.Set(context, (parsed as SecureString)!);
        }
        catch (FormatException) { throw new InvalidOperationException($"{key} has an invalid type, value or range."); }
    }
}

public sealed partial class ValidateConfiguration
{
    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var (reader, catalog) = ConfigurationCatalog.Current(context, Configuration?.Get(context));
        var errors = new List<string>();
        catalog.Validate(reader, errors, Rules?.Get(context), Schema?.Get(context));
        var queues = RequiredQueues?.Get(context) ?? [];
        for (int i = 0; i < queues.Length; i++)
            if (!catalog.VerifiedQueues.Contains(queues[i]))
                errors.Add($"Required queue {i + 1} could not be verified.");
        IsValid?.Set(context, errors.Count == 0);
        Errors?.Set(context, errors.ToArray());
        if (ThrowOnInvalid?.Get(context) == true) ConfigurationCatalog.ThrowIfInvalid(errors);
    }
}

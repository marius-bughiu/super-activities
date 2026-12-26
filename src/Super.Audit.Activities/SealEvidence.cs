using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Audit.Activities;

/// <summary>Records keyed hashes of the inputs and outputs of a control in the audit trail.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Records keyed hashes of the inputs and outputs of a control in the audit trail. The record never has a value.")]
public sealed class SealEvidence : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Seal Evidence";
    internal const string LabelDescription = "What this evidence shows, such as Invoice total matches the order. At most 200 characters. The record keeps this text, so leave out personal data.";
    internal const string ControlIdDescription = "ID of the control in your own list, such as FIN-012. At most 100 characters.";
    internal const string InputsDescription = "Values that the control checked, at most 25. The record has each name and a keyed hash of its value. Without a redaction policy with the mode hmac it has no hash.";
    internal const string OutputsDescription = "Results of the control, at most 25. The record has each name and a keyed hash of its value. Without a redaction policy with the mode hmac it has no hash.";
    internal const string RequireRecordDescription = "Fail this step if the audit trail is off, does not take the record or has no hash for one of the values. Off by default, so that missing evidence does not stop the job.";
    internal const string SealedDescription = "True when the audit trail accepted a record with a hash for every value. Delivery can still fail.";

    /// <summary>Creates a Seal Evidence activity.</summary>
    public SealEvidence() => DisplayName = DefaultDisplayName;

    /// <summary>What this evidence shows. The record keeps this text.</summary>
    [RequiredArgument]
    [Description(LabelDescription)]
    public InArgument<string> Label { get; set; } = new();

    /// <summary>ID of the control in your own list, such as FIN-012.</summary>
    [Description(ControlIdDescription)]
    public InArgument<string>? ControlId { get; set; }

    /// <summary>Values that the control checked. The record has each name and a keyed hash of its value.</summary>
    [Description(InputsDescription)]
    public Dictionary<string, InArgument> Inputs { get; set => field = value ?? new(); } = new();

    /// <summary>Results of the control. The record has each name and a keyed hash of its value.</summary>
    [Description(OutputsDescription)]
    public Dictionary<string, InArgument> Outputs { get; set => field = value ?? new(); } = new();

    /// <summary>Whether this step fails if the audit trail does not take the evidence.</summary>
    [Description(RequireRecordDescription)]
    public bool RequireRecord { get; set; }

    /// <summary>True when the audit trail accepted a record with a hash for every value.</summary>
    [Description(SealedDescription)]
    public OutArgument<bool>? Sealed { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        void Bind(string name, Argument? value, Type type, ArgumentDirection direction, bool required = false)
        {
            var argument = new RuntimeArgument(name, type, direction, required);
            metadata.Bind(value, argument);
            metadata.AddArgument(argument);
        }

        Bind(nameof(Label), Label, typeof(string), ArgumentDirection.In, required: true);
        Bind(nameof(ControlId), ControlId, typeof(string), ArgumentDirection.In);
        Bind(nameof(Sealed), Sealed, typeof(bool), ArgumentDirection.Out);
        foreach (var (list, rows) in new[] { (nameof(Inputs), Inputs), (nameof(Outputs), Outputs) })
        {
            if (rows.Count > Evidence.MaxValues) metadata.AddValidationError($"'{DisplayName}' accepts at most {Evidence.MaxValues} {list}.");
            foreach (var (key, value) in rows)
            {
                if (!SecurityRecord.ValidName(key))
                    metadata.AddValidationError($"'{key}' in {list} needs a name that starts with a letter and has at most 64 letters, digits, hyphens and underscores.");
                if (value == null) metadata.AddValidationError($"'{key}' in {list} needs a value expression.");
                else Bind($"{list}[{key}]", value, value.ArgumentType, ArgumentDirection.In);
            }
        }
        if (Inputs.Count + Outputs.Count == 0) metadata.AddValidationError($"'{DisplayName}' needs at least one of the Inputs or Outputs.");
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Writes the record.</summary>
    /// <exception cref="InvalidOperationException">The evidence is not complete in the trail and <see cref="RequireRecord"/> is on.</exception>
    protected override void Execute(CodeActivityContext context)
    {
        string label = Evidence.Text(Label.Get(context), nameof(Label), Evidence.MaxLabel);
        string? control = Evidence.Optional(ControlId?.Get(context), "Control ID", Evidence.MaxControl);
        KeyValuePair<string, object?>[] Read(Dictionary<string, InArgument> rows) =>
            [.. rows.Select(row => KeyValuePair.Create(row.Key, (object?)row.Value.Get(context)))];
        bool complete = AuditTrailExtension.Open(context, this, SecurityRecord.EvidenceSealed, label, control)?.Seal(Read(Inputs), Read(Outputs)) == true;
        Sealed?.Set(context, complete);
        if (RequireRecord && !complete)
            throw new InvalidOperationException("The audit trail has no complete record of this evidence. Check Super Initialize, the settings of the audit trail and the key of the redaction policy.");
    }
}

using System.Activities;
using System.ComponentModel;
using System.Security;
using System.Security.Cryptography;
using Super.Extensions;

namespace Super.DataProtection.Activities;

/// <summary>Replaces a value with an encrypted token that Detokenize Value can turn back.</summary>
[DisplayName("Tokenize Value")]
[Description("Replaces a value with an encrypted token that Detokenize Value can turn back.")]
public sealed class TokenizeValue : CodeActivity, ISuppressArgumentCapture
{
    internal const string ValueDescription = "Value to replace. Equal values give equal tokens under the same key, key ID and context.";
    internal const string KeyIdDescription = "Public name of the key, up to 32 letters, digits, underscores or hyphens. " +
        "The token contains it, so you can tell later which key it needs. Defaults to k1.";
    internal const string ContextDescription = "Where the value belongs, such as crm.customer.email. Detokenize Value needs the same text. " +
        "The token does not contain it.";
    internal const string TokenDescription = "Token that starts with sdt1. and has only letters, digits, dots, underscores and hyphens.";

    /// <summary>Creates a Tokenize Value activity.</summary>
    public TokenizeValue() => DisplayName = "Tokenize Value";

    /// <summary>Value to replace. Equal values give equal tokens under the same key, key ID and context.</summary>
    [RequiredArgument, Description(ValueDescription)]
    public InArgument<string> Value { get; set; } = new();

    /// <summary>Base64 text of 32 random bytes, for example the password of a Credential asset.</summary>
    [RequiredArgument, Description(DataKey.Description)]
    public InArgument<SecureString> Key { get; set; } = new();

    /// <summary>Public name of the key, up to 32 letters, digits, underscores or hyphens. Defaults to k1.</summary>
    [Description(KeyIdDescription)]
    public InArgument<string>? KeyId { get; set; } = new();

    /// <summary>Where the value belongs, such as crm.customer.email. Detokenize Value needs the same text.</summary>
    [Description(ContextDescription)]
    public InArgument<string>? Context { get; set; } = new();

    /// <summary>Token that starts with sdt1. and has only letters, digits, dots, underscores and hyphens.</summary>
    [Description(TokenDescription)]
    public OutArgument<string>? Token { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var value = Value.Get(context) ?? throw new ArgumentNullException(nameof(Value));
        var key = DataKey.Read(Key.Get(context));
        try { Token?.Set(context, ValueToken.Create(key, KeyId?.Get(context), Context?.Get(context), value)); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

using System.Activities;
using System.ComponentModel;
using System.Security;
using System.Security.Cryptography;
using Super.Extensions;

namespace Super.DataProtection.Activities;

/// <summary>Restores the value behind a token from Tokenize Value.</summary>
[DisplayName("Detokenize Value")]
[Description("Restores the value behind a token from Tokenize Value.")]
public sealed class DetokenizeValue : CodeActivity, ISuppressArgumentCapture
{
    internal const string TokenDescription = "Unchanged token from Tokenize Value, without other text.";
    internal const string ContextDescription = "The same text that Tokenize Value received. Leave blank if it had none.";
    internal const string ValueDescription = "The original value. A wrong key, a wrong context or a changed token raises an error instead.";

    /// <summary>Creates a Detokenize Value activity.</summary>
    public DetokenizeValue() => DisplayName = "Detokenize Value";

    /// <summary>Unchanged token from Tokenize Value, without other text.</summary>
    [RequiredArgument, Description(TokenDescription)]
    public InArgument<string> Token { get; set; } = new();

    /// <summary>Base64 text of 32 random bytes, for example the password of a Credential asset.</summary>
    [RequiredArgument, Description(DataKey.Description)]
    public InArgument<SecureString> Key { get; set; } = new();

    /// <summary>The same text that Tokenize Value received. Leave blank if it had none.</summary>
    [Description(ContextDescription)]
    public InArgument<string>? Context { get; set; } = new();

    /// <summary>The original value. A wrong key, a wrong context or a changed token raises an error instead.</summary>
    [Description(ValueDescription)]
    public OutArgument<string>? Value { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var token = Token.Get(context) ?? throw new ArgumentNullException(nameof(Token));
        var key = DataKey.Read(Key.Get(context));
        try { Value?.Set(context, ValueToken.Read(key, Context?.Get(context), token)); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

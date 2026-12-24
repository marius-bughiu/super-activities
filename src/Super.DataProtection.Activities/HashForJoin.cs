using System.Activities;
using System.ComponentModel;
using System.Security;
using System.Security.Cryptography;
using Super.Extensions;
using Super.Shared;

namespace Super.DataProtection.Activities;

/// <summary>Creates the same keyed hash as Super's telemetry redaction, so records can be joined without the value.</summary>
[DisplayName("Hash for Join")]
[Description("Creates the same keyed hash as Super's telemetry redaction, so records can be joined without the value.")]
public sealed class HashForJoin : CodeActivity, ISuppressArgumentCapture
{
    internal const string ValueDescription = "Value to hash. Spaces, letter case and accents count, so write it the same way everywhere.";
    internal const string KeyDescription = "Base64 text of 32 random bytes, for example the password of a Credential asset. " +
        "To join with telemetry, use the credential of the redaction policy.";
    internal const string HashDescription = "Text such as [hmac:...] with 64 hexadecimal digits. It cannot be turned back into the value.";

    /// <summary>Creates a Hash for Join activity.</summary>
    public HashForJoin() => DisplayName = "Hash for Join";

    /// <summary>Value to hash. Spaces, letter case and accents count, so write it the same way everywhere.</summary>
    [RequiredArgument, Description(ValueDescription)]
    public InArgument<string> Value { get; set; } = new();

    /// <summary>Base64 text of 32 random bytes. To join with telemetry, use the credential of the redaction policy.</summary>
    [RequiredArgument, Description(KeyDescription)]
    public InArgument<SecureString> Key { get; set; } = new();

    /// <summary>Text such as [hmac:...] with 64 hexadecimal digits. It cannot be turned back into the value.</summary>
    [Description(HashDescription)]
    public OutArgument<string>? Hash { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var value = Value.Get(context) ?? throw new ArgumentNullException(nameof(Value));
        var key = DataKey.Read(Key.Get(context));
        try { Hash?.Set(context, Pseudonym.Create(key, value)); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

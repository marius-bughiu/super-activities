using System.Activities;
using System.Security;

namespace Super.DataProtection.Activities.Tests;

internal static class Make
{
    /// <summary>A public test key. Never use it for data.</summary>
    internal static readonly string Key = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
    internal static readonly string OtherKey = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)(255 - i)).ToArray());

    internal static SecureString Secret(string text)
    {
        var secret = new SecureString();
        foreach (char c in text) secret.AppendChar(c);
        secret.MakeReadOnly();
        return secret;
    }

    internal static InArgument<SecureString> KeyInput(string? text = null) => new(_ => Secret(text ?? Key));

    internal static IDictionary<string, object> Run(Activity activity) => WorkflowInvoker.Invoke(activity, TimeSpan.FromSeconds(15));

    internal static string Tokenize(string value, string? context = null, string? key = null, string? keyId = null) =>
        (string)Run(new TokenizeValue { Value = value, Key = KeyInput(key), Context = context!, KeyId = keyId! })["Token"];

    internal static string Detokenize(string token, string? context = null, string? key = null) =>
        (string)Run(new DetokenizeValue { Token = token, Key = KeyInput(key), Context = context! })["Value"];

    internal static string Hash(string value, string? key = null) =>
        (string)Run(new HashForJoin { Value = value, Key = KeyInput(key) })["Hash"];
}

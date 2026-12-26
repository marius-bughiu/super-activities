namespace Super.Http.Activities;

// Messages of both types are fixed text. They never contain a key, a token, a body or the message of a provider.

/// <summary>The settings of the step are wrong or a key is not available. This is always an error.</summary>
internal sealed class SignatureSettingsException(string message) : InvalidOperationException(message);

/// <summary>The token or the request is not valid. The author decides whether this is an error.</summary>
internal sealed class SignatureRejectedException(string message) : InvalidOperationException(message);

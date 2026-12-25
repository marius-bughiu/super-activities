namespace UiPath.Core;

// The host defines this type in an assembly that the package does not reference.
internal sealed class BusinessRuleException(string message) : Exception(message);

#if !NET8_0_OR_GREATER
namespace System.Diagnostics.CodeAnalysis;

// Recognized by the C# compiler by full name. Keep the shim private to this assembly.
[AttributeUsage(AttributeTargets.All, Inherited = false)]
internal sealed class ExperimentalAttribute(string diagnosticId) : Attribute
{
    public string DiagnosticId { get; } = diagnosticId;
}
#endif

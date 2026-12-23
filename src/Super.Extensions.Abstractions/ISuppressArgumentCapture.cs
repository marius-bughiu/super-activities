namespace Super.Extensions;

/// <summary>
/// Mark a workflow activity whose inputs it handles privately. Super withholds captured arguments
/// and fault messages on this activity and all its child expressions, even with output capture enabled.
/// </summary>
public interface ISuppressArgumentCapture { }

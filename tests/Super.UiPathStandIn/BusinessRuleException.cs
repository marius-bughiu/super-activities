namespace UiPath.Core;

// Has the name, assembly name and public constructors of the type in UiPath.System.Activities.
// Tests can catch it by type, as REFramework does, without installing that package.
public class BusinessRuleException : Exception
{
    public BusinessRuleException() { }
    public BusinessRuleException(string message) : base(message) { }
    public BusinessRuleException(string message, Exception innerException) : base(message, innerException) { }
}

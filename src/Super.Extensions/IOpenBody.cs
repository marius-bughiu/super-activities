using System.Activities;

namespace Super.Extensions;

// Implemented by companion packages next to ISuppressArgumentCapture. That marker alone would also hide the
// steps of the project inside a scope. A project still hides them with a private name or flag of the scope.
internal interface IOpenBody
{
    /// <summary>Whether this direct child is the body, which follows the capture rules of the project.</summary>
    bool IsBody(Activity child);
}

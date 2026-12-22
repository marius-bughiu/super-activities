using System.Activities;

namespace Super.TestFixtures;

/// <summary>Idle until the host resumes the bookmark. The optional observer belongs to each host.</summary>
public sealed class WaitForSignal : NativeActivity
{
    public const string BookmarkName = "continue";

    protected override bool CanInduceIdle => true;

    protected override void Execute(NativeActivityContext context)
    {
        context.GetExtension<Action<ActivityContext>>()?.Invoke(context);
        context.CreateBookmark(BookmarkName, OnContinue);
    }

    private void OnContinue(NativeActivityContext context, Bookmark bookmark, object value)
    {
        context.GetExtension<Action<ActivityContext>>()?.Invoke(context);
    }
}

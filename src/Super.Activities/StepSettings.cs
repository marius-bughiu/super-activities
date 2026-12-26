using System.Activities;
using System.Globalization;

namespace Super.Activities;

/// <summary>Reads settings that several activities share.</summary>
internal static class StepSettings
{
    /// <summary>The culture with this name, or null for an empty or unknown one. An unknown name is a mistake.</summary>
    internal static CultureInfo? Culture(CodeActivityContext context, InArgument<string>? culture, out string? mistake)
    {
        mistake = null;
        var name = culture?.Get(context)?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        // This overload ignores the regional settings of the Windows user.
        try { return CultureInfo.GetCultureInfo(name, predefinedOnly: true); }
        catch (CultureNotFoundException) { mistake = $"Culture: {ValueText.Describe(name)} is not a known name. Use one such as de-DE."; }
        return null;
    }

    // Studio can keep a cleared field as null or as an empty argument. Neither may turn a protection off.
    internal static bool IsOn(CodeActivityContext context, InArgument<bool>? onByDefault) =>
        onByDefault?.Expression == null || onByDefault.Get(context);
}

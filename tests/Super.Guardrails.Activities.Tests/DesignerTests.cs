using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Super.Guardrails.Activities.ViewModels;
using Xunit;

namespace Super.Guardrails.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public Task ScreeningBindsAnOptionalClassifierAndThreeTypedOutputs() =>
        Verify<ScreenPromptInjectionViewModel>(new ScreenPromptInjection
        {
            Text = new InArgument<string>(new Variable<string>("ticket")),
            Classifier = new InArgument<IPromptClassifier>(new Variable<IPromptClassifier>("localClassifier")),
            Flagged = new OutArgument<bool>(new Variable<bool>("needsReview")),
            Score = new OutArgument<double>(new Variable<double>("risk")),
            MatchedRules = new OutArgument<string[]>(new Variable<string[]>("signals"))
        }, "Screen Prompt Injection", ("Text", "Text", true), ("Classifier", "Classifier", false),
            ("Flagged", "Flagged", true), ("Score", "Score", false), ("MatchedRules", "Matched rules", false));

    [Fact]
    public Task WrappingBindsTheOriginalTextAndThePromptFragment() =>
        Verify<WrapUntrustedTextViewModel>(new WrapUntrustedText
        {
            Text = new InArgument<string>(new Variable<string>("ticket")),
            WrappedText = new OutArgument<string>(new Variable<string>("fragment"))
        }, "Wrap Untrusted Text", ("Text", "Text", true), ("WrappedText", "Wrapped text", true));

    [Fact]
    public Task OutputPolicyBindsTheDecisionAndViolationIds() =>
        Verify<CheckOutputPolicyViewModel>(new CheckOutputPolicy
        {
            Text = new InArgument<string>(new Variable<string>("reply")),
            Allowed = new OutArgument<bool>(new Variable<bool>("canSend")),
            Violations = new OutArgument<string[]>(new Variable<string[]>("reasons"))
        }, "Check Output Policy", ("Text", "Text", true), ("Allowed", "Allowed", true),
            ("Violations", "Violations", false));

    [Fact]
    public Task SanitizingBindsMarkupAndPlainTextSeparately() =>
        Verify<SanitizeMarkupViewModel>(new SanitizeMarkup
        {
            Text = new InArgument<string>(new Variable<string>("markup")),
            PlainText = new OutArgument<string>(new Variable<string>("preview"))
        }, "Sanitize Markup", ("Text", "Text", true), ("PlainText", "Plain text", true));

    private static async Task Verify<TModel>(Activity activity, string title,
        params (string Name, string Label, bool Principal)[] fields) where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Guardrails.Activities.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            e => e.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Guardrails", entry.GetProperty("CategoryKey").GetString());
        Assert.Equal(type.Name, entry.GetProperty("ShortName").GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey").GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var values = fields.Select(field => new DisplayPropertyValue
        {
            Name = field.Name,
            Value = type.GetProperty(field.Name)!.GetValue(activity),
            IsVisible = true
        });
        await model.InitializeAsync([.. values]);
        var controls = await model.GetBrowsablePropertiesAsync();
        foreach (var (name, label, principal) in fields)
        {
            var property = type.GetProperty(name)!;
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(name)!.GetValue(model));
            var control = Assert.Single(controls, p => p.Name == name);
            Assert.Equal(property.PropertyType, design.PropertyType);
            Assert.Equal(label, control.DisplayName);
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(name == "Text", control.IsRequired);
            Assert.Equal(principal, control.IsPrincipal);
            Assert.Same(property.GetValue(activity), control.Value);
            if (name is "Text" or "Classifier") Assert.True(control.SupportsExpressions);
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}

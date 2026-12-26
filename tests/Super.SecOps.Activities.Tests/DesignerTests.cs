using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Super.SecOps.Activities.ViewModels;
using Xunit;

namespace Super.SecOps.Activities.Tests;

public sealed class DesignerTests
{
    private const string File = "SuffixListPath";

    [Fact]
    public async Task ExtractIocs() => await Verify<ExtractIocsViewModel>(new ExtractIocs { Text = "x", Table = Output<DataTable>() }, "Extract IOCs",
        ["Text", "ExcludeNonPublic", "IncludeUncertain", "IncludeDuplicates", File, "Indicators", "Table"], required: ["Text"], principal: ["Text", "Indicators"]);

    [Fact]
    public async Task DefangIndicators() => await Verify<DefangIndicatorsViewModel>(new DefangIndicators { Text = "x" }, "Defang Indicators",
        ["Text", "IncludeUncertain", File, "Result"], required: ["Text"], principal: ["Text", "Result"]);

    [Fact]
    public async Task RefangIndicators() => await Verify<RefangIndicatorsViewModel>(new RefangIndicators { Text = "x" }, "Refang Indicators",
        ["Text", File, "Result"], required: ["Text"], principal: ["Text", "Result"]);

    [Fact]
    public async Task NormalizeUrl() => await Verify<NormalizeUrlViewModel>(new NormalizeUrl { Url = "x", Host = Output<string>() }, "Normalize URL",
        ["Url", "RemoveFragment", File, "IsValid", "NormalizedUrl", "Host", "RegistrableDomain"], required: ["Url"], principal: ["Url", "NormalizedUrl"]);

    [Fact]
    public async Task ClassifyIndicator() => await Verify<ClassifyIndicatorViewModel>(new ClassifyIndicator { Value = "x" }, "Classify Indicator",
        ["Value", File, "IsIndicator", "Indicator"], required: ["Value"], principal: ["Value", "Indicator"]);

    [Fact]
    public async Task MatchIndicators() => await Verify<MatchIndicatorsViewModel>(new MatchIndicators { Matches = Output<IndicatorMatch[]>() }, "Match Indicators",
        ["Indicators", "List", "Column", "IncludeSubdomains", "Matches", "Unmatched", "Unrecognized"], required: ["Indicators", "List"],
        principal: ["Indicators", "List", "Matches"]);

    [Fact]
    public async Task BuildStixBundleOffersTheTlpLabels()
    {
        var model = await Verify<BuildStixBundleViewModel>(new BuildStixBundle { Tlp = TlpLevel.Amber }, "Build STIX Bundle",
            ["Indicators", "Tlp", "CreatedBy", "ValidFrom", "ValidUntil", "Bundle"], required: ["Indicators"], principal: ["Indicators", "Tlp", "Bundle"]);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Tlp.Widget.Type);
        Assert.Equal(["None", "TLP:CLEAR", "TLP:GREEN", "TLP:AMBER", "TLP:AMBER+STRICT", "TLP:RED"], model.Tlp.DataSource.Items.Select(item => item.Label));
        model.Tlp.Value = TlpLevel.Red;
        Assert.Contains("Tlp", (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task ParseStixBundle() => await Verify<ParseStixBundleViewModel>(new ParseStixBundle { Bundle = "{}" }, "Parse STIX Bundle",
        ["Bundle", "Indicators", "Patterns", "Relationships", "Tlp", "SkippedIds"], required: ["Bundle"], principal: ["Bundle", "Indicators"]);

    [Fact]
    public async Task GetServerCertificate() => await Verify<GetServerCertificateViewModel>(new GetServerCertificate { Host = "shop.example" }, "Get Server Certificate",
        ["Host", "Port", "ServerName", "Timeout", "Certificate", "IsValid", "Problems"], required: ["Host"], principal: ["Host", "Certificate", "IsValid"]);

    [Fact]
    public async Task GetCertificatesFromStoreOffersBothLocations()
    {
        var model = await Verify<GetCertificatesFromStoreViewModel>(new GetCertificatesFromStore { Location = StoreLocation.CurrentUser }, "Get Certificates From Store",
            ["Location", "Store", "Certificates"], required: [], principal: ["Location", "Store", "Certificates"]);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Location.Widget.Type);
        Assert.Equal(["Local machine", "Current user"], model.Location.DataSource.Items.Select(item => item.Label));
    }

    [Fact]
    public async Task CheckCertificateExpiry() => await Verify<CheckCertificateExpiryViewModel>(new CheckCertificateExpiry { Table = Output<DataTable>() }, "Check Certificate Expiry",
        ["Certificates", "WarningDays", "Expiring", "Table"], required: ["Certificates"], principal: ["Certificates", "WarningDays", "Expiring"]);

    private static OutArgument<T> Output<T>() => new(new Variable<T>("output"));

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.SecOps.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Security Operations", entry.GetProperty("CategoryKey").GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey").GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType").GetString()!, throwOnError: true)!;
        var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var fields = type.GetProperties().Where(property => property.DeclaringType!.Assembly == type.Assembly).ToList();
        Assert.Equal(order.Order(), fields.Select(field => field.Name).Order());
        await model.InitializeAsync([.. fields.Select(field => new DisplayPropertyValue
        {
            Name = field.Name,
            Value = field.GetValue(activity),
            IsVisible = true
        })]);
        var controls = (await model.GetBrowsablePropertiesAsync()).Where(control => order.Contains(control.Name)).ToList();
        Assert.Equal(order, controls.OrderBy(control => control.OrderIndex).Select(control => control.Name));
        Assert.Equal(required.Order(), controls.Where(control => control.IsRequired).Select(control => control.Name).Order());
        Assert.Equal(principal.Order(), controls.Where(control => control.IsPrincipal).Select(control => control.Name).Order());
        foreach (var field in fields)
        {
            var control = controls.Single(one => one.Name == field.Name);
            Assert.Equal(field.PropertyType, Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(field.Name)!.GetValue(model)).PropertyType);
            Assert.Equal(field.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(field.GetValue(activity), control.Value);
            Assert.Equal(control.IsRequired, field.IsDefined(typeof(RequiredArgumentAttribute)));
        }
        return model;
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}

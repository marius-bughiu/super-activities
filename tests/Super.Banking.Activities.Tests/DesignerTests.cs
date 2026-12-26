using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using System.Text.Json;
using Super.Banking.Activities.ViewModels;
using Xunit;

namespace Super.Banking.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public async Task ReadBankStatement() => await Verify<ReadBankStatementViewModel>(new ReadBankStatement { FilePath = "x", Transactions = Output<DataTable>() }, "Read Bank Statement",
        ["FilePath", "Encoding", "DefaultCurrency", "Statements", "Transactions", "Details", "Balances", "Format"], required: ["FilePath"], principal: ["FilePath", "Transactions"]);

    [Fact]
    public async Task CreatePaymentFileOffersTheVersions()
    {
        string[] required = ["FilePath", "Payments", "MessageId", "DebtorName", "DebtorIban", "ExecutionDate"];
        var model = await Verify<CreatePaymentFileViewModel>(new CreatePaymentFile { FilePath = "x", Version = PainVersion.V03 }, "Create Payment File",
            ["FilePath", "Payments", "MessageId", "DebtorName", "DebtorIban", "DebtorBic", "DebtorTown", "DebtorCountry", "ExecutionDate", "ExpectedCount", "ExpectedTotal",
            "SingleBooking", "SchemaFile", "Version", "Count", "Total"], required, principal: required);
        Assert.Equal(ViewModelWidgetType.Dropdown, model.Version.Widget.Type);
        Assert.Equal(["V09", "V03"], model.Version.DataSource.Items.Select(item => item.Label));
        model.Version.Value = PainVersion.V09;
        Assert.Contains("Version", (await model.AcceptChangesAsync()).ChangedPropertyNames);
    }

    [Fact]
    public async Task ReadPaymentStatusReport() => await Verify<ReadPaymentStatusReportViewModel>(new ReadPaymentStatusReport { FilePath = "x" }, "Read Payment Status Report",
        ["FilePath", "OriginalMessageId", "GroupStatus", "HasRejections", "Statuses"], required: ["FilePath"], principal: ["FilePath", "HasRejections", "Statuses"]);

    private static OutArgument<T> Output<T>() => new(new Variable<T>("output"));

    private static async Task<TModel> Verify<TModel>(Activity activity, string title, string[] order, string[] required, string[] principal)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Banking.Activities.Resources.ActivitiesMetadata.json")!;
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities").EnumerateArray(),
            one => one.GetProperty("FullName").GetString() == type.FullName);
        Assert.Equal("Banking", entry.GetProperty("CategoryKey").GetString());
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

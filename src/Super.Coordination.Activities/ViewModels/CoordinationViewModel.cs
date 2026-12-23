using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for the server, wait and lease settings that take part in every lock.</summary>
public abstract class CoordinationViewModel : DesignPropertiesViewModel
{
    private protected CoordinationViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CoordinationActivity.Provider"/>
    public DesignProperty<CoordinationProvider> Provider { get; set; } = new();
    /// <inheritdoc cref="CoordinationActivity.ConnectionString"/>
    public DesignInArgument<SecureString> ConnectionString { get; set; } = new();
    /// <inheritdoc cref="CoordinationActivity.WaitTimeout"/>
    public DesignInArgument<TimeSpan> WaitTimeout { get; set; } = new();
    /// <inheritdoc cref="CoordinationActivity.LeaseDuration"/>
    public DesignInArgument<TimeSpan> LeaseDuration { get; set; } = new();

    /// <summary>Configures the shared settings below those of the activity.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigureServer(DisplayName, Provider, ConnectionString);
        Configure(WaitTimeout, 12, "Wait timeout", CoordinationActivity.WaitTimeoutDescription);
        Configure(LeaseDuration, 13, "Lease duration", CoordinationActivity.LeaseDurationDescription);
    }

    internal static void ConfigureServer(DesignProperty name, DesignProperty<CoordinationProvider> provider,
        DesignInArgument<SecureString> connection)
    {
        name.DisplayName = "Display name";
        name.Tooltip = "Name of this activity in the workflow, the job log and its errors.";
        Configure(provider, 10, "Provider", CoordinationActivity.ProviderDescription);
        provider.IsPrincipal = true;
        Choose(provider, static value => value switch
        {
            CoordinationProvider.SqlServer => "SQL Server",
            CoordinationProvider.PostgreSql => "PostgreSQL",
            CoordinationProvider.AzureBlob => "Azure Blob",
            _ => value.ToString()
        });
        Configure(connection, 11, "Connection string", CoordinationActivity.ConnectionStringDescription);
        connection.IsPrincipal = true;
        connection.IsRequired = true;
    }

    private protected static void ConfigureResource(DesignInArgument<string> resource)
    {
        Configure(resource, 1, "Resource", CoordinationActivity.ResourceDescription);
        resource.IsPrincipal = true;
        resource.IsRequired = true;
    }

    internal static void Choose<T>(DesignProperty<T> property, Func<T, string> label) where T : struct, Enum
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(label)
            .WithData(Enum.GetValues<T>()));
    }

    internal static void Configure(DesignProperty property, int order, string label, string description)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
    }
}

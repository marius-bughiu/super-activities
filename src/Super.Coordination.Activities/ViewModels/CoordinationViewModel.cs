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
        ConfigureServer(name, provider, connection, CoordinationActivity.ProviderDescription,
            CoordinationActivity.ConnectionStringDescription, Enum.GetValues<CoordinationProvider>());
        connection.IsRequired = true;
    }

    /// <summary>For activities that do not support every provider and work without a server too.</summary>
    internal static void ConfigureState(DesignProperty name, DesignProperty<StateSharing> sharedBy,
        DesignProperty<CoordinationProvider> provider, DesignInArgument<SecureString> connection)
    {
        Configure(sharedBy, 9, "Shared by", SharedState.SharedByDescription);
        sharedBy.IsPrincipal = true;
        Choose(sharedBy, static value => value == StateSharing.ThisJob ? "This job" : "All jobs");
        ConfigureServer(name, provider, connection, SharedState.ProviderDescription, SharedState.ConnectionStringDescription,
            CoordinationProvider.SqlServer, CoordinationProvider.PostgreSql, CoordinationProvider.Redis);
    }

    private static void ConfigureServer(DesignProperty name, DesignProperty<CoordinationProvider> provider,
        DesignInArgument<SecureString> connection, string providerDescription, string connectionDescription,
        params CoordinationProvider[] supported)
    {
        name.DisplayName = "Display name";
        name.Tooltip = "Name of this activity in the workflow, the job log and its errors.";
        Configure(provider, 10, "Provider", providerDescription);
        provider.IsPrincipal = true;
        Choose(provider, static value => value switch
        {
            CoordinationProvider.SqlServer => "SQL Server",
            CoordinationProvider.PostgreSql => "PostgreSQL",
            CoordinationProvider.AzureBlob => "Azure Blob",
            _ => value.ToString()
        }, supported);
        Configure(connection, 11, "Connection string", connectionDescription);
        connection.IsPrincipal = true;
    }

    internal static void ConfigureResource(DesignInArgument<string> resource, string description = CoordinationActivity.ResourceDescription)
    {
        Configure(resource, 1, "Resource", description);
        resource.IsPrincipal = true;
        resource.IsRequired = true;
    }

    internal static void Choose<T>(DesignProperty<T> property, Func<T, string> label, params T[] choices) where T : struct, Enum
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(label)
            .WithData(choices.Length > 0 ? choices : Enum.GetValues<T>()));
    }

    internal static void Configure(DesignProperty property, int order, string label, string description)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
    }
}

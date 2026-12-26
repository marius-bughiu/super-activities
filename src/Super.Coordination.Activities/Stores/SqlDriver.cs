using System.Data.Common;
using System.Reflection;
using System.Runtime.Loader;
using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>
/// Finds a database driver among the packages of the running project. The one for SQL Server brings about 30
/// more packages, so this package does not add drivers to every project. See docs/coordination-stores.md.
/// </summary>
internal static class SqlDriver
{
    // The part of the SQL Server driver that Windows uses for the network. It is in a package of its own.
    private const string Network = "Microsoft.Data.SqlClient.SNI", NetworkFile = Network + ".dll";
    internal const string NetworkPackage = Network + ".runtime";

    internal static DbProviderFactory LoadSqlServer(string package = "Microsoft.Data.SqlClient")
    {
        var factory = Load("SQL Server", package, "SqlClientFactory", "version 6.1, or 5.2 if the project targets .NET 6");
        // The driver looks for this part once, and a failure lasts until the process ends. So this comes before the first connection.
        NativePackage.Attach(factory.GetType().Assembly, NetworkPackage, static name => name is Network or NetworkFile ? NetworkFile : null);
        return factory;
    }

    internal static DbProviderFactory LoadPostgreSql(string package = "Npgsql") => Load("PostgreSQL",
        package, "NpgsqlFactory", "version 8.0");

    private static DbProviderFactory Load(string server, string package, string factory, string versions)
    {
        Assembly driver;
        try
        {
            driver = AssemblyLoadContext.GetLoadContext(typeof(SqlDriver).Assembly)!
                .LoadFromAssemblyName(new AssemblyName(package));
        }
        catch (Exception)
        {
            throw new CoordinationStoreException($"{server} needs the {package} package. Add {versions} to this project.");
        }
        // NuGet accepts a driver that is too new for the project and resolves an assembly without code.
        return driver.GetType($"{package}.{factory}")?.GetField("Instance")?.GetValue(null) as DbProviderFactory
            ?? throw new CoordinationStoreException($"The installed {package} does not support the .NET " +
                $"version of this project. Use {versions}.");
    }
}

using System.Data.Common;
using System.Reflection;
using System.Runtime.Loader;

namespace Super.Coordination.Activities;

/// <summary>
/// Finds the SQL Server driver among the packages of the running project. The driver brings about 30 more
/// packages, so this package does not add it to every project. See docs/coordination-stores.md.
/// </summary>
internal static class SqlDriver
{
    internal static DbProviderFactory Load(string name = "Microsoft.Data.SqlClient")
    {
        Assembly driver;
        try
        {
            driver = AssemblyLoadContext.GetLoadContext(typeof(SqlDriver).Assembly)!
                .LoadFromAssemblyName(new AssemblyName(name));
        }
        catch (Exception)
        {
            throw new CoordinationStoreException("SQL Server needs the Microsoft.Data.SqlClient package. " +
                "Add version 6.1 to this project, or 5.2 if the project targets .NET 6.");
        }
        // NuGet accepts a driver that is too new for the project and resolves an assembly without code.
        return driver.GetType(name + ".SqlClientFactory")?.GetField("Instance")?.GetValue(null) as DbProviderFactory
            ?? throw new CoordinationStoreException("The installed Microsoft.Data.SqlClient does not support the .NET " +
                "version of this project. Use version 6.1, or 5.2 if the project targets .NET 6.");
    }
}

namespace Super.Coordination.Activities;

/// <summary>Server that decides which job holds a resource.</summary>
public enum CoordinationProvider
{
    /// <summary>
    /// Application locks in one SQL Server database. The project supplies the Microsoft.Data.SqlClient package.
    /// </summary>
    SqlServer,

    /// <summary>Leases in one Redis or Valkey primary, version 5 or later.</summary>
    Redis,

    /// <summary>Leases on empty blobs in one Azure Storage container. The connection string is its SAS URL.</summary>
    AzureBlob
}

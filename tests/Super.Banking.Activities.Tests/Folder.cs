using System.Data;
using Xunit;

namespace Super.Banking.Activities.Tests;

/// <summary>Temporary folder of one test.</summary>
public abstract class Folder : IDisposable
{
    internal const string Iban = "DE97999999990000012345", OtherIban = "FR9299999999990000000001999", SwissIban = "CH4699999000000000123";

    private readonly string _path = Directory.CreateTempSubdirectory("super-banking-").FullName;

    internal string At(string name) => Path.Combine(_path, name);

    internal string[] Names => [.. Directory.GetFileSystemEntries(_path).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    internal string Save(string text)
    {
        var path = At("file.txt");
        File.WriteAllText(path, text);
        return path;
    }

    internal StatementTables Statement(string text, string? currency = null) => ReadBankStatement.Read(Save(text), null, currency, default).Tables;

    /// <summary>The message of the error, after a check that it has no account number and no name of the file.</summary>
    internal string Error(string text, string? currency = null)
    {
        var error = Assert.Throws<InvalidDataException>(() => Statement(text, currency));
        foreach (var secret in new[] { Iban, "0000012345", "Example", "SECRET" }) Assert.DoesNotContain(secret, error.ToString());
        return error.Message;
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        Directory.Delete(_path, recursive: true);
    }
}

internal static class Rows
{
    internal static object?[] Values(this DataTable table, int row, params string[] columns) =>
        [.. columns.Select(column => table.Rows[row][column] is DBNull ? null : table.Rows[row][column])];
}

using System.Security.Cryptography;
using System.Text;
using Super.Extensions;

namespace Super.Governance.Activities;

/// <summary>
/// The totals of one process on this machine and account, in one file for each UTC day. Jobs of the same process add
/// to it. docs/ai-usage.md explains why the total is approximate.
/// </summary>
internal sealed class ProcessUsage(string directory, RunContext run)
{
    private const int KeepDays = 7;
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);
    // The file name must not show the name of a process or a customer.
    private readonly Guid _id = new(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
        run.OrganizationId, run.TenantName, run.FolderName, run.ProcessName)))[..16]);

    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuperActivities", "AiUsage");

    /// <summary>Add to the total of the day and return it. Without anything to add this only reads.</summary>
    /// <param name="damaged">The last line cannot be read, for example after a power failure. The line before it counts.</param>
    /// <exception cref="InvalidDataException">The file has no line that can be read, so nobody knows the total. Nothing was added.</exception>
    /// <exception cref="Exception">The folder or the file cannot be used. Nothing was added.</exception>
    internal AiTotals Add(AiTotals added, DateTime utcNow, out bool damaged)
    {
        AiTotals total = new();
        bool broken = false;
        PrivateFiles.AiUsage.Update(directory, utcNow.Date, _id, KeepDays, Patience, lines =>
        {
            AiTotals? last = null;
            broken = false;
            foreach (string line in lines)
            {
                if ((last = AiTotals.Read(line)) != null) break;
                broken = true;
            }
            if (last == null && broken) throw new InvalidDataException("No total can be read.");
            total = last ?? new();
            if (added.IsEmpty) return null;
            total.Add(added);
            return total.Write();
        });
        damaged = broken;
        return total;
    }
}

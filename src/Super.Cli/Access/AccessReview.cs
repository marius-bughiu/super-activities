using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Super.Cli.Access;

/// <summary>One access of one account, and whether the events show that it was used. The names are ready for a report.</summary>
/// <param name="Id">Stays the same in every report, so that a governance tool can follow it.</param>
internal sealed record Entitlement(string Id, string Account, string? AccountType, string Folder, string Type, string? Name, string Status, Usage? Used)
{
    internal const string InUse = "used", Possible = "possibly-used", Unused = "unused", NoEvents = "account-not-observed";

    internal bool IsFinding => Status is Unused or NoEvents;
}

/// <summary>
/// Compares the grants with the events. An access counts as unused only if no event can stand for it. An event that
/// leaves the account, the folder or the asset open makes each access that it can mean possibly used.
/// </summary>
internal sealed class AccessReview
{
    internal const int MaxEntitlements = 1_000_000;

    internal List<Entitlement> Entitlements { get; } = [];
    /// <summary>People and groups without an event. The report is about robot accounts.</summary>
    internal int SkippedAccounts { get; private set; }
    /// <summary>Names in the events that the grants do not have. Most of them need an entry in the mapping. They are not cleaned.</summary>
    internal SortedSet<string> UnknownAccounts { get; } = new(StringComparer.Ordinal);
    internal SortedSet<string> UnknownFolders { get; } = new(StringComparer.Ordinal);

    // The folders that a name can mean, by full path and by last part.
    private readonly Dictionary<string, HashSet<string>> _paths = new(StringComparer.OrdinalIgnoreCase), _labels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Activity> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Activity _anonymous = new();

    // A place that an event names. FromStep is false if the step can have worked in another folder than the job.
    private readonly record struct Place(HashSet<string> Folders, bool FromStep, bool AnyKind, Usage Usage)
    {
        // True for this folder, null for another one and false if the event leaves it open.
        internal bool? In(string path) => Folders.Count == 0 ? false : Folders.Contains(path) ? Folders.Count == 1 : null;

        // A read from a folder that the event does not name can also belong to any other folder.
        // One that does not say what kind of asset it means is never certain.
        internal bool? Reads(string path) => In(path) is { } certain ? certain && !AnyKind : FromStep ? null : false;
    }

    // What one account did, ready for lookups.
    private sealed class Activity
    {
        /// <summary>The folder of the step, if the event has one, and the folder of the job.</summary>
        internal List<(Place? Step, Place Job)> Work { get; } = [];
        /// <summary>By kind and name, because a credential and a text can have the same name.</summary>
        internal Dictionary<string, List<Place>> Assets { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<(string Kind, Place Place)> Unnamed { get; } = [];
    }

    internal AccessReview(UsageLog log, Grants grants, int limit = MaxEntitlements)
    {
        var text = log.Text;
        var folders = grants.Folders.Select(folder => (Folder: folder, folder.Path, Members: Members(folder)))
            .OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
        foreach (var (_, path, _) in folders)
        {
            _paths[path] = new(StringComparer.OrdinalIgnoreCase) { path };
            string label = path[(path.LastIndexOf('/') + 1)..];
            if (!_labels.TryGetValue(label, out var same)) _labels.Add(label, same = new(StringComparer.OrdinalIgnoreCase));
            same.Add(path);
        }
        foreach (var (key, usage) in log.Targets) Index(key, usage);

        // An event has only the name of its account, so it cannot tell a robot from a group with the same name.
        var shared = folders.SelectMany(entry => entry.Members).GroupBy(account => account.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(Category).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long entries = 0;
        foreach (var (folder, _, members) in folders)
            foreach (var account in members)
            {
                entries += Math.Max(1, account.Roles.Count);
                foreach (var _ in Assets(folder, account))
                    if (++entries > limit) break;
                if (entries > limit)
                    throw new InvalidDataException(FormattableString.Invariant($"The grants hold more than {limit} entries. Split the file by folder."));
            }

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, path, members) in folders)
            foreach (var account in members)
            {
                string name = account.Name;
                known.Add(name);
                if (!account.IsRobot && !_accounts.ContainsKey(name))
                {
                    skipped.Add(name);
                    continue;
                }
                bool exact = !shared.Contains(name);
                _accounts.TryGetValue(name, out var own);
                // Reads that can belong to this folder also need a role in it.
                var reads = new HashSet<Usage>();
                foreach (var asset in Assets(folder, account))
                {
                    string[] kinds = Kinds(asset);
                    Add(kinds[0], asset.Name, activity => kinds.SelectMany(kind =>
                            (activity.Assets.TryGetValue(Identity(kind, asset.Name), out var named) ? named : [])
                            .Select(place => (place.Reads(path) is { } sure ? sure && kind == kinds[0] : (bool?)null, place.Usage)))
                        // Evidence of any kind is listed under each of them.
                        .Distinct().Concat(Unnamed(activity, kinds)), reads);
                }
                // The missing entries of a list could be the target of every read that leaves its folder open.
                if (folder.Unread.Any(list => list is not (Grants.AccountList or Grants.TypeList)))
                    foreach (var activity in own == null ? [_anonymous] : new[] { own, _anonymous })
                        reads.UnionWith(activity.Assets.Values.SelectMany(places => places).Concat(activity.Unnamed.Select(read => read.Place))
                            .Where(place => place.Reads(path) != null).Select(place => place.Usage));
                foreach (string? role in account.Roles.Cast<string?>().DefaultIfEmpty())
                    Add("folder-role", role, activity => activity.Work.Select(work => (Either(work.Step?.In(path), work.Job.In(path)), work.Job.Usage)));

                IEnumerable<(bool?, Usage)> Unnamed(Activity activity, string[] kinds) => activity.Unnamed
                    .Where(read => (read.Place.AnyKind || kinds.Contains(read.Kind)) && read.Place.Reads(path) != null).Select(read => ((bool?)false, read.Place.Usage));

                // An asset adds its evidence to found. A role without any other evidence uses what the assets found.
                void Add(string type, string? item, Func<Activity, IEnumerable<(bool? Certain, Usage Usage)>> evidence, HashSet<Usage>? found = null)
                {
                    var (certain, possible) = (new Usage(), new Usage());
                    if (own != null)
                        foreach (var (sure, usage) in evidence(own)) Take(sure, usage, exact);
                    // Events without an account could belong to this one.
                    foreach (var (sure, usage) in evidence(_anonymous)) Take(sure, usage, false);
                    if (found == null && certain.Count + possible.Count == 0)
                        foreach (var usage in reads) possible.Add(usage);
                    Entitlements.Add(new($"{type}:{Key(path)}:{Key(item)}", text.Clean(name), account.Type == null ? null : text.Clean(account.Type), text.Clean(path), type,
                        item == null ? null : text.Clean(item),
                        certain.Count > 0 ? Entitlement.InUse : possible.Count > 0 ? Entitlement.Possible
                            // Records of runs show that the account worked, but not what it used.
                            : log.ActiveAccounts.Contains(name) ? Entitlement.Unused : Entitlement.NoEvents,
                        certain.Count > 0 ? certain : possible.Count > 0 ? possible : null));

                    // Several names can look the same after they are withheld or cut. The start of the hash tells them apart.
                    string? Key(string? whole) => whole == null || text.Clean(whole) is var clean && clean == whole ? whole
                        : $"{clean}#{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(whole)).AsSpan(0, 8))}";

                    void Take(bool? sure, Usage usage, bool clear)
                    {
                        if (sure == null) return;
                        (sure == true && clear ? certain : possible).Add(usage);
                        found?.Add(usage);
                    }
                }
            }
        SkippedAccounts = skipped.Count;
        UnknownAccounts.UnionWith(_accounts.Keys.Where(name => !known.Contains(name)));
        Entitlements.Sort(static (a, b) =>
        {
            int order = string.CompareOrdinal(a.Account, b.Account);
            if (order == 0) order = string.CompareOrdinal(a.Folder, b.Folder);
            if (order == 0) order = string.CompareOrdinal(a.Type, b.Type);
            if (order == 0) order = string.CompareOrdinal(a.Name, b.Name);
            return order != 0 ? order : string.CompareOrdinal(a.AccountType, b.AccountType);
        });
    }

    /// <summary>One entry for each account, with the roles of all its entries. An export can have a row for each role.</summary>
    private static GrantedAccount[] Members(GrantedFolder folder) => folder.Accounts
        .GroupBy(account => (account.Name.ToUpperInvariant(), Category(account).ToUpperInvariant()))
        .Select(group => new GrantedAccount(group.First().Name, group.SelectMany(account => account.Roles).Distinct(StringComparer.Ordinal).ToArray(),
            group.Select(account => account.Type).FirstOrDefault(type => type != null)))
        .ToArray();

    private static string Category(GrantedAccount account) => account.IsRobot ? "Robot" : account.Type!;

    private static IEnumerable<GrantedAsset> Assets(GrantedFolder folder, GrantedAccount account) => folder.Assets
        .Where(asset => asset.Accounts == null || asset.Accounts.Contains(account.Name, StringComparer.OrdinalIgnoreCase))
        .OrderByDescending(asset => Kinds(asset).Length).DistinctBy(asset => (Kinds(asset)[0], asset.Name.ToUpperInvariant()));

    // An asset without a known type can be of each kind. The report lists it as the first one.
    private static string[] Kinds(GrantedAsset asset) => asset.Type?.ToUpperInvariant() switch
    {
        "CREDENTIAL" => ["credential"],
        "SECRET" => ["secret"],
        "TEXT" or "BOOL" or "INTEGER" => ["asset"],
        _ => AnyKind
    };

    private static readonly string[] AnyKind = ["asset", "credential", "secret"];

    private static string Identity(string kind, string name) => kind + ":" + name;

    // An event can show both folders. A certain one wins, then one that it leaves open.
    private static bool? Either(bool? step, bool? job) => step == true || job == true ? true : step ?? job;

    private void Index(UsageKey key, Usage usage)
    {
        var activity = _anonymous;
        if (key.Account != null && !_accounts.TryGetValue(key.Account, out activity)) _accounts.Add(key.Account, activity = new());
        if (key.Kind == "folder")
        {
            // The name of the job folder can be a short one, so both stay, even if they have the same text.
            activity.Work.Add((key.FromStep ? Locate(key.Target, true) : null, Locate(key.Folder, false)));
            return;
        }
        string kind = key.Kind.Split('.')[0];
        if (kind is not ("asset" or "credential" or "secret") || key.Kind == TargetReader.WindowsCredential) return;
        var place = Locate(key.Folder, key.FromStep);
        if (key.Target == null) activity.Unnamed.Add((kind, place));
        else
            foreach (string possible in key.AnyKind ? AnyKind : [kind])
            {
                string id = Identity(possible, key.Target);
                if (!activity.Assets.TryGetValue(id, out var reads)) activity.Assets.Add(id, reads = []);
                reads.Add(place);
            }

        Place Locate(string? folder, bool fromStep)
        {
            HashSet<string>? folders = null;
            if (folder != null && !Find(folder, fromStep, out folders)) UnknownFolders.Add(folder);
            return new(folders ?? [], fromStep, key.AnyKind, usage);
        }
    }

    // The path of a step is exact. One that starts with / or . depends on the folder of the job, so it stays open.
    // https://docs.uipath.com/activities/other/latest/workflow/get-robot-asset
    // Super Initialize takes any text for the folder of the job. A name without a slash can be a short one.
    private bool Find(string name, bool fromStep, [NotNullWhen(true)] out HashSet<string>? folders) =>
        !fromStep && !name.Contains('/') ? _labels.TryGetValue(name, out folders) : _paths.TryGetValue(fromStep ? name : name.Trim('/'), out folders);
}

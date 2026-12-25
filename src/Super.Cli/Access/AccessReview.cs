using System.Diagnostics.CodeAnalysis;

namespace Super.Cli.Access;

/// <summary>One access of one account, and whether the events show that it was used.</summary>
internal sealed record Entitlement(string Account, string? AccountType, string Folder, string Type, string? Name, string Status, Usage? Used)
{
    internal const string InUse = "used", Possible = "possibly-used", Unused = "unused", NoEvents = "account-not-observed";

    internal bool IsFinding => Status is Unused or NoEvents;
    /// <summary>Stays the same in every report, so that a governance tool can follow it.</summary>
    internal string Id => $"{Type}:{Folder}:{Name}";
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
    /// <summary>Names in the events that the grants do not have. Most of them need an entry in the mapping.</summary>
    internal SortedSet<string> UnknownAccounts { get; } = new(StringComparer.Ordinal);
    internal SortedSet<string> UnknownFolders { get; } = new(StringComparer.Ordinal);

    // The folders that a name can mean, by full path and by last part.
    private readonly Dictionary<string, HashSet<string>> _paths = new(StringComparer.OrdinalIgnoreCase), _labels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Activity> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Activity _anonymous = new();

    // A place that an event names. FromStep is false if the step can have worked in another folder than the job.
    private readonly record struct Place(HashSet<string> Folders, bool FromStep, Usage Usage)
    {
        // True for this folder, null for another one and false if the event leaves it open.
        internal bool? In(string path) => Folders.Count == 0 ? false : Folders.Contains(path) ? Folders.Count == 1 : null;

        // A read from a folder that the event does not name can also belong to any other folder.
        internal bool? Reads(string path) => In(path) ?? (FromStep ? null : false);
    }

    // What one account did, ready for lookups.
    private sealed class Activity
    {
        internal List<Place> Work { get; } = [];
        internal Dictionary<string, List<Place>> Assets { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<(string Kind, Place Place)> Unnamed { get; } = [];
    }

    internal AccessReview(UsageLog log, Grants grants, int limit = MaxEntitlements)
    {
        var text = new SafeText();
        var folders = grants.Folders.Select(folder => (Folder: folder, Path: text.Clean(folder.Path), Members: Members(folder)))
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
                string name = text.Clean(account.Name);
                known.Add(name);
                if (!account.IsRobot && !_accounts.ContainsKey(name))
                {
                    skipped.Add(name);
                    continue;
                }
                // Two different names can both be withheld.
                bool exact = name != SafeText.Withheld && path != SafeText.Withheld && !shared.Contains(account.Name);
                _accounts.TryGetValue(name, out var own);
                // Reads that can belong to this folder also need a role in it.
                var reads = new HashSet<Usage>();
                foreach (var asset in Assets(folder, account))
                {
                    string kind = Kind(asset), id = text.Clean(asset.Name);
                    Add(kind, id, activity => (id != SafeText.Withheld && activity.Assets.TryGetValue(id, out var named) ? named : [])
                        .Select(place => (place.Reads(path), place.Usage))
                        .Concat(Unnamed(activity, kind)), reads);
                }
                // The missing entries of a list could be the target of every read that leaves its folder open.
                if (folder.Unread.Any(list => list is not (Grants.AccountList or Grants.TypeList)))
                    foreach (var activity in own == null ? [_anonymous] : new[] { own, _anonymous })
                        reads.UnionWith(activity.Assets.Values.SelectMany(places => places).Concat(activity.Unnamed.Select(read => read.Place))
                            .Where(place => place.Reads(path) != null).Select(place => place.Usage));
                foreach (string? role in account.Roles.Cast<string?>().DefaultIfEmpty())
                    Add("folder-role", role == null ? null : text.Clean(role), activity => activity.Work.Select(place => (place.In(path), place.Usage)));

                IEnumerable<(bool?, Usage)> Unnamed(Activity activity, string kind) => activity.Unnamed
                    .Where(read => read.Kind == kind && read.Place.Reads(path) != null).Select(read => ((bool?)false, read.Place.Usage));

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
                    Entitlements.Add(new(name, account.Type == null ? null : text.Clean(account.Type), path, type, item,
                        certain.Count > 0 ? Entitlement.InUse : possible.Count > 0 ? Entitlement.Possible
                            // Records of runs show that the account worked, but not what it used.
                            : log.ActiveAccounts.Contains(name) ? Entitlement.Unused : Entitlement.NoEvents,
                        certain.Count > 0 ? certain : possible.Count > 0 ? possible : null));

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
        .DistinctBy(asset => (Kind(asset), asset.Name.ToUpperInvariant()));

    private static string Kind(GrantedAsset asset) => asset.Type switch { "Credential" => "credential", "Secret" => "secret", _ => "asset" };

    private void Index(UsageKey key, Usage usage)
    {
        var activity = _anonymous;
        if (key.Account != null && !_accounts.TryGetValue(key.Account, out activity)) _accounts.Add(key.Account, activity = new());
        HashSet<string> folders = [];
        if (key.Folder != null && !Find(key.Folder, key.FromStep, out folders!))
        {
            UnknownFolders.Add(key.Folder);
            folders = [];
        }
        var place = new Place(folders, key.FromStep, usage);
        if (key.Kind == "folder") activity.Work.Add(place);
        else if (key.Kind is "asset" or "credential" or "secret" && key.Target != SafeText.Withheld)
        {
            if (!activity.Assets.TryGetValue(key.Target!, out var reads)) activity.Assets.Add(key.Target!, reads = []);
            reads.Add(place);
        }
        else if (key.Kind is "asset" or "credential" or "secret" or "asset.read" or "credential.read" or "secret.read")
            activity.Unnamed.Add((key.Kind.Split('.')[0], place));
    }

    // The path of a step is exact. One that starts with / or . depends on the folder of the job, so it stays open.
    // https://docs.uipath.com/activities/other/latest/workflow/get-robot-asset
    // Super Initialize takes any text for the folder of the job. A name without a slash can be a short one.
    private bool Find(string name, bool fromStep, [NotNullWhen(true)] out HashSet<string>? folders) =>
        !fromStep && !name.Contains('/') ? _labels.TryGetValue(name, out folders) : _paths.TryGetValue(fromStep ? name : name.Trim('/'), out folders);
}

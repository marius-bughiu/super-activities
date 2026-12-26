using System.Activities;
using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

/// <summary>
/// Filters argument and property values for telemetry. Ordinary strings and exception messages can still
/// contain sensitive data. Argument capture and Track Event share these rules.
/// <list type="bullet">
/// <item>A <see cref="SecureString"/>, credentials (<see cref="ICredentials"/>,
/// such as <see cref="NetworkCredential"/>), a certificate, a <see cref="Stream"/>, a delegate or a <c>byte[]</c>
/// becomes <c>[redacted:&lt;type&gt;]</c>, also inside other objects and Newtonsoft JSON, and whatever type a
/// member is declared as.</item>
/// <item>A name that contains one of <see cref="SensitiveNames"/> (case
/// ignored) is dropped as an argument or property. Inside JSON, JSON text held in a string included, such a
/// name's value becomes <c>[redacted]</c>, and so does the value of a <c>{Key, Value}</c> or
/// <c>{Name, Value}</c> pair whose key is such a name.</item>
/// <item>Records, anonymous types and key/value pairs, whose own string form prints every member, are written
/// as JSON under these rules. A tuple's items have no names at run time, so only their types are written.</item>
/// <item>A <see cref="DataTable"/>, <see cref="DataRow"/> or <see cref="DataSet"/> is reduced to its shape (row
/// count and columns), an exception to its type and message, and dates use ISO 8601.</item>
/// <item>A value that should be JSON but can't be read or written as JSON becomes
/// <c>[unformattable:&lt;type&gt;]</c>, and so does text shaped like JSON that can't be read and contains a
/// sensitive name.</item>
/// <item>A value longer than <see cref="MaxLength"/> is cut there and marked <c>...[truncated, N chars]</c>.</item>
/// </list>
/// </summary>
public sealed partial class ValueRedaction
{
    /// <summary>The default for <see cref="MaxLength"/>.</summary>
    public const int DefaultMaxLength = 1024;

    /// <summary>Written instead of a value whose name marks it as secret, inside JSON.</summary>
    public const string RedactedValue = "[redacted]";

    /// <summary>How deep JSON text held in strings inside JSON is read. Deeper text is withheld.</summary>
    private const int MaxNestedJson = 4;

    /// <summary>The System.Text.Json depth limit, also applied before copying live nodes.</summary>
    private const int MaxJsonDepth = 64;

    /// <summary>Each JSON object level can be two Newtonsoft token levels (an object and its property).</summary>
    private const int MaxTokenDepth = 2 * MaxJsonDepth;

    private const int MaxSchemaEntries = 64;
    private const int MaxSchemaNameLength = 128;

    /// <summary>How deep an object graph is written; a deeper object is written as its type.</summary>
    private const int MaxObjectDepth = 32;

    /// <summary>How many values of one object graph are written; the rest are left out and marked.</summary>
    private const int MaxObjectValues = 10_000;

    /// <summary>The longest JSON text inspected, independent of the configured output length.</summary>
    private const int MaxJsonTextLength = 1_000_000;

    /// <summary>Written instead of the values of an object graph past <see cref="MaxObjectValues"/>.</summary>
    private const string TruncatedValue = "[truncated]";

    /// <summary>
    /// Writes JSON as it reads: telemetry isn't HTML, so non-ASCII text and <c>&amp;&lt;&gt;'+</c> stay as they are
    /// instead of becoming <c>\uXXXX</c> escapes.
    /// </summary>
    private static readonly JsonSerializerOptions TextOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Reads JSON as people write it: a trailing comma or a comment doesn't make it unreadable.</summary>
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        MaxDepth = MaxJsonDepth,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly ConditionalWeakTable<IActivitiesSettingsReader, ValueRedaction> _forSettings = new();
    private static readonly ConcurrentDictionary<Type, TokenMembers> _tokenMembers = new();
    private static readonly ConcurrentDictionary<Type, (string Name, PropertyInfo Property)[]> _properties = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> _groupKeys = new();
    private static readonly ConcurrentDictionary<Type, bool> _genericDictionaries = new();
    private static readonly ConcurrentDictionary<Type, (PropertyInfo Key, PropertyInfo Value)> _pairMembers = new();
    private static readonly char[] LineBreaks = { '\n', '\r' };

    /// <summary>Name fragments that always mark a value as secret.</summary>
    public static IReadOnlyList<string> DefaultSensitiveNames { get; } = Array.AsReadOnly(Super.Shared.SensitiveNames.Default);

    /// <summary>The default rules, with no names or types added.</summary>
    public static ValueRedaction Default { get; } = new() { Totals = null };

    private enum Kind
    {
        Other,
        Sensitive,
        DataTable,
        DataRow,
        DataSet,
        Exception,
        JToken,

        /// <summary>Records, anonymous types and key/value pairs: their own string form prints every member.</summary>
        Members,

        /// <summary>Tuples: their items have no names at run time to check.</summary>
        Tuple,

        /// <summary>
        /// Objects whose getters block, wait, read input or run code (a pending Task's Result, a Lazy's Value,
        /// StreamReader.EndOfStream, a query): written as their type only.
        /// </summary>
        Opaque,
    }

    private readonly string[] _names;
    private readonly HashSet<string> _typeNames;
    private readonly ConcurrentDictionary<Type, Kind> _kinds = new();

    /// <param name="sensitiveNames">Name fragments to treat as secret in addition to <see cref="DefaultSensitiveNames"/>.</param>
    /// <param name="sensitiveTypeNames">
    /// Full type names to redact in addition to the built-in ones. A value is redacted when its type, a base type
    /// or an interface it implements has one of these names; a generic type also matches by its definition's name
    /// (<c>Ns.Envelope`1</c>).
    /// </param>
    /// <param name="maxLength">The longest string written before it is cut; values below 1 mean the default.</param>
    public ValueRedaction(
        IEnumerable<string>? sensitiveNames = null,
        IEnumerable<string>? sensitiveTypeNames = null,
        int maxLength = DefaultMaxLength)
    {
        _names = DefaultSensitiveNames
            .Concat(Clean(sensitiveNames))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _typeNames = new HashSet<string>(Clean(sensitiveTypeNames), StringComparer.Ordinal);
        MaxLength = maxLength > 0 ? maxLength : DefaultMaxLength;
    }

    /// <summary>
    /// The configured policy, sensitive names and types and longest value for this reader.
    /// Missing policies use built-in masking. Invalid policies block delivery.
    /// </summary>
    public static ValueRedaction FromSettings(IActivitiesSettingsReader? settings)
        => settings is null ? Default : _forSettings.GetValue(settings, static reader => ForReader(reader));

    /// <summary>
    /// The rules of the run an activity belongs to: under a Robot, from that run's project settings (none means
    /// the defaults, never another run's); self-hosted, from the host dispatcher. Use it in
    /// an activity that sends values, as Track Event does.
    /// </summary>
    public static ValueRedaction ForRun(ActivityContext context)
    {
        IActivitiesSettingsReader? settings;
        try
        {
            // A late compatibility attachment is absent from GetExtension.
            if (context.GetExtension<IExecutorRuntime>() == null &&
                SuperExtensions.TryDispatcherFor(context) is { } dispatcher)
                return dispatcher.Policy.Redaction;
            settings = SuperExtensions.SettingsForRun(context);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // A failed reader must never select another workflow's settings.
            return SuperExtensions.TryDispatcherFor(context)?.Policy.Redaction ?? Default;
        }
        return FromSettings(settings);
    }

    /// <summary>Name fragments that mark a value as secret, the defaults first.</summary>
    public IReadOnlyList<string> SensitiveNames => _names;

    /// <summary>The longest string written before it is cut and marked.</summary>
    public int MaxLength { get; }

    /// <summary>Whether a name, or any text, contains one of <see cref="SensitiveNames"/>, case ignored.</summary>
    public bool IsSensitiveName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var fragment in _names)
        {
            if (name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether values of this type are never written, only marked <c>[redacted:&lt;type&gt;]</c>.</summary>
    public bool IsSensitiveType(Type type) => KindOf(type) == Kind.Sensitive;

    /// <summary>The marker written instead of a value of a sensitive type.</summary>
    public static string Marker(Type type) => $"[redacted:{type.Name}]";

    /// <summary>
    /// A captured argument value as a safe string. Never reads the properties of an object it doesn't know: such
    /// an object is written with its own <see cref="object.ToString"/>, as before. Use <see cref="Serialize"/> for
    /// values a workflow chose to send.
    /// </summary>
    public string Format(object? value) => Write(value, serializeObjects: false);

    /// <summary>
    /// A value a workflow chose to send, such as a Track Event property, as a safe string. Objects it doesn't know
    /// are written as JSON (their public properties), with sensitive types and names redacted at any depth, each
    /// value judged by its runtime type; one that can't be written is written as <c>[unformattable:&lt;type&gt;]</c>.
    /// </summary>
    public string Serialize(object? value) => Write(value, serializeObjects: true);

    /// <summary>Serialize inside an activity, routing any warning to that activity's executor.</summary>
    public string SerializeForRun(ActivityContext context, object? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Write(value, serializeObjects: true, context);
    }

    /// <summary>
    /// Writes named values that are sent side by side, such as an activity's arguments or Track Event's properties,
    /// under the rules for an object's members, and returns the ones that may be sent:
    /// <list type="bullet">
    /// <item>A name that is sensitive, or could hide what it names (a <c>\u</c> escape, one of Super's markers, or
    /// JSON that redacting changes), is left out with its value.</item>
    /// <item>When the names include a <c>Key</c> or <c>Name</c> label and a <c>Value</c>, as an Add To Dictionary
    /// activity's arguments do, each <c>Value</c> becomes <c>[redacted]</c> when a label names a secret or can't be
    /// read, as in a <c>{Key, Value}</c> object. Only a label that is text, an enum or a plain value is read to judge
    /// it; any other withholds the <c>Value</c> unread.</item>
    /// <item>Every other value is written by <paramref name="write"/>: <see cref="Format"/> or
    /// <see cref="Serialize"/>.</item>
    /// </list>
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> WriteProperties(
        IEnumerable<KeyValuePair<string, object?>> values, Func<object?, string> write)
    {
        if (write == Format) return Properties(values, value => TryWrite(value));
        if (write == Serialize) return SerializeProperties(values);
        return Properties(values, value => Redact(write(value)));
    }

    /// <summary>
    /// Serialize explicit properties, omitting unlisted names and values rejected by the policy.
    /// Supply the calling activity's context to route serialization warnings to its Robot.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> SerializeProperties(
        IEnumerable<KeyValuePair<string, object?>> values, ActivityContext? context = null)
        => Properties(values, value => TryWrite(value, serializeObjects: true, context));

    private IReadOnlyList<KeyValuePair<string, string>> Properties(
        IEnumerable<KeyValuePair<string, object?>> values, Func<object?, string?> write)
    {
        var entries = values as IReadOnlyList<KeyValuePair<string, object?>> ?? values.ToList();

        // A label is judged by its own value alone, which can't change when read again (text, an enum, a number); any
        // other label withholds the Value unread, so judging never reads more of a label than writing it does.
        bool withhold = PairWithholdsValue(entries);

        var result = new List<KeyValuePair<string, string>>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Key is null || ExcludeName(entry.Key))
            {
                continue;
            }
            if ((AllowListOnly || Rules.Properties.Count > 0) && !Rules.Properties.Contains(entry.Key))
            {
                Count("allow-list");
                continue;
            }
            bool hide = withhold && IsValueName(entry.Key);
            if (hide) Count("pair");
            string? text = hide ? RedactedValue : write(entry.Value);
            if (text != null) result.Add(new KeyValuePair<string, string>(entry.Key, text));
        }
        return result;
    }

    internal bool ExcludeName(string name)
    {
        using var time = new SearchTime(this);
        if (!NameMayHideSecret(name)) return Redact(name) != name;
        Count("name");
        return true;
    }

    /// <summary>Whether a name sent on its own (a property's) could be or hide a sensitive name.</summary>
    private bool NameMayHideSecret(string name)
    {
        try
        {
            return MayHideSecret(name)
                || (LooksLikeJson(name) && !string.Equals(RedactJsonText(name, strictFor: null, nesting: 0), name, StringComparison.Ordinal));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return true; // a name that can't be checked is left out
        }
    }

    /// <summary>
    /// Whether named values sent side by side form a pair whose <c>Value</c> must be withheld: there is a
    /// <c>Value</c>, and a <c>Key</c> or <c>Name</c> label names a secret or can't be read. A label is judged even
    /// when its own name is sensitive and it is left out (every <c>Key</c> is).
    /// </summary>
    internal bool PairWithholdsValue(IEnumerable<KeyValuePair<string, object?>> entries)
    {
        // Labels are judged only when there is a Value to withhold, and only plain ones are read (LabelValueHides).
        var list = entries as IReadOnlyCollection<KeyValuePair<string, object?>> ?? entries.ToList();
        if (!list.Any(entry => entry.Key is not null && IsValueName(entry.Key)))
        {
            return false;
        }
        return list.Any(entry => entry.Key is not null && entry.Value is not null && IsLabelName(entry.Key) && LabelValueHides(entry.Value));
    }

    /// <summary>
    /// Whether a named value's label names a secret or can't be read. Only text, an enum or a plain value is read to
    /// judge it. Any other label (an object, a sequence) hides unread: reading it could run its getters, block, or use up
    /// a sequence the workflow reads once, and a label that isn't sent (every <c>Key</c>) would be read for nothing.
    /// </summary>
    private bool LabelValueHides(object label)
    {
        if (label is not (string or Enum) && !IsPlainValue(label.GetType()))
        {
            return true;
        }
        using var time = new SearchTime(this);
        try
        {
            return LabelHides(ToNode(label, 0, NewWalk()));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return true;
        }
    }

    private string Write(object? value, bool serializeObjects, ActivityContext? context = null)
        => TryWrite(value, serializeObjects, context) ?? RedactedValue;

    internal string? TryWrite(object? value, bool serializeObjects = false, ActivityContext? context = null)
    {
        using var time = new SearchTime(this);
        string text;
        try
        {
            text = Render(value, serializeObjects, context);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // A value's own ToString, or reading a table's shape, can throw. Nothing about the value is written.
            text = value is null ? string.Empty : Unformattable(value.GetType());
        }
        // Inspect the entire value. Truncation can turn a valid card or a
        // recognizable credential into a fragment that no detector can verify.
        if (RedactPlain(text) is not { } safe) return null;
        if (value is DataTable or DataRow or DataSet) return LimitSchema(safe);
        string limited = Limit(safe);
        return ReferenceEquals(safe, limited) ? safe : PreparedResult(limited);
    }

    private string Render(object? value, bool serializeObjects, ActivityContext? context = null)
    {
        if (value is null)
        {
            return string.Empty;
        }

        var type = value.GetType();
        var kind = KindOf(type);
        if (kind == Kind.Sensitive)
        {
            Count("type");
            return Marker(type); // a configured type can be any type, string included
        }
        if (value is string s)
        {
            return RenderText(s);
        }

        switch (kind)
        {
            case Kind.DataTable:
                var table = (DataTable)value;
                return Columns($"DataTable(rows: {table.Rows.Count}; columns: ", table);
            case Kind.DataRow:
                return Columns("DataRow(columns: ", ((DataRow)value).Table);
            case Kind.DataSet:
                return Tables((DataSet)value);
            case Kind.Exception:
                // Structured arguments can hide an exception several levels
                // deep. Snapshot causes have their own message policy.
                if (RuntimeScope.Dispatcher?.ProtectingRecords == true) return RedactedValue;
                // Its message as any text, checked before the type goes in front: it can hold a response body.
                string message = RenderText(((Exception)value).Message ?? string.Empty);
                if (!AlreadyPrepared(message)) return $"{type.FullName}: {message}";
                // Joining a type prefix to already filtered JSON creates a fresh
                // string. Check the prefix separately and preserve the message.
                string prefix = RedactPlain(type.FullName ?? type.Name) ?? RedactedValue;
                return PreparedResult($"{prefix}: {message}");
            case Kind.JToken:
                return RenderJToken(value, type);
            case Kind.Members:
                return SerializeObject(value, type, context);
            case Kind.Tuple:
                // A tuple with an item that names a secret can't say what it labels: its marker, so a pair's value
                // or a dictionary key's value is withheld with it.
                return TupleMayHideName((ITuple)value)
                    ? Marker(type)
                    : $"{GenericName(type)}({string.Join(", ", type.GetGenericArguments().Select(a => a.Name))})";
            case Kind.Opaque:
                return Unformattable(type);
        }

        switch (value)
        {
            case DateTime dateTime:
                return dateTime.ToString("o", CultureInfo.InvariantCulture);
            case DateTimeOffset dateTimeOffset:
                return dateTimeOffset.ToString("o", CultureInfo.InvariantCulture);
            case JsonElement element:
                return RedactJsonText(element.GetRawText(), strictFor: type, nesting: 0);
            case JsonProperty property:
                // "name": value isn't JSON on its own. Its value is a JsonElement: withheld as one when that type is sensitive.
                string propertyValue = KindOf(typeof(JsonElement)) == Kind.Sensitive
                    ? JsonSerializer.Serialize(Marker(typeof(JsonElement)))
                    : property.Value.GetRawText();
                return RedactJsonText($"{{{JsonSerializer.Serialize(property.Name)}:{propertyValue}}}", strictFor: type, nesting: 0);
            case JsonNode node:
                // A node can hold objects (JsonValue.Create(bytes)), which its own text would write unchecked.
                var walk = NewWalk();
                return WriteNode(CopyNode(node, 0, walk), walk);
        }

        if (IsScalar(value))
        {
            // int, bool, Guid, enum, decimal, TimeSpan, ...: their own string form is the most useful. A struct of other
            // code is an object like any other: its string form could hold anything.
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        // An object of other code: Track Event writes its members; a captured argument, its own string form as any text.
        return serializeObjects ? SerializeObject(value, type, context) : RenderText(value.ToString() ?? string.Empty);
    }

    /// <summary>
    /// Text Super didn't build, as a string, an exception's message or an object's own string form: JSON text, such as a
    /// request body, has its names checked. Other text is sent as it is.
    /// </summary>
    private static string ScrubResolvedValue(string text) =>
        RuntimeScope.Protects && RuntimeScope.Dispatcher is { Configuration: { } settings } owner
            ? settings.Scrub(text, credentialsOnly: !owner.CapturingFailures) : text;

    private string RenderText(string text)
    {
        // Check the whole configured value before a length limit can split it.
        text = ScrubResolvedValue(text);
        return LooksLikeJson(text) ? RedactJsonText(text, strictFor: null, nesting: 0) : text;
    }

    /// <summary>
    /// Newtonsoft JSON: values and tokens of a sensitive type are replaced first (a <c>byte[]</c> would be written as
    /// base64), then an object, array or property is redacted by name, and one that System.Text.Json can't read
    /// (undefined, a constructor) is withheld. A plain value is its text.
    /// </summary>
    private string RenderJToken(object token, Type type)
    {
        long room = 4_000_000;
        if (!FitsIn(token, 0, ref room))
        {
            // Check depth and size in one bounded walk before cloning or writing anything.
            return Unformattable(type);
        }

        string text = WithoutSensitiveValues(token).ToString() ?? string.Empty;
        if (DerivesFrom(type, "Newtonsoft.Json.Linq.JProperty"))
        {
            // "name": value isn't JSON on its own.
            return RedactJsonText("{" + text + "}", strictFor: type, nesting: 0);
        }
        if (DerivesFrom(type, "Newtonsoft.Json.Linq.JValue") && !DerivesFrom(type, "Newtonsoft.Json.Linq.JRaw"))
        {
            // A plain value's text is the bare value, which isn't JSON, unless it is a string that holds JSON.
            return LooksLikeJson(text) ? RedactJsonText(text, strictFor: null, nesting: 0) : text;
        }
        return RedactJsonText(text, strictFor: type, nesting: 0);
    }

    /// <summary>
    /// A Newtonsoft token with every value or token of a sensitive type replaced by its marker: the token itself when it
    /// holds none, else a copy, so the workflow's own token is left as it was.
    /// </summary>
    private object WithoutSensitiveValues(object token)
    {
        if (!VisitSensitiveValues(token, copy: null, depth: 0))
        {
            return token;
        }

        var copy = TokenMembersOf(token.GetType()).DeepClone?.Invoke(token, null)
            ?? throw new InvalidOperationException("The token can't be copied.");
        // Judged on the workflow's own tokens while the copy is redacted: copying makes a token of a configured
        // sensitive type (a JObject subclass) its base type, which the check would miss.
        VisitSensitiveValues(token, copy, depth: 0);
        return copy;
    }

    /// <param name="token">The original token whose type and descendants are checked.</param>
    /// <param name="copy">Copy to redact, or null to inspect without replacing values.</param>
    /// <param name="depth">Nesting level from the document root.</param>
    /// <returns>Whether the token holds a value of a sensitive type.</returns>
    private bool VisitSensitiveValues(object token, object? copy, int depth)
    {
        if (depth > MaxTokenDepth)
        {
            return false; // too deep to read as JSON, so withheld whole
        }

        var members = TokenMembersOf(token.GetType());
        if (members.Value is { } valueProperty)
        {
            var value = valueProperty.GetValue(token);
            if (value is null || KindOf(value.GetType()) != Kind.Sensitive)
            {
                return false;
            }
            if (copy is not null)
            {
                (TokenMembersOf(copy.GetType()).Value ?? valueProperty).SetValue(copy, Marker(value.GetType()));
            }
            return true;
        }

        bool found = false;
        if (members.Children?.Invoke(token, null) is IEnumerable children)
        {
            // Lists, as replacing a token changes its parent's children; the copy's match the token's one for one.
            var originals = children.Cast<object?>().ToList();
            List<object?>? copies = null;
            if (copy is not null)
            {
                copies = (TokenMembersOf(copy.GetType()).Children?.Invoke(copy, null) as IEnumerable)?.Cast<object?>().ToList();
                if (copies is null || copies.Count != originals.Count)
                {
                    throw new InvalidOperationException("The token's copy doesn't match it.");
                }
            }

            for (int i = 0; i < originals.Count; i++)
            {
                var child = originals[i];
                if (child is null)
                {
                    continue;
                }

                bool sensitive = KindOf(child.GetType()) == Kind.Sensitive; // the workflow's own token's type
                if (sensitive || VisitSensitiveValues(child, copies?[i], depth + 1))
                {
                    if (copies is null)
                    {
                        return true;
                    }
                    if (sensitive)
                    {
                        // A token of a configured sensitive type, such as JObject: replaced whole.
                        ReplaceToken(copies[i] ?? throw new InvalidOperationException("The token's copy doesn't match it."));
                    }
                    found = true;
                }
            }
        }
        return found;
    }

    /// <summary>Puts a Newtonsoft JValue holding a token's marker in the token's place, in the copy being written.</summary>
    private static void ReplaceToken(object token)
    {
        var type = token.GetType();
        var members = TokenMembersOf(type);
        if (members.Replace is null || members.MarkerValue is null)
        {
            throw new InvalidOperationException("The token can't be replaced.");
        }
        members.Replace.Invoke(token, new[] { members.MarkerValue.Invoke(new object[] { Marker(type) }) });
    }

    private static TokenMembers TokenMembersOf(Type type) => _tokenMembers.GetOrAdd(type, t => new TokenMembers(t));

    /// <summary>
    /// Takes 32 for each of a Newtonsoft token's tokens, which writing it copies, and the length of its strings and
    /// property names from <paramref name="room"/>.
    /// </summary>
    /// <returns>False once there is no room left; the token isn't written then.</returns>
    private static bool FitsIn(object token, int depth, ref long room)
    {
        if (depth > MaxTokenDepth)
            return false;
        var members = TokenMembersOf(token.GetType());
        room -= 32; // the token itself, which writing copies
        if (members.Value is { } valueProperty)
        {
            room -= valueProperty.GetValue(token) switch
            {
                string text => text.Length,
                Uri uri => uri.OriginalString.Length,
                BigInteger number => 3L * number.GetByteCount(), // about 2.41 digits a byte
                _ => 0,
            };
            return room >= 0;
        }
        if (members.Name?.GetValue(token) is string name)
        {
            room -= name.Length;
        }
        if (room < 0)
        {
            return false;
        }
        if (members.Children?.Invoke(token, null) is IEnumerable children)
        {
            foreach (var child in children)
            {
                if (child is not null && !FitsIn(child, depth + 1, ref room))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private string SerializeObject(object value, Type type, ActivityContext? context)
    {
        try
        {
            var walk = NewWalk();
            return WriteNode(ToNode(value, 0, walk), walk);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Only types: a message can quote the value, from a getter or an enumerator.
            var message = $"could not JSON-serialize a value of type {type.FullName} ({ex.GetType().FullName}), so only its type was sent.";
            if (context == null) RunHealth.Warn("SUPER-D012", message);
            else SuperExtensions.LogDiagnostic(context, "SUPER-D012", message);
            return Unformattable(type);
        }
    }

    private string WriteNode(JsonNode? node, Walk walk)
    {
        if (node is null)
        {
            return string.Empty;
        }

        bool changed = false;
        string output = Redact(node, 0, ref changed, walk.Schemas)?.ToJsonString(TextOptions) ?? "null";
        return changed && output != "null" ? PreparedResult(output) : output;
    }

    /// <summary>Where a walk over an object graph is: the objects being written, and how many more values fit.</summary>
    private sealed class Walk
    {
        public Walk(long characters) => Characters = characters;

        public HashSet<object> Path { get; } = new(ReferenceEqualityComparer.Instance);

        // Keep the identity of nested summaries until the normal JSON redaction pass.
        // Redacting them earlier would change label checks and risk tokenizing twice.
        public HashSet<string>? Schemas { get; set; }

        public int Budget { get; set; } = MaxObjectValues;

        /// <summary>
        /// While a label that isn't sent (every <c>Key</c>) is copied from a node: a live object a node in it holds is
        /// read only when it is text or another value <see cref="SensitiveLabelNode"/> writes, else withheld unread.
        /// </summary>
        public bool LiveUnread { get; set; }

        /// <summary>How many more characters of text fit: the JSON built stays near the length that is sent.</summary>
        public long Characters { get; private set; }

        /// <summary>Takes room for text; false, and nothing more is written, when there is none.</summary>
        public bool Take(int length)
        {
            Characters -= length;
            if (Characters >= 0)
            {
                return true;
            }
            Budget = -1;
            return false;
        }
    }

    /// <summary>Allow some extra text for checking labels, up to the JSON input budget.</summary>
    private Walk NewWalk() => new(Math.Min(MaxJsonTextLength, 2L * MaxLength + 4096));

    /// <summary>
    /// A value as JSON, judged by its runtime type before anything about it is written, whatever type it was
    /// declared as: a sensitive type becomes its marker, a type with a safe form that form, and another object its
    /// public properties, as System.Text.Json would write them. An object already being written (a cycle) is
    /// written as null.
    /// </summary>
    private JsonNode? ToNode(object? value, int depth, Walk walk)
    {
        if (--walk.Budget < 0)
        {
            return JsonValue.Create(TruncatedValue); // nulls count too: an endless list of them ends here
        }
        if (value is null)
        {
            return null;
        }

        var type = value.GetType();
        var kind = KindOf(type);
        if (kind == Kind.Sensitive)
        {
            Count("type");
            return JsonValue.Create(Marker(type));
        }

        switch (value)
        {
            case string s:
                s = ScrubResolvedValue(s);
                return JsonValue.Create(walk.Take(s.Length) ? s : TruncatedValue);
            // Not a query of characters (it isn't run), nor a group of them (its key is judged with the group).
            case IEnumerable<char> chars when kind != Kind.Opaque && GroupKey(type) is null:
                // Characters are text (a char[] password, a char[] label): written whole, so a name in them is seen.
                var text = new StringBuilder();
                foreach (char c in chars)
                {
                    if (!walk.Take(1))
                    {
                        return JsonValue.Create(TruncatedValue);
                    }
                    text.Append(c);
                }
                return JsonValue.Create(text.ToString());
            case bool b:
                return JsonValue.Create(b);
            case float f when float.IsFinite(f):
                return JsonValue.Create(f);
            case double d when double.IsFinite(d):
                return JsonValue.Create(d);
            case decimal m:
                return JsonValue.Create(m);
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                return JsonValue.Create(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
            case JsonElement element:
                return ElementNode(element, walk);
            case JsonNode node:
                return CopyNode(node, depth, walk);
        }

        if ((kind is not (Kind.Other or Kind.Members))
            || type.IsPrimitive
            || type.IsEnum
            || value is DateTime or DateTimeOffset
            || (type.IsValueType && value is IFormattable && kind != Kind.Members && IsFrameworkValue(type)))
        {
            // Tables, exceptions, Newtonsoft JSON, tuples, tasks, dates, enums, Guids, ...: their safe string form. A
            // record struct that is IFormattable is walked below: Render would serialize it, which starts here again.
            string text = Render(value, serializeObjects: false);
            if (!walk.Take(text.Length)) return JsonValue.Create(TruncatedValue);
            if (kind is Kind.DataTable or Kind.DataRow or Kind.DataSet)
                (walk.Schemas ??= new(ReferenceEqualityComparer.Instance)).Add(text);
            return JsonValue.Create(text);
        }
        if (typeof(MemberInfo).IsAssignableFrom(type) || typeof(Assembly).IsAssignableFrom(type) || typeof(Module).IsAssignableFrom(type))
        {
            return JsonValue.Create(Unformattable(type)); // reflection objects: a graph of the whole runtime
        }
        if (depth >= MaxObjectDepth)
        {
            return JsonValue.Create(Unformattable(type));
        }

        bool tracked = !type.IsValueType;
        if (tracked && !walk.Path.Add(value))
        {
            // A cycle: a marker rather than null, so a label that loops back to its pair can't be read and
            // withholds the pair's value.
            return JsonValue.Create(Unformattable(type));
        }

        try
        {
            if (GroupKey(type) is { } groupKey)
            {
                // A group from GroupBy or ToLookup: its key labels its values, as a pair's label does, so values the
                // key withholds aren't read.
                var group = new JsonObject { ["Key"] = ToNode(groupKey.GetValue(value), depth + 1, walk) };
                if (LabelsHide(group))
                {
                    group["Value"] = RedactedValue;
                    return group;
                }
                var members = new JsonArray();
                foreach (var item in (IEnumerable)value)
                {
                    members.Add(ToNode(item, depth + 1, walk));
                    if (walk.Budget < 0)
                    {
                        break;
                    }
                }
                group["Value"] = members;
                return group;
            }

            switch (value)
            {
                case IDictionary dictionary:
                    return WriteEntries(EntriesOf(dictionary), type, depth, walk);
                case IEnumerable<KeyValuePair<string, object?>> pairs:
                    return WriteEntries(pairs.Select(entry => ((object?)entry.Key, entry.Value)), type, depth, walk);
                case IEnumerable entries when IsGenericDictionary(type):
                    // A dictionary only by a generic contract (IReadOnlyDictionary<K, V>, IDictionary<K, V>): its entries
                    // are judged together, as any dictionary's, so a Name entry labels the Value entry beside it.
                    return WriteEntries(PairsOf(entries), type, depth, walk);
                case IEnumerable items:
                    var array = new JsonArray();
                    foreach (var item in items)
                    {
                        array.Add(ToNode(item, depth + 1, walk));
                        if (walk.Budget < 0)
                        {
                            break;
                        }
                    }
                    return array;
            }

            // A member withheld whatever it holds isn't read: its getter could block, or enumerating what it returns
            // could. A Value is read last, once the labels beside it are, and only if they let it be sent.
            var obj = new JsonObject();
            var properties = PropertiesOf(type);
            bool pairShaped = properties.Any(p => IsValueName(p.Name) && !IsSensitiveName(p.Name) && !WithheldByName(p.Name, p.Property));
            bool labelHides = false;
            List<(string Name, PropertyInfo Source)>? values = null;
            foreach (var (name, property) in properties)
            {
                if (!walk.Take(name.Length))
                {
                    obj[TruncatedValue] = TruncatedValue;
                    break;
                }
                if (obj.ContainsKey(name))
                {
                    // Two members under one JSON name can't both be written (System.Text.Json refuses them too), and the
                    // later would erase what the earlier said, a secret name in a label included: withheld whole.
                    return JsonValue.Create(Unformattable(type));
                }
                if (IsValueName(name) && !IsSensitiveName(name) && !WithheldByName(name, property))
                {
                    obj[name] = null; // its place, filled in once the labels are read
                    (values ??= new()).Add((name, property));
                    continue;
                }

                JsonNode? node = WithheldByName(name, property) || WithheldUnread(name, mayBeLabel: pairShaped)
                    ? JsonValue.Create(RedactedValue)
                    : ReadMember(value, property, depth, walk, sensitiveLabel: pairShaped && IsLabelName(name) && IsSensitiveName(name));
                obj[name] = node;
                // Each label is judged as it is written: a later member under the same JSON name replaces it.
                labelHides |= IsLabelName(name) && LabelHides(node);
                if (walk.Budget < 0)
                {
                    obj[TruncatedValue] = TruncatedValue;
                    break;
                }
            }
            WriteValues(obj, values, property => ReadMember(value, property, depth, walk), walk, labelHides);
            return obj;
        }
        finally
        {
            if (tracked)
            {
                walk.Path.Remove(value);
            }
        }
    }

    /// <summary>
    /// A copy of a System.Text.Json node in which every value the node holds as an object, rather than as JSON
    /// (<c>JsonValue.Create(bytes)</c>), is written by <see cref="ToNode"/>.
    /// </summary>
    private JsonNode? CopyNode(JsonNode? node, int depth, Walk walk)
    {
        if (--walk.Budget < 0)
        {
            return JsonValue.Create(TruncatedValue);
        }
        if (depth > MaxJsonDepth || (depth == MaxJsonDepth && node is JsonObject or JsonArray))
        {
            return JsonValue.Create(Unformattable(typeof(JsonNode)));
        }
        if (node is not null && KindOf(node.GetType()) == Kind.Sensitive)
        {
            return JsonValue.Create(Marker(node.GetType())); // a node of a configured sensitive type, at any depth
        }
        switch (node)
        {
            case JsonObject obj:
                // As an object's members: what is withheld whatever it holds isn't read (a node can hold a live
                // object), and a Value is read once the labels beside it are.
                if (obj.Count > MaxObjectValues)
                    return JsonValue.Create(Unformattable(typeof(JsonObject)));
                var copy = new JsonObject();
                bool pairShaped = obj.Any(member => IsValueName(member.Key));
                List<(string Name, JsonNode? Source)>? values = null;
                foreach (var pair in obj)
                {
                    if (!walk.Take(pair.Key.Length))
                    {
                        copy[TruncatedValue] = TruncatedValue;
                        break;
                    }
                    if (WithheldUnread(pair.Key, mayBeLabel: pairShaped) || JsonNameWithholds(pair.Key))
                    {
                        copy[pair.Key] = RedactedValue;
                        continue;
                    }
                    if (IsValueName(pair.Key))
                    {
                        copy[pair.Key] = null; // its place, filled in once the labels are read
                        (values ??= new()).Add((pair.Key, pair.Value));
                        continue;
                    }
                    copy[pair.Key] = IsLabelName(pair.Key) && IsSensitiveName(pair.Key)
                        ? CopyUnread(pair.Value, depth + 1, walk)
                        : CopyNode(pair.Value, depth + 1, walk);
                    if (walk.Budget < 0)
                    {
                        copy[TruncatedValue] = TruncatedValue;
                        break;
                    }
                }
                WriteValues(copy, values, source => CopyNode(source, depth + 1, walk), walk, labelHides: false); // names are unique
                return copy;
            case JsonArray array:
                var items = new JsonArray();
                foreach (var item in array)
                {
                    items.Add(CopyNode(item, depth + 1, walk));
                    if (walk.Budget < 0)
                    {
                        break;
                    }
                }
                return items;
            case JsonValue value when value.TryGetValue(out JsonElement element):
                return ElementNode(element, walk); // a parsed node's leaves hold elements
            case JsonValue value when value.TryGetValue(out object? held):
                return walk.LiveUnread ? SensitiveLabelNode(held, depth, walk) : ToNode(held, depth, walk);
            default:
                return null;
        }
    }

    /// <summary>
    /// A label under a sensitive name (every <c>Key</c>) in a live node, which is sent only as text: its JSON is copied
    /// and judged, but a live object a node in it holds isn't read unless it is text or a plain value, as a member's.
    /// </summary>
    private JsonNode? CopyUnread(JsonNode? label, int depth, Walk walk)
    {
        bool outer = walk.LiveUnread;
        walk.LiveUnread = true;
        try
        {
            return CopyNode(label, depth, walk);
        }
        finally
        {
            walk.LiveUnread = outer;
        }
    }

    /// <summary>
    /// A System.Text.Json element as a node, on its own or held in a <see cref="JsonValue"/>: its marker when
    /// <see cref="JsonElement"/> is a configured sensitive type.
    /// </summary>
    private JsonNode? ElementNode(JsonElement element, Walk walk)
    {
        if (KindOf(typeof(JsonElement)) == Kind.Sensitive)
        {
            return JsonValue.Create(Marker(typeof(JsonElement)));
        }
        string raw = element.GetRawText();
        return walk.Take(raw.Length) ? JsonNode.Parse(raw, documentOptions: ParseOptions) : JsonValue.Create(TruncatedValue);
    }

    /// <summary>A member's value, read by its getter. A getter that throws gives only the member's type.</summary>
    private JsonNode? ReadMember(object owner, PropertyInfo property, int depth, Walk walk, bool sensitiveLabel = false)
    {
        object? member;
        try
        {
            member = property.GetValue(owner);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return JsonValue.Create(Unformattable(property.PropertyType)); // a getter that throws: nothing about it
        }
        return sensitiveLabel ? SensitiveLabelNode(member, depth + 1, walk) : ToNode(member, depth + 1, walk);
    }

    /// <summary>
    /// A label under a sensitive name (every <c>Key</c>), which is sent only as text: text, characters, an enum, a plain
    /// value, or what is written without being read (a tuple's type, a marker) is written and judged. Anything else is
    /// withheld whole without being walked, so a sequence the workflow reads once isn't used up, nor one whose reading
    /// blocks waited on, for a label that isn't sent. As a marker, it withholds the Value beside it.
    /// </summary>
    private JsonNode? SensitiveLabelNode(object? label, int depth, Walk walk)
        => label is null or string or Enum or char[] || IsPlainValue(label.GetType())
            || KindOf(label.GetType()) is Kind.Tuple or Kind.Sensitive or Kind.Opaque
            ? ToNode(label, depth, walk)
            : JsonValue.Create(RedactedValue);

    /// <summary>
    /// A dictionary's entries, as an object's members. Each key is written in the same walk as a value, so a cycle
    /// through it ends: a key of a sensitive type becomes its marker, an object key JSON, and JSON text in a key has
    /// its names checked. An entry withheld whatever it holds isn't read: one under a sensitive name, or under a key
    /// that couldn't be read or whose JSON changed from text that could name a secret (the written name may no
    /// longer say so). A Value is read last, once the labels beside it are, and only if they let it be sent.
    /// </summary>
    private JsonNode? WriteEntries(IEnumerable<(object? Key, object? Value)> entries, Type type, int depth, Walk walk)
    {
        var obj = new JsonObject();
        bool labelHides = false;
        List<(string Name, object? Source)>? values = null;
        foreach (var (key, value) in entries)
        {
            var (name, hidden) = EntryName(key, depth, walk);
            if (obj.ContainsKey(name))
            {
                return JsonValue.Create(Unformattable(type)); // two keys written as one name, as two members (see ToNode)
            }
            if (!hidden && IsValueName(name) && !IsSensitiveName(name))
            {
                obj[name] = null; // its place, filled in once the labels are read
                (values ??= new()).Add((name, value));
            }
            else
            {
                JsonNode? node = hidden || WithheldUnread(name, mayBeLabel: true)
                    ? JsonValue.Create(RedactedValue)
                    : IsLabelName(name) && IsSensitiveName(name)
                        ? SensitiveLabelNode(value, depth + 1, walk)
                        : ToNode(value, depth + 1, walk);
                obj[name] = node;
                // Each label is judged as it is written: a later key written the same way (an enum's name, the same
                // characters) replaces it.
                labelHides |= IsLabelName(name) && LabelHides(node);
            }
            if (walk.Budget < 0)
            {
                obj[TruncatedValue] = TruncatedValue; // cut here, see CutMarker
                break;
            }
        }
        WriteValues(obj, values, source => ToNode(source, depth + 1, walk), walk, labelHides);
        return obj;
    }

    /// <summary>
    /// Whether a type is a dictionary by a generic contract: <c>IDictionary&lt;K, V&gt;</c> or
    /// <c>IReadOnlyDictionary&lt;K, V&gt;</c>.
    /// </summary>
    private static bool IsGenericDictionary(Type type) => _genericDictionaries.GetOrAdd(type, static t => t.GetInterfaces().Any(contract =>
        contract.IsGenericType
        && (contract.GetGenericTypeDefinition() == typeof(IDictionary<,>)
            || contract.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))));

    /// <summary>A generic dictionary's entries, each a <c>KeyValuePair&lt;K, V&gt;</c>.</summary>
    private static IEnumerable<(object? Key, object? Value)> PairsOf(IEnumerable entries)
    {
        foreach (var entry in entries)
        {
            var type = entry?.GetType();
            if (type is null || !type.IsGenericType || type.GetGenericTypeDefinition() != typeof(KeyValuePair<,>))
            {
                throw new InvalidOperationException("The dictionary's entries aren't key/value pairs.");
            }
            var (key, value) = _pairMembers.GetOrAdd(type, static t => (t.GetProperty("Key")!, t.GetProperty("Value")!));
            yield return (key.GetValue(entry), value.GetValue(entry));
        }
    }

    private static IEnumerable<(object? Key, object? Value)> EntriesOf(IDictionary dictionary)
    {
        foreach (DictionaryEntry entry in dictionary)
        {
            yield return (entry.Key, entry.Value);
        }
    }

    /// <summary>
    /// Whether a member is withheld whatever it holds, so it isn't read at all: a sensitive name, unless it may be a
    /// label (<c>Key</c>, <c>Name</c>) that a <c>Value</c> beside it needs read.
    /// </summary>
    private bool WithheldUnread(string name, bool mayBeLabel) => IsSensitiveName(name) && !(mayBeLabel && IsLabelName(name));

    /// <summary>
    /// Fills in the Values an object's walk left for last, once the labels beside them are read: withheld unread
    /// when a label names a secret or can't be read, or the object was cut (the cut could have taken a label).
    /// </summary>
    private void WriteValues<T>(JsonObject obj, List<(string Name, T Source)>? values, Func<T, JsonNode?> read, Walk walk, bool labelHides)
    {
        if (values is null)
        {
            return;
        }

        bool withhold = labelHides || obj.ContainsKey(TruncatedValue) || LabelsHide(obj);
        foreach (var (name, source) in values)
        {
            if (withhold)
            {
                obj[name] = RedactedValue;
                continue;
            }
            obj[name] = read(source);
            if (walk.Budget < 0)
            {
                obj[TruncatedValue] = TruncatedValue; // cut here: the Values after this one are withheld
                withhold = true;
            }
        }
    }

    /// <summary>
    /// Whether a member is withheld by its names alone: renamed for JSON from a sensitive name in code
    /// (<c>[JsonPropertyName("value")] Password</c>), or under a JSON name that withholds its value.
    /// </summary>
    private bool WithheldByName(string name, PropertyInfo property)
        => (!string.Equals(name, property.Name, StringComparison.Ordinal) && IsSensitiveName(property.Name)) || JsonNameWithholds(name);

    /// <summary>
    /// Whether a member's name withholds its value whatever it holds: JSON in the name that, redacted, can't be read,
    /// or no longer says what could have named a secret (as <see cref="RedactNames"/> judges it afterwards).
    /// </summary>
    private bool JsonNameWithholds(string name)
    {
        if (!LooksLikeJson(name))
        {
            // A plain name holding a marker, the cut marker's own included: the walk writes its cut marker itself, after
            // the members it read, so a member under that name is the caller's, and isn't read.
            return HoldsMarker(name);
        }
        string written = RedactJsonText(name, strictFor: null, nesting: 1);
        return HoldsMarker(written) || (!string.Equals(written, name, StringComparison.Ordinal) && MayHideSensitiveName(name));
    }

    /// <summary>The member the walk writes where it cut an object: <c>"[truncated]": "[truncated]"</c>.</summary>
    private static bool IsCutMarker(string name, JsonNode? value)
        => name == TruncatedValue && value is JsonValue text && text.TryGetValue(out string? s) && s == TruncatedValue;

    private static bool IsValueName(string name) => name.Equals("Value", StringComparison.OrdinalIgnoreCase);

    private static bool IsLabelName(string name)
        => name.Equals("Key", StringComparison.OrdinalIgnoreCase) || name.Equals("Name", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a pair's label, as the walk wrote it, names a secret or can't be read.</summary>
    private bool LabelHides(JsonNode? label, int nesting = 0) => label switch
    {
        null => false,
        JsonValue text => text.TryGetValue(out string? s) && TextMayHideSecret(s, nesting),
        _ => LabelMayHideName(label, nesting),
    };

    /// <summary>
    /// Whether text in a label, or a member's or key's name, could name a secret or hide one: a sensitive name, a
    /// <c>\u</c> escape or one of Super's markers anywhere in it, or JSON that redacting changes or can't check (too
    /// deep, a name twice). The text is judged as it will be written, before the value it labels is read or sent.
    /// </summary>
    private bool TextMayHideSecret(string text, int nesting)
    {
        if (MayHideSecret(text))
        {
            return true;
        }
        if (!LooksLikeJson(text))
        {
            return false;
        }
        if (nesting >= MaxNestedJson)
        {
            return true; // too deep to read: it is written as a marker
        }
        try
        {
            return !string.Equals(RedactJsonText(text, strictFor: null, nesting + 1), text, StringComparison.Ordinal);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return true;
        }
    }

    /// <summary>Whether a <c>Key</c> or <c>Name</c> label among an object's members names a secret or can't be read.</summary>
    private bool LabelsHide(JsonObject obj) => obj.Any(member => IsLabelName(member.Key) && LabelHides(member.Value));

    /// <summary>A dictionary key's name as written, and whether it withholds its value.</summary>
    private (string Name, bool Hidden) EntryName(object? key, int depth, Walk walk)
    {
        var keyNode = ToNode(key, depth + 1, walk);
        string name = keyNode is JsonValue keyValue && keyValue.TryGetValue(out string? text)
            ? text
            : keyNode?.ToJsonString(TextOptions) ?? string.Empty;
        if (LooksLikeJson(name))
        {
            name = RedactJsonText(name, strictFor: null, nesting: 0);
        }

        bool hidden = key switch
        {
            null => false,
            // A string key that couldn't be read (JSON that couldn't be checked), or whose JSON changed from text
            // that could name a secret.
            string original => HoldsMarker(name)
                || (!string.Equals(original, name, StringComparison.Ordinal) && MayHideSensitiveName(original)),
            // A key Super withheld or cut (a marker anywhere in it), or an object or list key that could name a secret
            // or hide what it names.
            _ => keyNode is JsonObject or JsonArray ? LabelMayHideName(keyNode) : HoldsMarker(name),
        };
        return (name, hidden);
    }

    /// <summary>
    /// Whether a tuple has an item, at any depth, that is text naming a secret. A tuple that would take more than
    /// 256 items or the length of the walk's text to read (tuples can share items, so their size can grow
    /// exponentially with depth), or one that can't be read, counts as one.
    /// </summary>
    private bool TupleMayHideName(ITuple tuple)
    {
        int items = 256;
        long characters = 2L * MaxLength + 4096;
        return TupleMayHideName(tuple, 0, ref items, ref characters);
    }

    private bool TupleMayHideName(ITuple tuple, int depth, ref int items, ref long characters)
    {
        try
        {
            if (depth > 8 || tuple.Length > 64)
            {
                return true;
            }
            for (int i = 0; i < tuple.Length; i++)
            {
                if (--items < 0)
                {
                    return true;
                }
                string? text;
                switch (tuple[i])
                {
                    case null:
                        continue;
                    case string item:
                        text = item;
                        break;
                    case char[] chars:
                        text = new string(chars);
                        break;
                    case Enum named:
                        text = named.ToString(); // HttpRequestHeader.Authorization names a secret like "Authorization"
                        break;
                    case ITuple inner:
                        if (TupleMayHideName(inner, depth + 1, ref items, ref characters))
                        {
                            return true;
                        }
                        continue;
                    case var item when IsPlainValue(item.GetType()):
                        continue;
                    default:
                        return true; // an object whose members aren't read here could name a secret
                }
                characters -= text.Length;
                if (characters < 0 || TextMayHideSecret(text, nesting: 0)) // as any label's text: names, markers, JSON
                {
                    return true;
                }
            }
            return false;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return true;
        }
    }

    /// <summary>Whether a value is a number, a truth value, a character, a date or time, or a GUID: nothing it can name.</summary>
    private static bool IsPlainValue(Type type)
        => type.IsPrimitive || type == typeof(decimal) || type == typeof(BigInteger) || type == typeof(Guid)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
            || type == typeof(DateOnly) || type == typeof(TimeOnly);

    /// <summary>The <c>Key</c> of <c>IGrouping&lt;TKey, TElement&gt;</c> when a type is a group; else null.</summary>
    private static PropertyInfo? GroupKey(Type type)
        => _groupKeys.GetOrAdd(type, t => t.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IGrouping<,>))
            ?.GetProperty("Key"));

    /// <summary>The public instance properties System.Text.Json would write, by their JSON names.</summary>
    private static (string Name, PropertyInfo Property)[] PropertiesOf(Type type)
        => _properties.GetOrAdd(type, t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.GetIndexParameters().Length == 0
                && p.GetGetMethod() is not null
                && p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always })
            // A property hidden by a derived one of its name (new) isn't a member of its own: System.Text.Json skips it.
            .GroupBy(p => p.Name, StringComparer.Ordinal)
            .Select(hiding => hiding.OrderByDescending(p => InheritanceDepth(p.DeclaringType)).First())
            .Select(p => (p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name, p))
            .ToArray());

    private static int InheritanceDepth(Type? type)
    {
        int depth = 0;
        for (var t = type?.BaseType; t is not null; t = t.BaseType)
        {
            depth++;
        }
        return depth;
    }

    private static string Unformattable(Type type) => $"[unformattable:{type.Name}]";

    /// <summary>A number, Guid, enum or similar value, whose string form is safe to ask for.</summary>
    internal static bool IsScalar(object value)
    {
        var type = value.GetType();
        return type.IsPrimitive || type.IsEnum || (type.IsValueType && value is IFormattable && IsFrameworkValue(type));
    }

    /// <summary>A value type of .NET itself (int, Guid, TimeSpan, BigInteger, ...), whose string form is its value.</summary>
    private static bool IsFrameworkValue(Type type)
        => type.Assembly == typeof(object).Assembly || type.Assembly == typeof(BigInteger).Assembly;

    private string Columns(string prefix, DataTable table)
        => Schema(prefix, table.Columns.Count, i =>
        {
            var column = table.Columns[i];
            return $"{SchemaName(column.ColumnName)}:{SchemaName(column.DataType.Name)}";
        });

    private string Tables(DataSet set)
        => Schema("DataSet(tables: ", set.Tables.Count, i =>
        {
            var table = set.Tables[i];
            return $"{SchemaName(table.TableName)}(rows: {table.Rows.Count})";
        });

    private static string SchemaName(string name) => name.Length > MaxSchemaNameLength ? TruncatedValue : name;

    // A replacement such as a token can be longer than the original schema name.
    private string LimitSchema(string text) => text.Length <= Math.Min(MaxLength, DefaultMaxLength)
        ? text : MaxLength >= TruncatedValue.Length ? TruncatedValue : string.Empty;

    // Keep complete entries only. Never read cells, concatenate an unbounded schema or send a partial name.
    private string Schema(string prefix, int count, Func<int, string> entry)
    {
        int limit = Math.Min(MaxLength, DefaultMaxLength);
        if (prefix.Length + 1 + (count > 0 ? TruncatedValue.Length : 0) > limit)
            return limit >= TruncatedValue.Length ? TruncatedValue : string.Empty;

        var result = new StringBuilder(prefix);
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
                result.Append(", ");
            string? item = i < MaxSchemaEntries ? entry(i) : null;
            // Leave room for the closing parenthesis and, when needed, the next separator and cut marker.
            int reserved = 1 + (i + 1 < count ? 2 + TruncatedValue.Length : 0);
            if (item is null || result.Length + item.Length + reserved > limit)
            {
                result.Append(TruncatedValue);
                break;
            }
            result.Append(item);
        }
        return result.Append(')').ToString();
    }

    private static string GenericName(Type type)
    {
        int tick = type.Name.IndexOf('`');
        return tick > 0 ? type.Name.Substring(0, tick) : type.Name;
    }

    /// <summary>
    /// Whether text starts like JSON, so worth reading as JSON: <c>{</c>, <c>[</c> followed by something that
    /// starts a JSON value, or a JSON string that starts with either (JSON serialized twice), after any white space
    /// and comments, which the reader skips too. Cut-off JSON counts. Bracketed text such as <c>[INFO] ...</c>, or a
    /// marker, doesn't.
    /// </summary>
    private static bool LooksLikeJson(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        int start = SkipSpace(text, 0);
        if (start < 0)
        {
            return true; // cut off inside a comment, which could hold anything
        }
        if (start >= text.Length)
        {
            return false;
        }
        if (text[start] == '{')
        {
            return true;
        }
        if (text[start] == '"')
        {
            return QuotedJson(text, start);
        }
        if (text[start] != '[')
        {
            return false;
        }

        int first = SkipSpace(text, start + 1);
        if (first < 0 || first >= text.Length)
        {
            return true; // "[" cut off
        }
        char c = text[first];
        // A value's first token: JSON's, or the JavaScript Newtonsoft can write (NaN, Infinity, undefined, new Date(…)).
        return c is '{' or '[' or ']' or '"' or '\'' or '-'
            || (c >= '0' && c <= '9')
            || string.CompareOrdinal(text, first, "true", 0, 4) == 0
            || string.CompareOrdinal(text, first, "false", 0, 5) == 0
            || string.CompareOrdinal(text, first, "null", 0, 4) == 0
            || string.CompareOrdinal(text, first, "NaN", 0, 3) == 0
            || string.CompareOrdinal(text, first, "Infinity", 0, 8) == 0
            || string.CompareOrdinal(text, first, "undefined", 0, 9) == 0
            || string.CompareOrdinal(text, first, "new ", 0, 4) == 0;
    }

    /// <summary>
    /// Whether a JSON string could hold JSON (serialized twice or more): after white space and escaped line breaks,
    /// it starts like JSON, with a comment, or with another escape (<c>\"</c> for JSON serialized three times,
    /// <c>\u…</c>). Reading it then decodes it, and the text inside is judged again.
    /// </summary>
    private static bool QuotedJson(string text, int start)
    {
        int inner = start + 1;
        while (inner < text.Length)
        {
            if (IsSpace(text[inner]))
            {
                inner++;
            }
            else if (text[inner] == '\\' && inner + 1 < text.Length && text[inner + 1] is 'r' or 'n' or 't')
            {
                inner += 2; // an escaped line break or tab
            }
            else
            {
                break;
            }
        }
        return inner < text.Length && text[inner] is '{' or '[' or '/' or '\\';
    }

    /// <summary>White space, or an invisible format character such as a byte order mark or a zero-width space.</summary>
    private static bool IsSpace(char c) => char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    /// <returns>
    /// Where the first character from <paramref name="index"/> that isn't white space or in a comment is: the
    /// text's length if there is none, or -1 if the text ends inside a block comment.
    /// </returns>
    private static int SkipSpace(string text, int index)
    {
        while (index < text.Length)
        {
            if (IsSpace(text[index]))
            {
                index++;
            }
            else if (text[index] == '/' && index + 1 < text.Length && text[index + 1] == '/')
            {
                int end = text.IndexOfAny(LineBreaks, index + 2);
                index = end < 0 ? text.Length : end + 1;
            }
            else if (text[index] == '/' && index + 1 < text.Length && text[index + 1] == '*')
            {
                int end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    return -1;
                }
                index = end + 2;
            }
            else
            {
                break;
            }
        }
        return index;
    }

    /// <param name="text">The JSON text.</param>
    /// <param name="strictFor">
    /// The type the text came from when it must be JSON: if it can't be read, a marker is written instead of the
    /// text. Null for text that may or may not be JSON: if it can't be read, it is sent as it is unless it holds
    /// something reading it would have looked for (a sensitive name, a <c>\u</c> escape, a marker). Text longer than
    /// <see cref="MaxJsonTextLength"/> or potentially over-depth is withheld either way.
    /// </param>
    /// <param name="nesting">How many levels of JSON held in strings this text is inside.</param>
    private string RedactJsonText(string text, Type? strictFor, int nesting)
        => RedactJsonText(text, strictFor, nesting, out _);

    private string RedactJsonText(string text, Type? strictFor, int nesting, out bool filtered)
    {
        filtered = false;
        if (AlreadyPrepared(text)) return text;
        if (text.Length > MaxJsonTextLength)
        {
            filtered = true;
            // Reading it takes many times its own size (a node for every "[]"), and sending it unread would skip
            // the rules that need it read: withheld.
            return Unformattable(strictFor ?? typeof(string));
        }

        JsonNode? node;
        try
        {
            // A byte order mark or a zero-width space before the JSON, which the reader doesn't skip.
            int lead = 0;
            while (lead < text.Length && IsSpace(text[lead]))
            {
                lead++;
            }
            node = JsonNode.Parse(lead == 0 ? text : text.Substring(lead), documentOptions: ParseOptions);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            if (strictFor is not null)
            {
                filtered = true;
                return Unformattable(strictFor);
            }
            // A depth error looks like any other parse failure. Allow shallow log prefixes and GUIDs,
            // but withhold text with enough opening brackets to have exceeded the parser's limit.
            int openings = 0;
            foreach (char c in text)
            {
                if (c is '[' or '{' && ++openings > MaxJsonDepth)
                {
                    filtered = true;
                    return Unformattable(typeof(string));
                }
            }
            filtered = MayHideSecret(text);
            return filtered ? Unformattable(typeof(string)) : text;
        }

        if (node is null)
        {
            return text; // the JSON literal null
        }
        if (FindJsonSecret(text) is { } secret)
        {
            filtered = true;
            return secret;
        }

        try
        {
            node = Redact(node, nesting, ref filtered)!;

            // Text that may not be JSON stays as it was unless something in it was redacted, or it could hide a
            // sensitive name where reading it doesn't look, such as in a comment: then it is written as read.
            if (strictFor is null && !filtered && !MayHideSensitiveName(text)) return text;
            string output = node?.ToJsonString(TextOptions) ?? "null";
            return filtered && node != null ? PreparedResult(output) : output;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Read but not redacted (duplicate names, say): withheld.
            filtered = true;
            return Unformattable(strictFor ?? typeof(string));
        }
    }

    /// <summary>
    /// Whether JSON text that isn't read could hold a sensitive name: one in plain sight, or any <c>\u</c>
    /// escape, which can spell one (<c>\u0070assword</c>).
    /// </summary>
    private bool MayHideSensitiveName(string text)
        => IsSensitiveName(text) || text.IndexOf("\\u", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <returns>The node to use: the same one, changed in place, or a replacement.</returns>
    private JsonNode? Redact(JsonNode? node, int nesting, ref bool changed, HashSet<string>? schemas = null)
    {
        switch (node)
        {
            case JsonObject obj:
                if (!RedactEntry(obj, nesting, ref changed, schemas))
                {
                    foreach (var key in obj.Select(pair => pair.Key).ToList())
                    {
                        if (IsSensitiveName(key))
                        {
                            Count("name");
                            obj[key] = RedactedValue;
                            changed = true;
                        }
                        else
                        {
                            RedactMember(obj, key, nesting, ref changed, schemas);
                        }
                    }
                }
                RedactNames(obj, nesting, ref changed, schemas);
                return obj;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    var item = array[i];
                    var redacted = Redact(item, nesting, ref changed, schemas);
                    if (!ReferenceEquals(item, redacted))
                    {
                        array[i] = redacted;
                    }
                }
                return array;
            case JsonValue value:
                // Inspect decoded strings (including Unicode escapes) and numeric
                // literals. Replacing a numeric match with a string keeps JSON valid.
                bool isString = value.TryGetValue(out string? decoded);
                var text = isString ? decoded! : value.ToJsonString(TextOptions);
                if (isString && AlreadyPrepared(text))
                {
                    // The surrounding object must carry the same protection on
                    // serialization, even if no other leaf needed a replacement.
                    changed = true;
                    return value;
                }
                string? redactedText = text;
                if (isString && LooksLikeJson(text))
                    redactedText = nesting >= MaxNestedJson ? Unformattable(typeof(string))
                        : RedactJsonText(text, strictFor: null, nesting + 1);
                redactedText = RedactPlain(redactedText);
                if (redactedText == text) return value;
                if (redactedText != null && schemas?.Contains(text) == true)
                    redactedText = LimitSchema(redactedText);
                changed = true;
                return JsonValue.Create(redactedText);
            default:
                return node;
        }
    }

    /// <summary>
    /// Redacts JSON held in the members' names (<c>{"{\"password\":\"…\"}": 0}</c>), keeping their order. A member
    /// whose name changed and could name a secret, or holds one of Super's markers anywhere (cut off, withheld), has
    /// its value withheld too, as a dictionary key's would.
    /// </summary>
    private void RedactNames(JsonObject obj, int nesting, ref bool changed, HashSet<string>? schemas)
    {
        Dictionary<string, string>? renamed = null;
        foreach (var pair in obj)
        {
            string name = pair.Key;
            if (AlreadyPrepared(name)) changed = true;
            if (LooksLikeJson(pair.Key))
            {
                name = nesting >= MaxNestedJson
                    ? Unformattable(typeof(string))
                    : RedactJsonText(pair.Key, strictFor: null, nesting + 1);
            }
            name = RedactPlain(name) ?? RedactedValue;
            if (schemas?.Contains(pair.Key) == true) name = LimitSchema(name);
            if (!string.Equals(name, pair.Key, StringComparison.Ordinal) ||
                (HoldsMarker(name) && !IsCutMarker(pair.Key, pair.Value)))
            {
                // Renamed, or written as it was but holding a marker (a cut-off or withheld part): judged below.
                (renamed ??= new Dictionary<string, string>(StringComparer.Ordinal))[pair.Key] = name;
            }
        }
        if (renamed is null)
        {
            return;
        }

        changed = true;
        var members = obj.ToList();
        obj.Clear();
        foreach (var (key, value) in members)
        {
            if (renamed.TryGetValue(key, out var name))
            {
                obj[name] = MayHideSensitiveName(key) || HoldsMarker(name) ? RedactedValue : value;
            }
            else
            {
                obj[key] = value;
            }
        }
    }

    private void RedactMember(JsonObject obj, string key, int nesting, ref bool changed, HashSet<string>? schemas)
    {
        var child = obj[key];
        var redacted = Redact(child, nesting, ref changed, schemas);
        if (!ReferenceEquals(child, redacted))
        {
            obj[key] = redacted;
        }
    }

    /// <summary>
    /// A named value: an object with a <c>Key</c> or <c>Name</c> label and a <c>Value</c>, the way key/value pairs,
    /// HTTP headers, cookies, settings and many APIs write one, also beside other members (<c>{key, value, type}</c>).
    /// The label is a name, and the value is redacted when a label is a sensitive name, or when a label couldn't
    /// be written whole or the object was cut by the limit on values (<see cref="TruncatedValue"/> as a member),
    /// which could have taken the label. The other members are checked by their own names.
    /// </summary>
    /// <returns>Whether the object was such a pair.</returns>
    private bool RedactEntry(JsonObject obj, int nesting, ref bool changed, HashSet<string>? schemas)
    {
        var valueKeys = new List<string>(1);
        var labels = new List<(string Key, bool Hides)>(2);
        foreach (var pair in obj)
        {
            if (pair.Key.Equals("Value", StringComparison.OrdinalIgnoreCase))
            {
                valueKeys.Add(pair.Key); // "Value" and "value" alike
            }
            else if ((pair.Key.Equals("Key", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                && pair.Value is not null)
            {
                // A label that is an object or a list ({"Name": "Authorization"} as a key) is judged by what it holds.
                labels.Add((pair.Key, LabelHides(pair.Value, nesting)));
            }
        }

        bool cut = obj.ContainsKey(TruncatedValue);
        if (valueKeys.Count == 0 || (labels.Count == 0 && !cut))
        {
            return false;
        }

        // A label that is JSON with an escaped name (\u0070assword) counts as naming a secret.
        bool redact = cut || valueKeys.Any(IsSensitiveName) || labels.Any(l => l.Hides);
        foreach (var key in obj.Select(pair => pair.Key).ToList())
        {
            if (valueKeys.Contains(key))
            {
                if (redact)
                {
                    Count("pair");
                    obj[key] = RedactedValue;
                    changed = true;
                }
                else
                {
                    RedactMember(obj, key, nesting, ref changed, schemas);
                }
            }
            else if (labels.Any(l => l.Key == key)
                ? !(key.Equals("Key", StringComparison.OrdinalIgnoreCase) && obj[key] is JsonValue) && IsSensitiveName(key)
                : IsSensitiveName(key))
            {
                // Text under "Key" labels every pair, but an object or list under it (a JSON Web Key, say) is a
                // sensitive name's value, withheld whole. A label under a configured name such as "name" is that
                // field's value.
                Count("name");
                obj[key] = RedactedValue;
                changed = true;
            }
            else
            {
                // The labels' own text decided the pair; JSON inside a label is checked too.
                RedactMember(obj, key, nesting, ref changed, schemas);
            }
        }
        return true;
    }

    /// <summary>
    /// Whether a label or key that is an object or a list could name a secret, or hide what it names: a member name
    /// or a string in it that may hide a sensitive name or holds a marker Super wrote (cut off or withheld), nothing
    /// readable in it at all (<c>{}</c>, <c>[]</c>), or more in it than 8 levels, 256 items or the walk's text to
    /// read (the label of each pair in a chain of pairs holds the rest of the chain). Its decoded text is judged, so
    /// characters that writing JSON escapes don't count as escapes.
    /// </summary>
    private bool LabelMayHideName(JsonNode label, int nesting = 0)
    {
        int items = 256;
        long characters = 2L * MaxLength + 4096;
        bool readable = false;
        try
        {
            return Hides(label, 0) || !readable;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return true;
        }

        bool Hides(JsonNode? node, int depth)
        {
            if (--items < 0 || depth > 8)
            {
                return true;
            }
            switch (node)
            {
                case JsonObject obj:
                    foreach (var pair in obj)
                    {
                        characters -= pair.Key.Length;
                        if (characters < 0 || TextMayHideSecret(pair.Key, nesting) || Hides(pair.Value, depth + 1))
                        {
                            return true;
                        }
                        readable = true;
                    }
                    return false;
                case JsonArray array:
                    foreach (var item in array)
                    {
                        if (Hides(item, depth + 1))
                        {
                            return true;
                        }
                    }
                    return false;
                case JsonValue value:
                    readable = true;
                    if (value.TryGetValue(out string? text))
                    {
                        characters -= text.Length;
                        return characters < 0 || TextMayHideSecret(text, nesting);
                    }
                    return false;
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// Whether text that isn't read as JSON could hold what reading it would redact: a sensitive name, a <c>\u</c>
    /// escape that could spell one, or a marker Super wrote (a pair's cut-off label, a cut object).
    /// </summary>
    private bool MayHideSecret(string text) => MayHideSensitiveName(text) || HoldsMarker(text);

    /// <summary>Whether JSON text holds a marker Super wrote for a value it cut off, withheld or redacted.</summary>
    private static bool HoldsMarker(string json)
        => json.IndexOf(TruncatedValue, StringComparison.Ordinal) >= 0
            || json.IndexOf("[unformattable:", StringComparison.Ordinal) >= 0
            || json.IndexOf("[redacted", StringComparison.Ordinal) >= 0;

    private string Limit(string text)
    {
        if (text.Length <= MaxLength)
        {
            return text;
        }

        int cut = CutAt(text, MaxLength);
        string limited = text.Substring(0, cut) + CutMarker(text.Length);
        Shortened.Add(limited, text.Length);
        return limited;
    }

    /// <summary>The end of a value that was cut, with the number of characters before.</summary>
    internal static string CutMarker(int length) => $"...[truncated, {length} chars]";

    private static readonly string[] Replacements = ["[redacted", "[hmac:", "[unformattable:", TruncatedValue[..^1]];

    // .NET allows a type name of 1,023 characters. The rest is for the text around it.
    private const int LongestReplacement = 1100;

    /// <summary>
    /// Where to cut a longer text, at <paramref name="end"/> or a little before. Half a surrogate pair is no
    /// character, and half a replacement such as <c>[hmac:...]</c> would look like the value itself.
    /// </summary>
    internal static int CutAt(string text, int end)
    {
        if (end <= 0) return 0;
        for (int i = end - 1; i >= Math.Max(0, end - LongestReplacement); i--)
        {
            if (text[i] == '[' && Array.Exists(Replacements, name => string.CompareOrdinal(text, i, name, 0, name.Length) == 0) &&
                !ClosesBefore(text, i, end)) return i;
        }
        return char.IsHighSurrogate(text[end - 1]) ? end - 1 : end;
    }

    // The name of an array type has brackets of its own, as in [redacted:Byte[]].
    private static bool ClosesBefore(string text, int start, int end)
    {
        for (int i = start, open = 0; i < end; i++)
        {
            if (text[i] == '[') open++;
            else if (text[i] == ']' && --open == 0) return true;
        }
        return false;
    }

    // By reference, because a caller's text can end like a marker.
    private static readonly ConditionalWeakTable<string, object> Shortened = new();

    /// <summary>The length before a policy cut this very string at <see cref="MaxLength"/>, otherwise null.</summary>
    internal static int? OriginalLength(string text) => Shortened.TryGetValue(text, out var length) ? (int)length : null;

    private Kind KindOf(Type type) => _kinds.GetOrAdd(type, Classify);

    private Kind Classify(Type type)
    {
        if (type == typeof(byte[])
            || (type.IsArray && type.GetElementType() == typeof(byte))
            || typeof(IEnumerable<byte>).IsAssignableFrom(type) // ArraySegment<byte>, List<byte>, a LINQ query over bytes
            || typeof(SecureString).IsAssignableFrom(type)
            || typeof(ICredentials).IsAssignableFrom(type)
            || typeof(X509Certificate).IsAssignableFrom(type)
            || typeof(Stream).IsAssignableFrom(type)
            || typeof(Delegate).IsAssignableFrom(type)
            || NamedSensitive(type))
        {
            return Kind.Sensitive;
        }

        if (typeof(Task).IsAssignableFrom(type)
            || typeof(IAsyncResult).IsAssignableFrom(type)
            || type == typeof(ValueTask)
            || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>))
            || DerivesFromGeneric(type, typeof(Lazy<>))
            || typeof(TextReader).IsAssignableFrom(type)
            || typeof(TextWriter).IsAssignableFrom(type)
            || typeof(WaitHandle).IsAssignableFrom(type)
            || typeof(IQueryable).IsAssignableFrom(type)
            || typeof(Thread).IsAssignableFrom(type)
            || typeof(System.Diagnostics.Process).IsAssignableFrom(type)
            || type == typeof(CancellationToken))
        {
            return Kind.Opaque;
        }
        if (typeof(DataTable).IsAssignableFrom(type))
        {
            return Kind.DataTable;
        }
        if (typeof(DataRow).IsAssignableFrom(type))
        {
            return Kind.DataRow;
        }
        if (typeof(DataSet).IsAssignableFrom(type))
        {
            return Kind.DataSet;
        }
        if (typeof(Exception).IsAssignableFrom(type))
        {
            return Kind.Exception;
        }
        if (DerivesFrom(type, "Newtonsoft.Json.Linq.JToken"))
        {
            return Kind.JToken;
        }
        if (typeof(ITuple).IsAssignableFrom(type))
        {
            return Kind.Tuple;
        }
        if (type == typeof(DictionaryEntry)
            || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            || IsRecord(type)
            || IsAnonymous(type))
        {
            return Kind.Members;
        }
        return Kind.Other;
    }

    private static bool DerivesFromGeneric(Type type, Type definition)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == definition)
            {
                return true;
            }
        }
        return false;
    }

    private static bool DerivesFrom(Type type, string fullName)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.FullName == fullName)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A record class or struct: the compiler gives it a <c>bool PrintMembers(StringBuilder)</c>.</summary>
    private static bool IsRecord(Type type)
        => type.GetMethod(
                "PrintMembers",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                new[] { typeof(StringBuilder) },
                modifiers: null) is { } method
            && method.ReturnType == typeof(bool);

    /// <summary>A C# (<c>&lt;&gt;f__AnonymousType</c>) or VB (<c>VB$AnonymousType</c>) anonymous type.</summary>
    private static bool IsAnonymous(Type type)
        => type.Name.Contains("AnonymousType", StringComparison.Ordinal)
            && (type.Name.StartsWith("<>", StringComparison.Ordinal) || type.Name.StartsWith("VB$", StringComparison.Ordinal));

    private bool NamedSensitive(Type type)
    {
        if (_typeNames.Count == 0)
        {
            return false;
        }

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (IsNamed(t))
            {
                return true;
            }
        }
        return type.GetInterfaces().Any(IsNamed);
    }

    /// <summary>Whether a type has a configured name: its full name, or a generic type's definition's (<c>Ns.Envelope`1</c>).</summary>
    private bool IsNamed(Type type)
        => (type.FullName is { } name && _typeNames.Contains(name))
            || (type.IsGenericType && type.GetGenericTypeDefinition().FullName is { } open && _typeNames.Contains(open));

    private static IEnumerable<string> Clean(IEnumerable<string>? values)
        => values is null
            ? Enumerable.Empty<string>()
            : values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim());

    /// <summary>The Newtonsoft members a token is searched with, by name: Super doesn't reference Newtonsoft.</summary>
    private sealed class TokenMembers
    {
        public TokenMembers(Type type)
        {
            Value = DerivesFrom(type, "Newtonsoft.Json.Linq.JValue") ? type.GetProperty("Value", typeof(object)) : null;
            Children = type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "Children" && !m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            DeepClone = type.GetMethod("DeepClone", BindingFlags.Instance | BindingFlags.Public, binder: null, Type.EmptyTypes, modifiers: null);
            Name = DerivesFrom(type, "Newtonsoft.Json.Linq.JProperty") ? type.GetProperty("Name", typeof(string)) : null;
            Replace = type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "Replace" && m.GetParameters().Length == 1);
            MarkerValue = type.Assembly.GetType("Newtonsoft.Json.Linq.JValue")?.GetConstructor(new[] { typeof(string) });
        }

        /// <summary>A JValue's <c>Value</c>; null for a token that holds other tokens.</summary>
        public PropertyInfo? Value { get; }

        public MethodInfo? Children { get; }

        public MethodInfo? DeepClone { get; }

        /// <summary>A JProperty's <c>Name</c>; null for other tokens.</summary>
        public PropertyInfo? Name { get; }

        /// <summary><c>JToken.Replace</c>, which puts another token in this one's place.</summary>
        public MethodInfo? Replace { get; }

        /// <summary>The <c>JValue(string)</c> constructor, for a token's marker.</summary>
        public ConstructorInfo? MarkerValue { get; }
    }
}

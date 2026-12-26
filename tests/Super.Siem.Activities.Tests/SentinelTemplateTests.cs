using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>
/// The columns, the Azure template, the queries and the guide name the same things. CI also compiles the template with Bicep.
/// Nothing here runs a query. The checks know the names in it and not the rules of the language.
/// </summary>
public sealed class SentinelTemplateTests
{
    private static readonly string Guide = File.ReadAllText(Path.Combine(Root, "sentinel.md")).ReplaceLineEndings("\n");
    private static readonly string Template = Read("main.bicep");

    private static string Read(string name) => File.ReadAllText(Path.Combine(Root, "sentinel", name)).ReplaceLineEndings("\n");

    // A new field of the envelope fails here until columns.json has a column for it.
    [Fact]
    public void EveryFieldOfTheSchemaHasOneTypedColumn()
    {
        var schema = JsonNode.Parse(Schema)!.AsObject();
        var fields = SentinelRow.Columns.Where(column => !column.Field.EndsWith('*')).ToArray();
        Assert.Equal(schema["properties"]!.AsObject().Select(field => field.Key).Order(StringComparer.Ordinal), fields.Select(column => column.Field).Order(StringComparer.Ordinal));
        Assert.All(fields, column =>
        {
            var type = schema["properties"]![column.Field]!;
            while (type["$ref"] is { } reference) type = schema["$defs"]![((string)reference!).Split('/')[^1]]!;
            string text = type.ToJsonString();
            // A field that is there only to say yes has the constant true and no type.
            Assert.Equal(((string?)type["type"] ?? type["const"]?.GetValueKind().ToString()) switch
            {
                "integer" => "long",
                "number" => "real",
                "boolean" or "True" => "boolean",
                // A date and time in the pattern of the schema.
                _ => text.Contains("T\\\\d") || text.Contains("date-time") ? "datetime" : "string"
            }, column.Type);
        });
        Assert.Equal([TelemetryConventions.ArgumentPrefix + "*", TelemetryConventions.PropertyPrefix + "*", "*"],
            SentinelRow.Columns.Where(column => column.Field.EndsWith('*')).Select(column => column.Field));
        Assert.All(SentinelRow.Columns.Where(column => column.Field.EndsWith('*')), column => Assert.Equal("dynamic", column.Type));
    }

    // https://learn.microsoft.com/azure/azure-monitor/logs/create-custom-table
    [Fact]
    public void TheColumnsFollowTheRulesOfAzureMonitor()
    {
        string[] reserved = ["_ResourceId", "id", "_SubscriptionId", "TenantId", "Type", "UniqueId", "Title", "TimeGenerated"];
        Assert.Equal(SentinelRow.Columns.Count, SentinelRow.Columns.Select(column => column.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(SentinelRow.Columns, column =>
        {
            Assert.Matches(@"\A[A-Za-z][A-Za-z0-9_]{0,44}\z", column.Name);
            Assert.DoesNotContain(column.Name, reserved, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(column.Type, new[] { "string", "long", "real", "boolean", "datetime", "dynamic" });
        });
        Assert.InRange(SentinelRow.Columns.Count, 1, 299);
    }

    [Fact]
    public void TheTemplateTakesTheTableAndTheStreamFromTheSameList()
    {
        Assert.Contains("var columns = loadJsonContent('columns.json')", Template);
        Assert.Equal(2, Regex.Matches(Template, @"map\(columns, column => \{\s+name: column\.name\s+type: column\.type").Count);
        Assert.Contains("var table = 'SuperSecurity_CL'", Template);
        Assert.Contains("var stream = 'Custom-${table}'", Template);
        Assert.Equal("Custom-SuperSecurity_CL", SentinelSettings.DefaultStream);
        Assert.Contains("kind: 'Direct'", Template);
        Assert.Contains("transformKql: 'source | extend TimeGenerated = EventTime'", Template);
        // The one role assignment covers the rule and nothing above it.
        string role = Regex.Match(Template, @"resource senders .*?\n\}\]", RegexOptions.Singleline).Value;
        Assert.Contains("scope: rule\n", role);
        Assert.Contains("3913510d-42f4-4e42-8a64-420c390055eb", Template);
        Assert.Single(Regex.Matches(Template, "roleAssignments@"));
        // Without these the deployment would need an answer.
        Assert.Equal(["workspaceName"], Regex.Matches(Template, @"^param (\w+) \w+$", RegexOptions.Multiline).Select(match => match.Groups[1].Value));
    }

    // Azure sets the retention of a table to its default when a deployment leaves it out.
    // https://learn.microsoft.com/azure/azure-monitor/logs/data-retention-configure#configure-table-level-retention
    [Fact]
    public void ADeploymentCanKeepTheRetentionOfTheTable()
    {
        string events = Regex.Match(Template, @"^resource events .*?^\}", RegexOptions.Singleline | RegexOptions.Multiline).Value;
        string update = Guide[Guide.IndexOf("### Update the template")..Guide.IndexOf("### The address")];
        foreach (string name in new[] { "retentionInDays", "totalRetentionInDays" })
        {
            Assert.Contains($"\nparam {name} int = -1\n", Template);
            Assert.Contains($"\n    {name}: {name}\n", events);
            Assert.Contains($"`{name}`", update);
        }
        Assert.Contains("Leave out `createWorkspace=true`", update);
    }

    [Fact]
    public void TheGuideListsEveryColumnParameterAndOutput()
    {
        var rows = Regex.Matches(Guide, @"^\| `(\w+)` \| `(string|long|real|boolean|datetime|dynamic)` \| (.+) \|$", RegexOptions.Multiline)
            .Select(match => (Name: match.Groups[1].Value, Type: match.Groups[2].Value, Field: match.Groups[3].Value)).ToArray();
        Assert.Equal(new[] { ("TimeGenerated", "datetime") }.Concat(SentinelRow.Columns.Select(column => (column.Name, column.Type))), rows.Select(row => (row.Name, row.Type)));
        Assert.All(rows.Skip(1).Zip(SentinelRow.Columns), pair => Assert.StartsWith(pair.Second.Field switch
        {
            "*" => "Every other field",
            var field when field.EndsWith('*') => $"`{field[..^1].Replace("io.github.marius_bughiu.super.", "~.")}` plus",
            var field => $"`{field.Replace("io.github.marius_bughiu.super.", "~.")}`"
        }, pair.First.Field));

        string command = Regex.Match(Guide, "az deployment group create.*").Value;
        var parameters = Regex.Matches(Template, @"^param (\w+)", RegexOptions.Multiline).Select(match => match.Groups[1].Value).ToArray();
        Assert.All(Regex.Matches(command[command.IndexOf("--parameters")..], @"(\w+)=").Select(match => match.Groups[1].Value), name => Assert.Contains(name, parameters));
        Assert.All(parameters, name => Assert.Contains(name + (name is "ruleName" ? "`" : "="), Guide));
        // Every other parameter has a default. The outputs name the variables of the first example.
        Assert.Equal(["ENDPOINT", "RULE_ID", "STREAM"], Regex.Matches(Template, @"Value of SUPER_SIEM_SENTINEL_(\w+)\.").Select(match => match.Groups[1].Value));
        Assert.Contains("--template-file main.bicep", command);
    }

    private static readonly string[] Files = ["SuperSecurity", "vimAuditEventSuperActivities", "vimAgentEventSuperActivities"];

    private static readonly HashSet<string> Words =
    [
        "where", "extend", "project", "summarize", "by", "source", "in", "and", "or", "not", "startswith", "has_any", "iff", "case", "isnull", "isnotempty", "isempty",
        "contains", "has_any_ipv4_prefix", "array_length", "tostring", "int", "dynamic", "null", "coalesce", "bag_pack", "arg_min", "count", "sum", "ago", "order", "desc", "false"
    ];

    private static Dictionary<string, string[]> Functions() =>
        Regex.Matches(Template, @"\{ name: '(\w+)', parameters: (\w+|'[^']*')").ToDictionary(match => match.Groups[1].Value, match =>
        {
            string value = match.Groups[2].Value;
            if (value[0] != '\'') value = Regex.Match(Template, $"var {value} = ('[^']*')").Groups[1].Value;
            return Regex.Matches(value, @"(\w+):(datetime|dynamic|string|bool)=").Select(name => name.Groups[1].Value).ToArray();
        });

    /// <summary>The names in a query without its texts, comments and members of an object, and whether an equals sign follows.</summary>
    private static IEnumerable<(string Name, bool Defined)> Names(string query) =>
        Regex.Matches(Regex.Replace(query, "//.*|\"[^\"]*\"", " "), @"(?<![\w.])(?<name>[A-Za-z_]\w*)(?<set>\s*=(?![=~>]))?")
            .Select(match => (match.Groups["name"].Value, match.Groups["set"].Success));

    [Fact]
    public void TheQueriesUseOnlyColumnsAndNamesThatExist()
    {
        var functions = Functions();
        Assert.Equal(["SuperSecurity", .. new[] { "Audit", "Agent" }.SelectMany(schema => new[] { $"vim{schema}EventSuperActivities", $"ASim{schema}EventSuperActivities" })], functions.Keys);
        var inputs = Files.ToDictionary(name => name, name => (Query: Read($"parsers/{name}.kql"), Parameters: functions[name]));
        foreach (Match block in Regex.Matches(Guide, "```kusto\n(.*?)\n *```", RegexOptions.Singleline)) inputs["guide " + block.Index] = (block.Groups[1].Value, []);
        Assert.Equal(8, inputs.Count);

        foreach (var (name, (query, parameters)) in inputs)
        {
            var known = Words.Concat(SentinelRow.Columns.Select(column => column.Name)).Concat(["SuperSecurity_CL", "TimeGenerated", "_BilledSize", "_ItemId"]).Concat(parameters)
                .Concat(name.StartsWith("guide") ? functions.Keys : []).ToHashSet();
            // The arguments of a call have the names of the caller. AParserTakesTheFiltersOfItsSchema checks them.
            if (name.StartsWith("guide") && query.StartsWith("vim")) known.UnionWith(functions[query.Split('(')[0]]);
            foreach (var (word, defined) in Names(query))
            {
                Assert.True(defined || known.Contains(word), $"{name} uses {word}, which nothing defines.");
                known.Add(word);
            }
            foreach (var (open, close) in new[] { ('(', ')'), ('[', ']') }) Assert.Equal(query.Count(c => c == open), query.Count(c => c == close));
        }
    }

    // A filter behind the summarize would read the whole table first.
    // https://learn.microsoft.com/azure/azure-monitor/logs/query-optimization#make-sure-all-subqueries-have-the-timegenerated-filter
    [Fact]
    public void TheQueryWithoutDuplicatesFiltersByTimeFirst()
    {
        Assert.Equal(["starttime", "endtime"], Functions()["SuperSecurity"]);
        string[] steps = [.. Read("parsers/SuperSecurity.kql").Split('\n').Where(line => line.StartsWith('|'))];
        Assert.Equal("| where (isnull(starttime) or TimeGenerated >= starttime) and (isnull(endtime) or TimeGenerated <= endtime)", steps[0]);
        Assert.StartsWith("| summarize arg_min(TimeGenerated, *) by EventId", steps[1]);
        Assert.Contains(steps[0], Read("parsers/vimAuditEventSuperActivities.kql"));
        Assert.Contains(steps[0], Read("parsers/vimAgentEventSuperActivities.kql"));

        // Kusto documents a call without parentheses only for a function without parameters.
        string[] calls = [.. Regex.Matches(Guide, "```kusto\n(.*?)\n *```", RegexOptions.Singleline).Select(match => match.Groups[1].Value.Trim())
            .Where(query => Regex.IsMatch(query, @"\bSuperSecurity\b"))];
        Assert.Equal(2, calls.Length);
        Assert.All(calls, query =>
        {
            Assert.StartsWith("SuperSecurity(starttime=", query);
            Assert.DoesNotContain("TimeGenerated", query);
        });
    }

    // https://learn.microsoft.com/azure/sentinel/normalization-manage-parsers lists the call for each schema.
    [Theory]
    [InlineData("Audit", "starttime endtime srcipaddr_has_any_prefix actorusername_has_any operation_has_any eventtype_in eventresult object_has_any newvalue_has_any")]
    [InlineData("Agent", "starttime endtime agentid_has_any agentname_has_any username_has_any")]
    public void AParserTakesTheFiltersOfItsSchema(string schema, string filters)
    {
        var functions = Functions();
        string name = $"vim{schema}EventSuperActivities";
        string[] expected = [.. filters.Split(' '), "disabled", "pack"];
        Assert.Equal(expected, functions[name]);
        Assert.Equal(["disabled", "pack"], functions[$"ASim{schema}EventSuperActivities"]);
        Assert.Contains($"query: '{name}(disabled=disabled, pack=pack)'", Template);
        // Each parameter has an effect, and the guide passes each one on.
        string query = Read($"parsers/{name}.kql");
        Assert.All(expected, filter => Assert.Contains(Names(query), word => word.Name == filter));
        Assert.Contains($"{name}({string.Join(", ", expected.Select(filter => $"{filter}={(filter == "disabled" ? "false" : filter)}"))})", Guide);
    }

    // The schema of agents calls EventType and EventUid optional, and Microsoft's test of a parser wants both.
    // https://github.com/Azure/Azure-Sentinel/blob/master/ASIM/dev/ASimTester/ASimTester.csv
    [Theory]
    [InlineData("Audit", "EventCount EventStartTime EventEndTime EventType EventUid EventResult EventProduct EventVendor EventSchema EventSchemaVersion Dvc Operation Object ObjectType ActorUsernameType")]
    [InlineData("Agent", "EventCount EventStartTime EventEndTime EventType EventUid EventProduct EventVendor EventSchema EventSchemaVersion ActorUsernameType")]
    public void AParserReturnsTheMandatoryFieldsOfItsSchema(string schema, string mandatory)
    {
        string query = Read($"parsers/vim{schema}EventSuperActivities.kql");
        string[] result = [.. query[(query.LastIndexOf("| project ") + 10)..].Split(',').Select(field => field.Split('=')[0].Trim())];
        Assert.All(mandatory.Split(' '), field => Assert.Contains(field, result));
        Assert.Contains($"EventSchema = \"{schema}Event\"", query);
        Assert.Contains("TimeGenerated", result);
        Assert.Contains("EventUid = _ItemId,", query);
        // ASIM translates each record on its own.
        Assert.DoesNotContain("summarize", query);
    }

    [Fact]
    public void TheGuideSaysForEveryEventWhetherItHasASchema()
    {
        string section = Guide[Guide.IndexOf("### ASIM parsers")..Guide.IndexOf("`EventResult` follows")];
        var listed = Regex.Matches(section, "^\\| (`[a-z._]+`(?:, `[a-z._]+`)*) \\|", RegexOptions.Multiline)
            .SelectMany(match => match.Groups[1].Value.Split(", ").Select(name => name.Trim('`'))).ToArray();
        // Only super guard and the audit trail write these, to their own files.
        string[] files = ["agent.command", "activity.fault", "job.provenance", "audit.started", "audit.gap", "audit.checkpoint", "evidence.sealed", "evidence.attached"];
        var events = JsonNode.Parse(Schema)!["properties"]![SecurityRecord.Name]!["examples"]!.AsArray().Select(name => (string)name!).ToArray();
        Assert.Empty(files.Except(events));
        Assert.Equal(events.Except(files).Order(), listed.Order());
        string audit = Read("parsers/vimAuditEventSuperActivities.kql");
        var mapped = Regex.Matches(Regex.Match(audit, @"EventName in \(([^)]*)\)").Groups[1].Value, "\"([^\"]+)\"").Select(match => match.Groups[1].Value);
        string table = section[..section.IndexOf("The other events have no schema")];
        Assert.All(mapped, name => Assert.Contains($"`{name}`", table));
        Assert.All(listed.Where(name => table.Contains($"`{name}`") && name != "ai.call"), name => Assert.Contains(name, mapped));
    }
}

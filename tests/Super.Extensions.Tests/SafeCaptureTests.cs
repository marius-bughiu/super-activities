using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Collections;
using System.Data;
using System.Net;
using System.Reflection;
using System.Security;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Newtonsoft.Json.Linq;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

/// <summary>
/// DP-01: captured argument values and Track Event properties never carry secrets, honour the project's
/// excludedLoggedData and Private, are inputs only by default, and are cut when long.
/// </summary>
public sealed class SafeCaptureTests : IDisposable
{
    internal const string Secret = "s3cret-value";

    private readonly List<string> _directories = new();

    public SafeCaptureTests()
    {
        SuperExtensions.Clear();
        AttachStatusStore.Last = null;
        CapturePolicy.SelfHostedProjectDirectory = () => null;
    }

    public void Dispose()
    {
        SuperExtensions.Clear();
        AttachStatusStore.Last = null;
        CapturePolicy.SelfHostedProjectDirectory = () => null;
        foreach (var directory in _directories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    // ---------- the formatter

    [Fact]
    public void Format_RedactsSecretsByType_EvenWithoutAName()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("[redacted:NetworkCredential]", redaction.Format(new NetworkCredential("user", Secret)));
        Assert.Equal("[redacted:SecureString]", redaction.Format(SecureText(Secret)));
        Assert.Equal("[redacted:Byte[]]", redaction.Format(new byte[] { 1, 2, 3 }));
        Assert.Equal("[redacted:MemoryStream]", redaction.Format(new MemoryStream(new byte[] { 1 })));
        Assert.Equal("[redacted:Func`1]", redaction.Format(new Func<string>(() => Secret)));
        Assert.True(redaction.IsSensitiveType(typeof(System.Security.Cryptography.X509Certificates.X509Certificate2)));
        Assert.True(redaction.IsSensitiveType(typeof(CredentialCache)));
        Assert.False(redaction.IsSensitiveType(typeof(string)));
    }

    [Theory]
    [InlineData("Password", true)]
    [InlineData("ApiKey", true)]
    [InlineData("clientSecret", true)]
    [InlineData("AccessToken", true)]
    [InlineData("Authorization", true)]
    [InlineData("SetCookie", true)]
    [InlineData("UserCredential", true)]
    [InlineData("pwd", true)]
    [InlineData("Message", false)]
    [InlineData("Text", false)]
    [InlineData("", false)]
    public void IsSensitiveName_MatchesTheDefaultFragments_CaseIgnored(string name, bool sensitive)
        => Assert.Equal(sensitive, ValueRedaction.Default.IsSensitiveName(name));

    [Fact]
    public void Format_ReducesTablesToTheirShape_WithoutCellValues()
    {
        var table = Orders();
        var redaction = ValueRedaction.Default;

        Assert.Equal("DataTable(rows: 2; columns: Name:String, Amount:Decimal)", redaction.Format(table));
        Assert.Equal("DataRow(columns: Name:String, Amount:Decimal)", redaction.Format(table.Rows[0]));
        var set = new DataSet();
        set.Tables.Add(table);
        Assert.Equal("DataSet(tables: Orders(rows: 2))", redaction.Format(set));
        Assert.DoesNotContain(Secret, redaction.Serialize(table));
        Assert.DoesNotContain(Secret, redaction.Serialize(table.Rows[1]));
    }

    [Fact]
    public void Format_WritesExceptionsAsTypeAndMessage_AndDatesAsIso8601()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("System.InvalidOperationException: boom", redaction.Format(new InvalidOperationException("boom")));
        Assert.Equal("2026-12-16T10:30:00.0000000Z", redaction.Format(new DateTime(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc)));
        Assert.Equal("2026-12-16T10:30:00.0000000+02:00", redaction.Format(new DateTimeOffset(2026, 12, 16, 10, 30, 0, TimeSpan.FromHours(2))));
        Assert.Equal("42", redaction.Format(42));
        Assert.Equal("1.5", redaction.Format(1.5m));
    }

    [Fact]
    public void Format_RedactsSensitiveKeysInJson_FromNewtonsoftAndSystemTextJson()
    {
        var redaction = ValueRedaction.Default;
        var payload = JObject.Parse($"{{\"user\":\"ana\",\"apiKey\":\"{Secret}\",\"nested\":{{\"Password\":\"{Secret}\",\"items\":[{{\"token\":\"{Secret}\"}}]}}}}");

        string written = redaction.Format(payload);

        Assert.DoesNotContain(Secret, written);
        Assert.Contains("\"user\":\"ana\"", written);
        Assert.Contains("\"apiKey\":\"[redacted]\"", written);
        Assert.Contains("\"Password\":\"[redacted]\"", written);
        Assert.Contains("\"token\":\"[redacted]\"", written);
        Assert.DoesNotContain(Secret, redaction.Format(System.Text.Json.Nodes.JsonNode.Parse(payload.ToString())));
        Assert.Equal("plain", redaction.Format(new JValue("plain")));
    }

    [Fact]
    public void Serialize_RedactsSecretsInsideObjects_ByTypeAndByName()
    {
        var redaction = ValueRedaction.Default;
        var value = new Dictionary<string, object?>
        {
            ["user"] = "ana",
            ["login"] = new NetworkCredential("ana", Secret),
            ["pin"] = SecureText(Secret),
            ["clientSecret"] = Secret,
            ["orders"] = Orders(),
            ["error"] = new InvalidOperationException("boom"),
            ["deeper"] = new { Note = "ok", Token = Secret, Raw = new byte[] { 1, 2 } },
        };

        string written = redaction.Serialize(value);

        Assert.DoesNotContain(Secret, written);
        Assert.Contains("\"user\":\"ana\"", written);
        Assert.Contains("\"login\":\"[redacted:NetworkCredential]\"", written);
        Assert.Contains("\"pin\":\"[redacted:SecureString]\"", written);
        Assert.Contains("\"clientSecret\":\"[redacted]\"", written);
        Assert.Contains("\"orders\":\"DataTable(rows: 2; columns: Name:String, Amount:Decimal)\"", written);
        Assert.Contains("\"error\":\"System.InvalidOperationException: boom\"", written);
        Assert.Contains("\"Token\":\"[redacted]\"", written);
        Assert.Contains("\"Raw\":\"[redacted:Byte[]]\"", written);
    }

    [Fact]
    public void Format_NeverReadsTheMembersOfAnUnknownObject()
    {
        var value = new ThrowingGetter();

        Assert.Equal(nameof(ThrowingGetter), ValueRedaction.Default.Format(value));
        Assert.Equal(0, value.Reads);
    }

    [Fact]
    public void Format_ContainsAThrowingToString_AndSerializeSurvivesCycles()
    {
        Assert.Equal("[unformattable:ThrowingToString]", ValueRedaction.Default.Format(new ThrowingToString()));

        var node = new Node { Name = "a" };
        node.Next = node;
        Assert.Equal("{\"Name\":\"a\",\"Next\":\"[unformattable:Node]\"}", ValueRedaction.Default.Serialize(node));
    }

    [Fact]
    public void Format_CutsLongValues_AndMarksThem()
    {
        var redaction = new ValueRedaction(maxLength: 10);

        Assert.Equal("0123456789...[truncated, 15 chars]", redaction.Format("0123456789ABCDE"));
        Assert.Equal("0123456789", redaction.Format("0123456789"));
        Assert.Equal(ValueRedaction.DefaultMaxLength, new ValueRedaction(maxLength: 0).MaxLength);
        string emoji = new string('a', 9) + "\U0001F600";
        Assert.Equal(new string('a', 9) + "...[truncated, 11 chars]", redaction.Format(emoji));
    }

    [Fact]
    public void FromSettings_AddsNamesAndTypes_AndKeepsTheDefaults()
    {
        var settings = new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveNames] = "iban; ssn , ",
            [SuperExtensionsSettingKeys.SensitiveTypes] = typeof(Node).FullName!,
            [SuperExtensionsSettingKeys.MaxValueLength] = 64,
        });

        var redaction = ValueRedaction.FromSettings(settings);

        Assert.True(redaction.IsSensitiveName("CustomerIban"));
        Assert.True(redaction.IsSensitiveName("ssn"));
        Assert.True(redaction.IsSensitiveName("Password"));
        Assert.True(redaction.IsSensitiveType(typeof(Node)));
        Assert.True(redaction.IsSensitiveType(typeof(SecureString)));
        Assert.Equal(64, redaction.MaxLength);
        Assert.Same(ValueRedaction.Default, ValueRedaction.FromSettings(null));
        Assert.Same(ValueRedaction.Default, ValueRedaction.FromSettings(new DictionarySettingsReader(new())));
    }

    [Fact]
    public void Format_RedactsJsonHeldInStrings_AndSendsOtherTextAsItIs()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"grant_type\":\"client_credentials\",\"client_secret\":\"[redacted]\"}",
            redaction.Format($"{{ \"grant_type\": \"client_credentials\", \"client_secret\": \"{Secret}\" }}"));
        Assert.Equal("[{\"user\":\"ana\",\"password\":\"[redacted]\"}]", redaction.Format($"[{{\"user\":\"ana\",\"password\":\"{Secret}\"}}]"));
        Assert.Equal("{ \"pretty\": true }", redaction.Format("{ \"pretty\": true }")); // nothing redacted: sent as it was
        Assert.Equal("[INFO] reset for ana]", redaction.Format("[INFO] reset for ana]"));
        Assert.Equal("{\"a\":\"{\\\"token\\\":\\\"[redacted]\\\"}\"}",
            redaction.Format($"{{\"a\":\"{{\\\"token\\\":\\\"{Secret}\\\"}}\"}}")); // JSON in a string in JSON
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Body = $"{{\"password\":\"{Secret}\"}}" }));
        Assert.Equal("{\"city\":\"Zürich\",\"note\":\"a&b<c>'+\",\"token\":\"[redacted]\"}",
            redaction.Format($"{{\"city\":\"Zürich\",\"note\":\"a&b<c>'+\",\"token\":\"{Secret}\"}}"));
    }

    [Fact]
    public void Format_WritesRecordsAnonymousTypesAndPairs_AsRedactedJson_AndTuplesAsTheirTypes()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"ClientId\":\"app\",\"ClientSecret\":\"[redacted]\"}", redaction.Format(new ApiAuth("app", Secret)));
        Assert.Equal("{\"User\":\"ana\",\"Password\":\"[redacted]\"}", redaction.Format(new LoginPair("ana", Secret)));
        Assert.Equal("{\"User\":\"ana\",\"Password\":\"[redacted]\"}", redaction.Format(new { User = "ana", Password = Secret }));
        Assert.Equal("{\"Key\":\"Password\",\"Value\":\"[redacted]\"}", redaction.Format(new KeyValuePair<string, string>("Password", Secret)));
        Assert.Equal("{\"Key\":\"Customer\",\"Value\":\"Acme\"}", redaction.Format(new KeyValuePair<string, string>("Customer", "Acme")));
        Assert.Equal("{\"Key\":\"ApiKey\",\"Value\":\"[redacted]\"}", redaction.Format(new DictionaryEntry("ApiKey", Secret)));
        Assert.Equal("ValueTuple(String, String)", redaction.Format(("ana", Secret)));
        Assert.Equal("Tuple(String, String)", redaction.Format(Tuple.Create("ana", Secret)));
        Assert.Equal("{\"Pair\":\"ValueTuple(String, String)\",\"Old\":\"Tuple(String, String)\"}",
            redaction.Serialize(new { Pair = ("ana", Secret), Old = Tuple.Create("ana", Secret) }));
        Assert.Equal("{\"Login\":\"[redacted:NetworkCredential]\",\"Note\":\"ok\"}",
            redaction.Format(new { Login = new NetworkCredential("ana", Secret), Note = "ok" }));
    }

    [Fact]
    public void Serialize_RedactsTheValueOfANamedEntry_AndSerializesStructs()
    {
        var redaction = ValueRedaction.Default;
        var headers = new List<KeyValuePair<string, string>> { new("Authorization", "Bearer " + Secret), new("Accept", "application/json") };

        Assert.Equal("[{\"Key\":\"Authorization\",\"Value\":\"[redacted]\"},{\"Key\":\"Accept\",\"Value\":\"application/json\"}]",
            redaction.Serialize(headers));
        Assert.Equal("[{\"name\":\"x-api-key\",\"value\":\"[redacted]\"},{\"name\":\"region\",\"value\":\"eu\"}]",
            redaction.Serialize(new[] { new { name = "x-api-key", value = Secret }, new { name = "region", value = "eu" } }));
        Assert.Equal("{\"User\":\"ana\",\"Password\":\"[redacted]\"}", redaction.Serialize(new PlainLogin { User = "ana", Password = Secret }));
        Assert.Equal("42", redaction.Serialize(42));
        Assert.Equal("00:01:30", redaction.Serialize(TimeSpan.FromSeconds(90)));
    }

    [Fact]
    public void Format_ChecksNewtonsoftJson_AndWithholdsWhatItCantRead()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"password\":\"[redacted]\"}", redaction.Format(new JProperty("password", Secret)));
        Assert.Equal("{\"user\":\"ana\"}", redaction.Format(new JProperty("user", "ana")));
        var unreadable = new JObject { ["password"] = Secret, ["later"] = JValue.CreateUndefined() };
        Assert.Equal("[unformattable:JObject]", redaction.Format(unreadable));
        Assert.Equal("{\"token\":\"[redacted]\"}", redaction.Format(new JValue($"{{\"token\":\"{Secret}\"}}")));
    }

    [Fact]
    public void Format_ReadsJsonAsPeopleWriteIt_AndWithholdsUnreadableJsonThatContainsASensitiveName()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"password\":\"[redacted]\"}", redaction.Format($"{{\"password\":\"{Secret}\",}}")); // trailing comma
        Assert.Equal("{\"user\":\"ana\",\"token\":\"[redacted]\"}", redaction.Format($"{{\"user\":\"ana\" /* note */, \"token\":\"{Secret}\"}}"));
        Assert.Equal("[unformattable:String]", redaction.Format($"{{'password': '{Secret}'}}"));
        Assert.Equal("[unformattable:String]", redaction.Format($"{{ User = ana, Password = {Secret} }}"));
        Assert.Equal("[unformattable:String]", redaction.Format(new string('[', 70) + $"\"password\",\"{Secret}\"" + new string(']', 70)));
        string deepPlain = new string('[', 70) + "1" + new string(']', 70);
        Assert.Equal("[unformattable:String]", redaction.Format(deepPlain)); // too deep to inspect
        Assert.Equal("{6F9619FF-8B86-D011-B42D-00C04FC964FF}", redaction.Format("{6F9619FF-8B86-D011-B42D-00C04FC964FF}"));
        Assert.Equal("[2026-12-16] Started [job 5]", redaction.Format("[2026-12-16] Started [job 5]"));
        Assert.Equal("[redacted:NetworkCredential]", redaction.Format("[redacted:NetworkCredential]"));
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Body = $"{{'password': '{Secret}'}}" }));
    }

    [Fact]
    public void Format_RedactsSensitiveValuesInsideNewtonsoftJson_WithoutChangingTheWorkflowsToken()
    {
        var redaction = ValueRedaction.Default;
        var payload = new JObject
        {
            ["user"] = "ana",
            ["Raw"] = new JValue(new byte[] { 1, 2, 3 }),
            ["list"] = new JArray(new JValue(new byte[] { 4 }), "ok"),
        };

        Assert.Equal("{\"user\":\"ana\",\"Raw\":\"[redacted:Byte[]]\",\"list\":[\"[redacted:Byte[]]\",\"ok\"]}", redaction.Format(payload));
        Assert.Equal(JTokenType.Bytes, payload["Raw"]!.Type);
        Assert.Equal("[redacted:Byte[]]", redaction.Format(new JValue(new byte[] { 1 })));
        Assert.Equal("{\"Raw\":\"[redacted:Byte[]]\"}", redaction.Format(new JProperty("Raw", new byte[] { 1 })));
        string nested = redaction.Serialize(new { Payload = new JObject { ["Raw"] = new JValue(new byte[] { 1 }) } });
        Assert.DoesNotContain("AQ==", nested);
        Assert.Contains("[redacted:Byte[]]", nested);
    }

    [Fact]
    public void Serialize_RedactsSensitiveValues_WhateverTypeAMemberIsDeclaredAs()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"Raw\":\"[redacted:Byte[]]\"}", redaction.Serialize(new { Raw = (IEnumerable<byte>)new byte[] { 1, 2, 3 } }));
        Assert.Equal("{\"Raw\":\"[redacted:Byte[]]\"}", redaction.Format(new { Raw = (IReadOnlyList<byte>)new byte[] { 1, 2, 3 } }));
        Assert.Equal("{\"Data\":\"[redacted:MemoryStream]\"}", redaction.Serialize(new { Data = (IDisposable)new MemoryStream() }));
        Assert.Equal("{\"Login\":\"[redacted:NetworkCredential]\"}", redaction.Serialize(new { Login = (ICredentialsByHost)new NetworkCredential("ana", Secret) }));
        Assert.Equal("{\"Items\":[\"a\",\"b\"]}", redaction.Serialize(new { Items = (IEnumerable<string>)new List<string> { "a", "b" } }));
    }

    [Fact]
    public void ConfiguredSensitiveTypes_CoverStrings_Too()
    {
        var redaction = new ValueRedaction(sensitiveTypeNames: new[] { "System.String" });

        Assert.Equal("[redacted:String]", redaction.Serialize("confidential"));
        Assert.Equal("[redacted:String]", redaction.Format("confidential"));
        Assert.Equal("{\"Note\":\"[redacted:String]\"}", redaction.Serialize(new { Note = "confidential" }));
        Assert.Equal("[redacted:String]", redaction.Format(new JValue("confidential")));
    }

    [Fact]
    public void Serialize_MarksWhatCantBeRead_AndLogsTypesButNoMessage()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using var scope = new RuntimeScope(host);

        Assert.Equal("{\"Value\":\"[unformattable:String]\"}", ValueRedaction.Default.Serialize(new LeakyGetter()));
        Assert.Equal("[unformattable:BrokenList]", ValueRedaction.Default.Serialize(new BrokenList()));
        Assert.Equal("{\"Kind\":\"[unformattable:RuntimeType]\",\"Note\":\"ok\"}", ValueRedaction.Default.Serialize(new { Kind = typeof(string), Note = "ok" }));

        var messages = ((RecordingExecutorRuntime)(object)host).Messages;
        Assert.Contains(messages, m => m.Contains("could not JSON-serialize") && m.Contains("System.InvalidOperationException") && m.Contains("only its type was sent"));
        Assert.All(messages, m => Assert.DoesNotContain(Secret, m));
    }

    [Fact]
    public void Serialize_JudgesEveryValueByItsRuntimeType_EvenBehindAConcreteBaseClass()
    {
        var redaction = new ValueRedaction(sensitiveTypeNames: new[] { typeof(SensitiveDto).FullName! });

        Assert.Equal("{\"Data\":\"[redacted:SensitiveDto]\"}", redaction.Serialize(new { Data = (BaseDto)new SensitiveDto { Value = Secret } }));
        Assert.Equal("[\"[redacted:SensitiveDto]\",{\"Value\":\"ok\"}]",
            redaction.Serialize(new List<BaseDto> { new SensitiveDto { Value = Secret }, new BaseDto { Value = "ok" } }));
        dynamic expando = new System.Dynamic.ExpandoObject();
        expando.user = "ana";
        expando.token = Secret;
        Assert.Equal("{\"user\":\"ana\",\"token\":\"[redacted]\"}", redaction.Serialize((object)expando));
        Assert.Equal("{\"Name\":\"a\",\"Next\":{\"Name\":\"b\",\"Next\":\"[unformattable:Node]\"}}",
            redaction.Serialize(Cycle())); // a cycle is written as a marker
    }

    [Fact]
    public void Format_RedactsObjectsHeldInSystemTextJsonNodes()
    {
        var redaction = ValueRedaction.Default;
        var node = new System.Text.Json.Nodes.JsonObject
        {
            ["Raw"] = System.Text.Json.Nodes.JsonValue.Create(new byte[] { 1, 2, 3 }),
            ["Login"] = System.Text.Json.Nodes.JsonValue.Create(new NetworkCredential("ana", Secret)),
            ["user"] = "ana",
            ["nested"] = System.Text.Json.Nodes.JsonNode.Parse("{\"token\":\"x\",\"n\":1}"),
        };

        Assert.Equal("{\"Raw\":\"[redacted:Byte[]]\",\"Login\":\"[redacted:NetworkCredential]\",\"user\":\"ana\",\"nested\":{\"token\":\"[redacted]\",\"n\":1}}",
            redaction.Format(node));
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Payload = node }));
    }

    [Fact]
    public void Format_WithholdsCutOffJson_AndJsonWhoseNamesAreEscaped_WhenItCantBeRead()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("[unformattable:String]", redaction.Format($"{{\"password\":\"{Secret}\""));
        Assert.Equal("[unformattable:String]", redaction.Format($"[{{\"token\":\"{Secret}\""));
        Assert.Equal("{ \"user\": \"ana\"", redaction.Format("{ \"user\": \"ana\"")); // cut off, but no name to hide
        Assert.Equal("[unformattable:String]", redaction.Format($"{{\"\\u0070assword\":\"{Secret}\""));
        Assert.Equal("{\"password\":\"[redacted]\"}", redaction.Format($"{{\"\\u0070assword\":\"{Secret}\"}}")); // readable: decoded
        Assert.Equal("[INFO] reset", redaction.Format("[INFO] reset"));
    }

    [Fact]
    public void Format_ReplacesTokensOfASensitiveType_InsideNewtonsoftAndSystemTextJson()
    {
        var newtonsoft = new ValueRedaction(sensitiveTypeNames: new[] { "Newtonsoft.Json.Linq.JObject" });
        var inArray = new JArray(new JObject { ["data"] = Secret }, "ok");
        Assert.Equal("[\"[redacted:JObject]\",\"ok\"]", newtonsoft.Format(inArray));
        Assert.Equal("{\"payload\":\"[redacted:JObject]\"}", newtonsoft.Format(new JProperty("payload", new JObject { ["data"] = Secret })));
        Assert.Contains(Secret, inArray.ToString()); // the workflow's own token is left as it was

        var systemTextJson = new ValueRedaction(sensitiveTypeNames: new[] { typeof(JsonObject).FullName! });
        Assert.Equal("[\"[redacted:JsonObject]\",\"ok\"]", systemTextJson.Format(new JsonArray(new JsonObject { ["data"] = Secret }, "ok")));
        Assert.DoesNotContain(Secret, systemTextJson.Serialize(new { Body = new JsonArray(new JsonObject { ["data"] = Secret }) }));
    }

    [Fact]
    public void Serialize_CountsNullsAgainstTheLimitOnValues()
    {
        var nulls = new EndlessNulls();

        string text = new ValueRedaction(maxLength: 1_000_000).Serialize(new { Items = nulls });

        Assert.EndsWith(",\"[truncated]\"],\"[truncated]\":\"[truncated]\"}", text); // the cut object is marked
        Assert.InRange(nulls.Read, 9_000, 10_001);
    }

    [Fact]
    public void FormatAndSerialize_WalkRecordStructsThatAreFormattable()
    {
        var price = new Price(1.5m, "EUR", Secret);

        Assert.Equal("{\"Amount\":1.5,\"Currency\":\"EUR\",\"ApiKey\":\"[redacted]\"}", ValueRedaction.Default.Format(price));
        Assert.Equal("{\"Price\":{\"Amount\":1.5,\"Currency\":\"EUR\",\"ApiKey\":\"[redacted]\"}}", ValueRedaction.Default.Serialize(new { Price = price }));
    }

    [Fact]
    public void Serialize_JudgesDictionaryKeysLikeValues()
    {
        var redaction = new ValueRedaction(sensitiveTypeNames: new[] { typeof(BadgeId).FullName! });

        Assert.Equal("{\"[redacted:BadgeId]\":\"[redacted]\"}", redaction.Serialize(new Dictionary<BadgeId, int> { [new BadgeId()] = 1 }));
        Assert.Equal("{\"[redacted:Byte[]]\":\"[redacted]\"}", redaction.Serialize(new Hashtable { [new byte[] { 1 }] = "x" }));
        string jsonKey = redaction.Serialize(new Dictionary<string, int> { [$"{{\"token\":\"{Secret}\"}}"] = 1 });
        Assert.Equal("{\"{\\\"token\\\":\\\"[redacted]\\\"}\":\"[redacted]\"}", jsonKey); // the key names a token, so its value goes too
    }

    [Fact]
    public void Serialize_ChecksTheNameAPropertyHasInCode_WhenItIsRenamedForJson()
    {
        var login = new RenamedLogin { UserName = "ana", Password = Secret };

        Assert.Equal("{\"user\":\"ana\",\"value\":\"[redacted]\"}", ValueRedaction.Default.Serialize(login));
        Assert.Equal("{\"Login\":{\"user\":\"ana\",\"value\":\"[redacted]\"}}", ValueRedaction.Default.Format(new { Login = login }));
        Assert.Equal("{\"Key\":\"user\",\"Value\":\"ana\"}", ValueRedaction.Default.Format(new KeyValuePair<string, string>("user", "ana")));
    }

    [Fact]
    public void Format_ReadsJsonThatStartsWithComments()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"password\":\"[redacted]\"}", redaction.Format($"/* request */ {{\"password\":\"{Secret}\"}}"));
        Assert.Equal("[{\"token\":\"[redacted]\"}]", redaction.Format($"[/* request */ {{\"token\":\"{Secret}\"}}]"));
        Assert.Equal("{\"token\":\"[redacted]\"}", redaction.Format($"// request\n{{\"token\":\"{Secret}\"}}"));
        Assert.Equal("[unformattable:String]", redaction.Format($"/* {{\"password\":\"{Secret}\"}}"));
        Assert.Equal("/api/users", redaction.Format("/api/users"));
        Assert.Equal("// a note", redaction.Format("// a note"));
    }

    [Fact]
    public void Format_ChecksJsonInsideThePairLabel_AfterClassifyingThePair()
    {
        string text = ValueRedaction.Default.Format($"{{\"Name\":\"{{\\\"password\\\":\\\"{Secret}\\\"}}\",\"Value\":\"x\"}}");

        Assert.Equal("{\"Name\":\"{\\\"password\\\":\\\"[redacted]\\\"}\",\"Value\":\"[redacted]\"}", text);
    }

    [Fact]
    public void FromSettings_KeepsGenericTypeNamesWhole_AndMatchesGenericDefinitions()
    {
        var closed = ValueRedaction.FromSettings(new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveTypes] = typeof(Envelope<string>).FullName + ", " + typeof(Node).FullName,
        }));

        Assert.True(closed.IsSensitiveType(typeof(Envelope<string>)));
        Assert.True(closed.IsSensitiveType(typeof(Node)));
        Assert.False(closed.IsSensitiveType(typeof(Envelope<int>)));
        Assert.Equal("{\"Payload\":\"[redacted:Envelope`1]\"}", closed.Serialize(new { Payload = new Envelope<string> { Value = Secret } }));

        var open = ValueRedaction.FromSettings(new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveTypes] = typeof(Envelope<>).FullName!,
        }));
        Assert.True(open.IsSensitiveType(typeof(Envelope<int>)));
    }

    [Fact]
    public void FormatAndSerialize_WalkStructsOfOtherCode_AndWriteDotNetValuesAsText()
    {
        var blob = new Blob(new byte[] { 1, 2, 3 });
        string base64 = Convert.ToBase64String(new byte[] { 1, 2, 3 });

        Assert.Equal("{\"Payload\":{\"Raw\":\"[redacted:Byte[]]\"}}", ValueRedaction.Default.Serialize(new { Payload = blob }));
        Assert.Equal("{\"Raw\":\"[redacted:Byte[]]\"}", ValueRedaction.Default.Serialize(blob));
        Assert.DoesNotContain(base64, ValueRedaction.Default.Format(blob));
        Assert.Equal("{\"Id\":\"00000000-0000-0000-0000-000000000000\",\"Span\":\"00:00:01\",\"Big\":\"5\"}",
            ValueRedaction.Default.Serialize(new { Id = Guid.Empty, Span = TimeSpan.FromSeconds(1), Big = new System.Numerics.BigInteger(5) }));
    }

    [Fact]
    public void Serialize_RedactsTheValueOfAKeyThatNamedASecret_WhenWritingTheKeyChangedIt()
    {
        string text = ValueRedaction.Default.Serialize(new Dictionary<string, string> { ["{\"password\":"] = Secret });

        Assert.Equal("{\"[unformattable:String]\":\"[redacted]\"}", text);
    }

    [Fact]
    public void FormatAndSerialize_WithholdThePairValue_WhenTheLimitCutOffItsLabel()
    {
        var redaction = new ValueRedaction(maxLength: 1_000_000);
        for (int nulls = 9_990; nulls <= 10_000; nulls++)
        {
            var node = new JsonArray();
            var list = new List<object?>();
            for (int i = 0; i < nulls; i++)
            {
                node.Add(null);
                list.Add(null);
            }
            node.Add(new JsonObject { ["Value"] = Secret, ["Name"] = "Authorization" });
            list.Add(new LabelLast { Value = Secret, Name = "Authorization" });

            Assert.DoesNotContain(Secret, redaction.Format(node));
            Assert.DoesNotContain(Secret, redaction.Serialize(list));
        }
    }

    [Fact]
    public void Serialize_EndsACycleThroughADictionaryKey()
    {
        var dictionary = new Dictionary<object, int>();
        dictionary[new KeyHolder { Owner = dictionary }] = 1;

        // The key's cycle back to the dictionary is a marker, so the key can't be read and withholds its value.
        Assert.Equal("{\"{\\\"Owner\\\":\\\"[unformattable:Dictionary`2]\\\"}\":\"[redacted]\"}", ValueRedaction.Default.Serialize(dictionary));
    }

    [Fact]
    public void FormatAndSerialize_CheckJsonHeldInAJsonString()
    {
        string twice = System.Text.Json.JsonSerializer.Serialize($"{{\"password\":\"{Secret}\"}}");

        Assert.Equal("\"{\\\"password\\\":\\\"[redacted]\\\"}\"", ValueRedaction.Default.Format(twice));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(new { Body = twice }));
        Assert.Equal("\"[INFO] ok\"", ValueRedaction.Default.Format("\"[INFO] ok\""));
    }

    [Fact]
    public void Serialize_ChecksAPairsOwnFieldNames_WhenTheyAreConfiguredAsSensitive()
    {
        Assert.Equal("{\"Name\":\"public\",\"Value\":\"[redacted]\"}",
            new ValueRedaction(sensitiveNames: new[] { "value" }).Serialize(new { Name = "public", Value = Secret }));
        Assert.Equal("{\"Name\":\"[redacted]\",\"Value\":42}",
            new ValueRedaction(sensitiveNames: new[] { "name" }).Serialize(new { Name = "Ana Pop", Value = 42 }));
        Assert.Equal("{\"Key\":\"user\",\"Value\":1}", ValueRedaction.Default.Serialize(new KeyValuePair<string, int>("user", 1)));
    }

    [Fact]
    public void FormatAndSerialize_NeverReadWhatBlocksOrRunsCode()
    {
        var pending = new TaskCompletionSource<string>();
        int created = 0;
        var later = new Lazy<string>(() => { created++; return Secret; });

        string serialized = Finishes(() => ValueRedaction.Default.Serialize(new { Pending = pending.Task, Async = new ValueTask<string>(pending.Task), Later = later }));
        string formatted = Finishes(() => ValueRedaction.Default.Format(new KeyValuePair<string, object>("job", pending.Task)));

        Assert.Equal("{\"Pending\":\"[unformattable:Task`1]\",\"Async\":\"[unformattable:ValueTask`1]\",\"Later\":\"[unformattable:Lazy`1]\"}", serialized);
        Assert.Equal("{\"Key\":\"job\",\"Value\":\"[unformattable:Task`1]\"}", formatted);
        Assert.Equal(0, created);
    }

    [Fact]
    public void FormatAndSerialize_TreatANamedValueBesideOtherMembersAsAPair()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"key\":\"Authorization\",\"value\":\"[redacted]\",\"type\":\"text\"}",
            redaction.Format($"{{\"key\":\"Authorization\",\"value\":\"Bearer {Secret}\",\"type\":\"text\"}}"));
        Assert.Equal("[{\"name\":\"DB_PASSWORD\",\"slotSetting\":false,\"value\":\"[redacted]\"}]",
            redaction.Format($"[{{\"name\":\"DB_PASSWORD\",\"slotSetting\":false,\"value\":\"{Secret}\"}}]"));
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Session = new Cookie("session_token", Secret, "/", "example.com") }));
        Assert.Equal("{\"Name\":\"Authorization\",\"Value\":\"[redacted]\",\"Enabled\":true}",
            redaction.Serialize(new { Name = "Authorization", Value = "Bearer " + Secret, Enabled = true }));
        Assert.Equal("{\"Name\":\"Ana\",\"Value\":42,\"Password\":\"[redacted]\"}", redaction.Serialize(new { Name = "Ana", Value = 42, Password = Secret }));
    }

    [Fact]
    public void Format_DropsCommentsThatCouldHideASecret_AndEndsALineCommentAtACarriageReturn()
    {
        var redaction = ValueRedaction.Default;

        Assert.Equal("{\"user\":\"ana\"}", redaction.Format($"{{\"user\":\"ana\" /*, \"password\":\"{Secret}\" */}}"));
        Assert.Equal("{\"username\":\"ana\"}", redaction.Format($"{{\n  \"username\": \"ana\",\n  // \"password\": \"{Secret}\",\n}}"));
        Assert.Equal("{\"user\":\"ana\" /* id */}", redaction.Format("{\"user\":\"ana\" /* id */}"));
        Assert.Equal("{\"client_secret\":\"[redacted]\"}", redaction.Format($"// token request\r{{\"client_secret\":\"{Secret}\"}}"));
    }

    [Fact]
    public void Format_ReadsJsonAfterAByteOrderMarkOrAZeroWidthSpace()
    {
        Assert.Equal("{\"access_token\":\"[redacted]\",\"token_type\":\"[redacted]\"}",
            ValueRedaction.Default.Format($"\uFEFF{{\"access_token\":\"{Secret}\",\"token_type\":\"Bearer\"}}"));
        Assert.Equal("{\"password\":\"[redacted]\"}", ValueRedaction.Default.Format($"\u200B{{\"password\":\"{Secret}\"}}"));
    }

    [Fact]
    public void FormatAndSerialize_ReadJsonSerializedTwiceOrMore_WhateverItStartsWith()
    {
        string json = $"{{\"password\":\"{Secret}\"}}";
        string twiceAfterABreak = System.Text.Json.JsonSerializer.Serialize("\r\n" + json);
        string twiceAfterAComment = System.Text.Json.JsonSerializer.Serialize("/* body */ " + json);
        string thrice = System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonSerializer.Serialize(json));

        foreach (var text in new[] { twiceAfterABreak, twiceAfterAComment, thrice })
        {
            Assert.DoesNotContain(Secret, ValueRedaction.Default.Format(text));
            Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(new { Body = text }));
        }
    }

    [Fact]
    public void FormatAndSerialize_WithholdNewtonsoftTokensTooDeepToWrite()
    {
        JToken token = new JValue(1);
        for (int i = 0; i < 20_000; i++)
        {
            token = new JArray(token);
        }

        Assert.Equal("[unformattable:JArray]", ValueRedaction.Default.Format(token));
        Assert.Equal("{\"Payload\":\"[unformattable:JArray]\"}", ValueRedaction.Default.Serialize(new { Payload = token }));
    }

    [Fact]
    public void Serialize_RedactsTheValueOfATupleKeyThatNamesASecret()
    {
        var byTuple = new Dictionary<(string, string), string> { [("db", "password")] = Secret };
        var byOldTuple = new Dictionary<Tuple<string, string>, string> { [Tuple.Create("api", "token")] = Secret };

        Assert.Equal("{\"[redacted:ValueTuple`2]\":\"[redacted]\"}", ValueRedaction.Default.Serialize(byTuple));
        Assert.Equal("{\"[redacted:Tuple`2]\":\"[redacted]\"}", ValueRedaction.Default.Serialize(byOldTuple));
        Assert.Equal("{\"Key\":\"[redacted:ValueTuple`2]\",\"Value\":\"[redacted]\"}",
            ValueRedaction.Default.Format(new KeyValuePair<(string, string), string>(("db", "password"), Secret)));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(new[] { (Field: ("db", "password"), Value: Secret) }.GroupBy(x => x.Field, x => x.Value)));
        Assert.Equal("{\"[redacted:SelfTuple]\":\"[redacted]\"}", ValueRedaction.Default.Serialize(new Dictionary<object, string> { [new SelfTuple()] = Secret }));
        Assert.Equal("ValueTuple(String, Int32)", ValueRedaction.Default.Format(("ana", 1)));

        // Items that aren't text: an enum and characters are read as text; an object whose members aren't read fails closed.
        Assert.Equal("{\"Key\":\"[redacted:ValueTuple`2]\",\"Value\":\"[redacted]\"}",
            ValueRedaction.Default.Format(new KeyValuePair<(System.Net.HttpRequestHeader, int), string>((System.Net.HttpRequestHeader.Authorization, 0), "Bearer " + Secret)));
        Assert.Equal("ValueTuple(HttpRequestHeader, Int32)", ValueRedaction.Default.Format((System.Net.HttpRequestHeader.Accept, 0)));
        Assert.Equal("{\"[redacted:ValueTuple`2]\":\"[redacted]\"}", ValueRedaction.Default.Serialize(new Dictionary<(string, char[]), string> { [("db", "password".ToCharArray())] = Secret }));
        Assert.Equal("ValueTuple(String, Char[])", ValueRedaction.Default.Format(("db", "name".ToCharArray())));
        Assert.Equal("[redacted:ValueTuple`2]", ValueRedaction.Default.Format(((object)new { Header = "Authorization" }, 1)));
        Assert.Equal("ValueTuple(Decimal, DateTime, Guid)", ValueRedaction.Default.Format((1m, DateTime.UnixEpoch, Guid.Empty)));
    }

    [Fact]
    public void FormatAndSerialize_TreatEverySequenceOfBytesAsSensitive()
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(Secret);

        string text = ValueRedaction.Default.Serialize(new
        {
            Segment = new ArraySegment<byte>(bytes),
            ReadOnly = Array.AsReadOnly(bytes),
            Query = bytes.Skip(0),
            Grid = new byte[,] { { 1, 2 } },
        });

        Assert.DoesNotContain("115", text); // 's'
        Assert.Contains("\"Segment\":\"[redacted:ArraySegment`1]\"", text);
        Assert.Contains("\"Grid\":\"[redacted:Byte[,]]\"", text);
        Assert.Equal("[redacted:List`1]", ValueRedaction.Default.Format(new List<byte>(bytes)));
    }

    [Fact]
    public void Format_RedactsASystemTextJsonProperty()
    {
        using var document = System.Text.Json.JsonDocument.Parse($"{{\"password\":\"{Secret}\",\"user\":\"ana\"}}");
        var properties = document.RootElement.EnumerateObject().ToList();

        Assert.Equal("{\"password\":\"[redacted]\"}", ValueRedaction.Default.Format(properties[0]));
        Assert.Equal("{\"user\":\"ana\"}", ValueRedaction.Default.Format(properties[1]));
    }

    [Fact]
    public void FormatAndSerialize_WithholdTheValueOfAnObjectTheLimitCutBeforeItsLabel()
    {
        var redaction = new ValueRedaction(maxLength: 1_000_000);
        var values = new List<string> { "Bearer " + Secret };
        for (int i = 0; i < 30; i++)
        {
            values.Add("v" + i);
        }

        for (int nulls = 9_960; nulls <= 10_000; nulls++)
        {
            var nullList = Enumerable.Repeat<object?>(null, nulls);
            IDictionary<string, object?> expando = new System.Dynamic.ExpandoObject();
            expando["Value"] = values;
            expando["Name"] = "Authorization";
            var node = new JsonArray();
            for (int i = 0; i < nulls; i++)
            {
                node.Add(null);
            }
            node.Add(new JsonObject { ["Value"] = new JsonArray(values.Select(v => (JsonNode?)v).ToArray()), ["Name"] = "Authorization" });

            Assert.DoesNotContain(Secret, redaction.Serialize(nullList.Append(new { Value = values, Name = "Authorization" }).ToList()));
            Assert.DoesNotContain(Secret, redaction.Serialize(nullList.Append(expando).ToList()));
            Assert.DoesNotContain(Secret, redaction.Format(node));
        }
    }

    [Fact]
    public void Serialize_StopsReadingOnceTheTextWouldFarPassTheLimit()
    {
        var items = new Counting<string>(new string('x', 3_000));

        string text = new ValueRedaction(maxLength: 10_000).Serialize(new { Items = items });

        Assert.InRange(items.Read, 1, 20); // room for about 2 x 10,000 + 4,096 characters
        Assert.StartsWith("{\"Items\":[\"xxx", text);
    }

    [Fact]
    public void FromSettings_ReadsListsTypedAsJson_OrWithQuotesAndTabs()
    {
        static ValueRedaction Read(string names, string types) => ValueRedaction.FromSettings(new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.SensitiveNames] = names,
            [SuperExtensionsSettingKeys.SensitiveTypes] = types,
        }));

        var json = Read("[\"iban\", \"ssn\"]", $"[\"{typeof(Envelope<string>).FullName}\"]");
        Assert.True(json.IsSensitiveName("CustomerIban"));
        Assert.True(json.IsSensitiveName("Ssn"));
        Assert.True(json.IsSensitiveType(typeof(Envelope<string>)));

        var quoted = Read("\"iban\"\t'ssn';[pin", $"\"{typeof(Node).FullName}\"");
        Assert.True(quoted.IsSensitiveName("CustomerIban"));
        Assert.True(quoted.IsSensitiveName("Ssn"));
        Assert.True(quoted.IsSensitiveName("Pin"));
        Assert.True(quoted.IsSensitiveType(typeof(Node)));
    }

    [Fact]
    public void Serialize_WritesGroupsWithTheirKeys_SoAGroupUnderASecretsNameIsRedacted()
    {
        var headers = new[] { ("Authorization", "Bearer " + Secret), ("Accept", "application/json") };

        string lookup = ValueRedaction.Default.Serialize(headers.ToLookup(h => h.Item1, h => h.Item2));

        Assert.Equal("[{\"Key\":\"Authorization\",\"Value\":\"[redacted]\"},{\"Key\":\"Accept\",\"Value\":[\"application/json\"]}]", lookup);
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(new { Groups = headers.GroupBy(h => h.Item1, h => h.Item2).ToList() }));
    }

    /// <summary>Runs a call on its own thread and fails, rather than hangs, when it doesn't return in 10 s.</summary>
    private static string Finishes(Func<string> call)
    {
        string? result = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = call();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "the call didn't return");
        Assert.Null(error);
        return result!;
    }

    [Fact]
    public void FormatAndSerialize_WithholdJsonWhoseTextWouldBeFarLongerThanWhatIsSent()
    {
        string chunk = new('x', 50_000);
        var shared = new JArray(Enumerable.Range(0, 200).Select(_ => new JValue(chunk)));
        string longName = new('n', 20_000);
        var names = new JsonArray();
        var keys = new Dictionary<string, object?>();
        for (int i = 0; i < 1_000; i++)
        {
            names.Add(new JsonObject { [longName] = null });
            keys[longName + i] = null;
        }

        var link = new Uri("https://example.com/" + new string('u', 60_000));
        var sharedLinks = new JArray(Enumerable.Range(0, 100).Select(_ => new JValue(link)));

        Assert.Equal("[unformattable:JArray]", ValueRedaction.Default.Format(shared));
        Assert.Equal("[unformattable:JArray]", ValueRedaction.Default.Format(sharedLinks));
        Assert.Equal("[unformattable:JObject]", ValueRedaction.Default.Format(new JObject(Enumerable.Range(0, 200).Select(i => new JProperty("p" + i, chunk)))));
        Assert.Equal("[unformattable:JObject]", ValueRedaction.Default.Format(new JObject(Enumerable.Range(0, 300).Select(i => new JProperty(longName + i, JValue.CreateNull())))));
        Assert.DoesNotContain(new string('n', 10), ValueRedaction.Default.Format(names));
        Assert.DoesNotContain(new string('n', 10), ValueRedaction.Default.Serialize(keys));
    }

    [Fact]
    public void Format_StopsReadingATupleWhoseItemsAreSharedOrLong()
    {
        // Tuples that share their items: 7^8 items, each read once per path to it.
        static object Seven(object item) => Tuple.Create(item, item, item, item, item, item, item);
        var numbers = Seven(Seven(Seven(Seven(Seven(Seven(Seven(Seven(1))))))));
        var texts = Seven(Seven(Seven(Seven(Seven(Seven(Seven(Seven(new string('x', 10_000)))))))));

        Assert.Equal("[redacted:Tuple`7]", Finishes(() => ValueRedaction.Default.Format(numbers)));
        Assert.Equal("[redacted:Tuple`7]", Finishes(() => ValueRedaction.Default.Format(texts)));
        Assert.Equal("[redacted:Tuple`2]", ValueRedaction.Default.Format(Tuple.Create("note", new string('x', 7_000))));
        Assert.Equal("Tuple(String, String)", ValueRedaction.Default.Format(Tuple.Create("note", new string('x', 1_000))));
    }

    [Fact]
    public void Format_WithholdsJsonTextTooLongToRead_AndUnreadTextWithAMarker()
    {
        string arrays = string.Concat(Enumerable.Repeat(",[]", 400_000));
        string plain = "[{\"user\":\"ana\"}" + arrays + "]";
        string named = "[{\"password\":\"" + Secret + "\"}" + arrays + "]";
        using var document = System.Text.Json.JsonDocument.Parse(plain);

        Assert.Equal("[unformattable:String]", ValueRedaction.Default.Format(named));
        Assert.Equal("[unformattable:JsonElement]", ValueRedaction.Default.Format(document.RootElement));
        Assert.Equal("[unformattable:String]", ValueRedaction.Default.Format(plain));
        // Cut-off JSON can't be read, so the pair rule can't see that its label was cut.
        Assert.Equal("[unformattable:String]", ValueRedaction.Default.Format("[{\"Name\":\"[truncated]\",\"Value\":\"" + Secret + "\""));
        Assert.Equal("[unformattable:JArray]", ValueRedaction.Default.Format(new JArray(Enumerable.Range(0, 150_000).Select(_ => new JArray()))));
    }

    [Fact]
    public void Format_RedactsJsonHeldInAMembersName_AndWithholdsItsValue()
    {
        string name = "{\"password\":\"" + Secret + "\"}";
        string escaped = "{\"\\u0070assword\":\"" + Secret + "\"}";
        string text = "{\"{\\\"password\\\":\\\"" + Secret + "\\\"}\":0,\"user\":\"ana\"}";
        string pair = "{\"Key\":\"Accept\",\"Value\":\"json\",\"{\\\"token\\\":\\\"" + Secret + "\\\"}\":1}";

        Assert.Equal("{\"{\\\"password\\\":\\\"[redacted]\\\"}\":\"[redacted]\",\"user\":\"ana\"}", ValueRedaction.Default.Format(text));
        Assert.Equal("{\"Key\":\"Accept\",\"Value\":\"json\",\"{\\\"token\\\":\\\"[redacted]\\\"}\":\"[redacted]\"}", ValueRedaction.Default.Format(pair));
        Assert.Equal("{\"{\\\"password\\\":\\\"[redacted]\\\"}\":\"[redacted]\"}", ValueRedaction.Default.Format(new JsonObject { [escaped] = 0 }));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Format(new JObject { [name] = 0 }));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(new { Body = new JsonObject { [escaped] = new JsonObject { [name] = 1 } } }));
        Assert.Equal("{\"[0]\":1,\"{id}\":2}", ValueRedaction.Default.Format(new JsonObject { ["[0]"] = 1, ["{id}"] = 2 }));
    }

    [Fact]
    public void FormatAndSerialize_WithholdThePairValue_WhenAnObjectLabelNamesASecret()
    {
        // An object under "Key" is a sensitive name's value, withheld whole as ever. A live one isn't read to judge it
        // (it could run code, or use up a sequence), so it withholds the value too; in JSON, what it holds decides.
        Assert.Equal("{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}",
            ValueRedaction.Default.Format(new KeyValuePair<object, string>(new { Name = "Authorization" }, "Bearer " + Secret)));
        Assert.Equal("{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}", ValueRedaction.Default.Format(new KeyValuePair<object, int>(new { Id = 5 }, 42)));
        Assert.Equal("{\"key\":\"[redacted]\",\"value\":\"HS256\"}",
            ValueRedaction.Default.Format("{\"key\":{\"kty\":\"oct\",\"k\":\"" + Secret + "\"},\"value\":\"HS256\"}"));
        Assert.Equal("{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}",
            ValueRedaction.Default.Format(new KeyValuePair<object, string>(new object(), "Bearer " + Secret))); // nothing readable
        Assert.Equal("{\"Name\":{\"First\":\"Ana\"},\"Value\":42}", ValueRedaction.Default.Format("{\"Name\":{\"First\":\"Ana\"},\"Value\":42}"));

        // Its decoded text is judged: a narrow space or an emoji isn't an escape.
        var orders = new[] { new { Region = "EU", Time = "3:45 PM", Team = "Sales \U0001F680", Amount = 10 } };
        Assert.Contains("\"Value\":[10]", ValueRedaction.Default.Serialize(orders.GroupBy(o => new { o.Region, o.Time, o.Team }, o => o.Amount)));
        Assert.EndsWith("},\"Value\":1}", ValueRedaction.Default.Format(new JsonObject { ["Name"] = new JsonObject { ["Team"] = "Sales \U0001F680" }, ["Value"] = 1 }));

        // A dictionary key that is an object is judged the same way.
        Assert.Equal("{\"{\\\"Field\\\":\\\"[redacted:ValueTuple`2]\\\"}\":\"[redacted]\"}",
            ValueRedaction.Default.Serialize(new Dictionary<object, string> { [new { Field = ("db", "password") }] = Secret }));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(new[] { (Header: "Authorization", Value: "Bearer " + Secret) }
            .GroupBy(h => new { h.Header }, h => h.Value)));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Format("{\"name\":[\"api\",\"token\"],\"value\":\"" + Secret + "\"}"));

        // A label the depth limit cut, or one holding a value Super withheld, can't show what it names.
        object deep = new { Header = "Authorization" };
        for (int i = 0; i < 40; i++)
        {
            deep = new { Inner = deep };
        }
        Assert.StartsWith("{\"Value\":\"[redacted]\",\"Name\":{\"Inner\":", ValueRedaction.Default.Serialize(new { Value = "Bearer " + Secret, Name = deep }));
        Assert.Equal("{\"Value\":\"[redacted]\",\"Name\":{\"Data\":\"[redacted:Byte[]]\"}}",
            ValueRedaction.Default.Serialize(new { Value = "Bearer " + Secret, Name = new { Data = new byte[] { 1 } } }));
    }

    [Fact]
    public void Format_JudgesAChainOfPairLabels_WithoutReadingTheChainAtEveryLevel()
    {
        // Each pair is the label of the one around it, so every label holds the rest of the chain.
        string text = "\"" + new string('a', 900_000) + "\"";
        for (int i = 0; i < 60; i++)
        {
            text = "{\"Name\":" + text + ",\"Value\":0}";
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        string formatted = ValueRedaction.Default.Format(text);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0L, 50_000_000L); // a few copies of the 1.8 MB text, not one for each of 60 levels
        Assert.StartsWith("{\"Name\":{\"Name\":", formatted);
    }

    [Fact]
    public void FormatAndSerialize_WriteCharactersAsText_SoALabelOfCharactersIsJudged()
    {
        Assert.Equal("{\"Key\":\"password\",\"Value\":\"[redacted]\"}",
            ValueRedaction.Default.Format(new KeyValuePair<char[], string>("password".ToCharArray(), Secret)));
        Assert.Equal("{\"password\":\"[redacted]\"}", ValueRedaction.Default.Serialize(new Dictionary<char[], string> { ["password".ToCharArray()] = Secret }));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(new[] { (Field: "token".ToCharArray(), Text: Secret) }.GroupBy(x => x.Field, x => x.Text)));
        Assert.Equal("{\"Note\":\"hello\"}", ValueRedaction.Default.Serialize(new { Note = new List<char>("hello") }));

        // A group of characters is a group: its key is judged, so a key that names a secret withholds the characters.
        var groups = Secret.Select(c => (Field: "token", Character: c)).GroupBy(x => x.Field, x => x.Character);
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Serialize(groups));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Format(groups.Single()));
    }

    [Fact]
    public void WriteProperties_JudgesNamedValuesAsOneObject_AndChecksTheirNames()
    {
        var redaction = ValueRedaction.Default;
        static Dictionary<string, object?> Bag(params (string Name, object? Value)[] entries) => entries.ToDictionary(e => e.Name, e => e.Value);

        // An Add To Dictionary activity: its Key argument is a sensitive name, left out, and it labels the Value.
        Assert.Equal(new[] { KeyValuePair.Create("Value", "[redacted]") }, redaction.WriteProperties(Bag(("Key", "password"), ("Value", Secret)), redaction.Format));
        Assert.Equal(new[] { KeyValuePair.Create("Name", "Authorization"), KeyValuePair.Create("Value", "[redacted]") },
            redaction.WriteProperties(Bag(("Name", "Authorization"), ("Value", "Bearer " + Secret)), redaction.Serialize));
        Assert.Equal(new[] { KeyValuePair.Create("Name", "Counter"), KeyValuePair.Create("Value", "5") },
            redaction.WriteProperties(Bag(("Name", "Counter"), ("Value", 5)), redaction.Format));
        Assert.Equal(new[] { KeyValuePair.Create("value", "[redacted]") },
            redaction.WriteProperties(Bag(("key", new { Header = "Authorization" }), ("value", Secret)), redaction.Format));

        // A name that holds or could hide a secret is left out with its value; others stay.
        var named = redaction.WriteProperties(
            Bag(("{\"\\u0070assword\":\"" + Secret + "\"}", 1), ("{\"Name\":\"[truncated]\"}", 2), ("{\"Name\":{},\"Value\":\"x\"}", 6), // redacting withholds this pair's value
                ("{\"user\":\"ana\"}", 3), ("[0]", 4), ("Order", 5)),
            redaction.Format);
        Assert.Equal(new[] { "{\"user\":\"ana\"}", "[0]", "Order" }, named.Select(p => p.Key));
    }

    [Fact]
    public void Serialize_WithholdsThePairValue_WhenItsLabelLoopsBackToThePair()
    {
        var bag = new Dictionary<string, object?> { ["Header"] = "Authorization", ["Value"] = Secret };
        bag["Name"] = bag;

        Assert.Equal("{\"Props\":{\"Header\":\"Authorization\",\"Value\":\"[redacted]\",\"Name\":\"[unformattable:Dictionary`2]\"}}",
            ValueRedaction.Default.Serialize(new { Props = bag }));
    }

    [Fact]
    public void Format_WithholdsJsonNestedPastTheLimit_InValuesAndInNames()
    {
        var relaxed = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        string pair = "{\"Name\":{},\"Value\":\"" + Secret + "\"}"; // an empty label withholds the value, once read
        string inValues = pair;
        string inNames = pair;
        for (int i = 0; i < 5; i++)
        {
            inValues = System.Text.Json.JsonSerializer.Serialize(inValues, relaxed);
            // The innermost name is past the limit: its value (the secret) is withheld with it.
            inNames = "{" + System.Text.Json.JsonSerializer.Serialize(inNames, relaxed) + ":" + (i == 0 ? "\"" + Secret + "\"" : "1") + "}";
        }

        Assert.DoesNotContain(Secret, ValueRedaction.Default.Format(inValues));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Format(inNames));
    }

    [Fact]
    public void WriteProperties_LeavesOutNamesThatCantBeChecked_AndReadsLabelsOnlyBesideAValue()
    {
        var redaction = ValueRedaction.Default;
        var label = new CountingLabel();

        var named = redaction.WriteProperties(new Dictionary<string, object?> { ["{\"a\":1,\"a\":2}"] = 1, ["Order"] = 2 }, redaction.Format);
        var unread = redaction.WriteProperties(new Dictionary<string, object?> { ["Key"] = label, ["Order"] = 3 }, redaction.Format);

        Assert.Contains(named, p => p.Key == "Order");
        Assert.Contains("\"Note\":\"ok\"", redaction.Serialize(new { Body = "{\"a\":1,\"a\":2}", Note = "ok" })); // read, not redacted: only it is withheld
        Assert.Equal(new[] { "Order" }, unread.Select(p => p.Key));
        Assert.Equal(0, label.Reads); // no Value to withhold, so the dropped Key isn't read
    }

    [Fact]
    public void Serialize_NeverRunsAQueryOfCharacters()
    {
        var source = new Counting<char>('x');

        string text = ValueRedaction.Default.Serialize(new { Query = source.AsQueryable() });

        Assert.Equal("{\"Query\":\"[unformattable:EnumerableQuery`1]\"}", text);
        Assert.Equal(0, source.Read);
    }

    [Fact]
    public void Serialize_NeverReadsWhatItWithholds_InMembersEntriesGroupsAndJson()
    {
        var redaction = ValueRedaction.Default;

        // A sensitive member: its getter isn't run (it could block, as a consuming enumerable does).
        var login = new GuardedLogin();
        Assert.Equal("{\"User\":\"ana\",\"Password\":\"[redacted]\"}", redaction.Serialize(login));
        Assert.Equal(0, login.Reads());

        // A Value its label withholds isn't read, though it comes first; one its label lets through is.
        var header = new GuardedPair("Authorization");
        var counter = new GuardedPair("Counter");
        Assert.Equal("{\"Value\":\"[redacted]\",\"Name\":\"Authorization\"}", redaction.Serialize(header));
        Assert.Equal("{\"Value\":[\"x\"],\"Name\":\"Counter\"}", redaction.Serialize(counter));
        Assert.Equal(0, header.Reads());
        Assert.Equal(1, counter.Reads());

        // The same in a dictionary, a group, and JSON holding live objects.
        var entry = new Counting<string>("x");
        var value = new Counting<string>("x");
        var grouped = new Counting<string>("x");
        var held = new Counting<string>("x");
        var heldValue = new Counting<string>("x");
        Assert.Equal("{\"user\":\"ana\",\"password\":\"[redacted]\"}",
            redaction.Serialize(new Dictionary<string, object> { ["user"] = "ana", ["password"] = entry }));
        Assert.Equal("{\"Value\":\"[redacted]\",\"Name\":\"Authorization\"}",
            redaction.Serialize(new Dictionary<string, object> { ["Value"] = value, ["Name"] = "Authorization" }));
        Assert.Equal("{\"Key\":\"token\",\"Value\":\"[redacted]\"}", redaction.Serialize(new Group("token", grouped)));
        Assert.Equal("{\"secret\":\"[redacted]\",\"Value\":\"[redacted]\",\"Name\":\"Authorization\"}",
            redaction.Serialize(new System.Text.Json.Nodes.JsonObject
            {
                ["secret"] = System.Text.Json.Nodes.JsonValue.Create(held),
                ["Value"] = System.Text.Json.Nodes.JsonValue.Create(heldValue),
                ["Name"] = "Authorization",
            }));
        Assert.Equal(0, entry.Read + value.Read + grouped.Read + held.Read + heldValue.Read);
    }

    [Fact]
    public void Serialize_JudgesEveryLabel_EvenOneALaterMemberOfTheSameNameReplaces()
    {
        var redaction = ValueRedaction.Default;
        var pairs = new List<KeyValuePair<string, object?>> { new("Name", "password"), new("Value", Secret), new("Name", "Counter") };

        Assert.Equal("\"[unformattable:List`1]\"", redaction.Serialize(pairs)); // two members named "Name": withheld whole
        Assert.DoesNotContain(Secret, redaction.Serialize(new Dictionary<object, object> { ["Name"] = "token", [LabelField.Name] = "Counter", ["Value"] = Secret }));
        Assert.DoesNotContain(Secret, redaction.Serialize(new RenamedLabel())); // two members written as "Name"
    }

    [Fact]
    public void Serialize_NeverReadsAMemberNamedLikeTheCutMarker()
    {
        var redaction = ValueRedaction.Default;
        var held = new Counting<string>("x");
        var named = new CutNamed();

        Assert.Equal("{\"[truncated]\":\"[redacted]\"}", redaction.Serialize(new JsonObject { ["[truncated]"] = JsonValue.Create(held) }));
        Assert.Equal("{\"[truncated]\":\"[redacted]\"}", redaction.Serialize(named));
        Assert.Equal(0, held.Read);
        Assert.Equal(0, named.Reads);
    }

    [Fact]
    public void Serialize_WithholdsAnObjectWithTwoMembersOfOneName_SoNoLabelLosesWhatItSaid()
    {
        var redaction = ValueRedaction.Default;
        var label = new List<KeyValuePair<string, object?>> { new("Header", "Authorization"), new("Header", "Counter") };

        Assert.Equal("{\"Name\":\"[unformattable:List`1]\",\"Value\":\"[redacted]\"}", redaction.Serialize(new { Name = label, Value = Secret }));
        Assert.Equal("{\"Name\":\"[unformattable:SharedJsonName]\",\"Value\":\"[redacted]\"}", redaction.Serialize(new { Name = new SharedJsonName(), Value = Secret }));
        Assert.Equal("{\"Name\":\"[unformattable:Dictionary`2]\",\"Value\":\"[redacted]\"}",
            redaction.Serialize(new { Name = new Dictionary<object, string> { ["Header"] = "Authorization", [LabelField.Header] = "Counter" }, Value = Secret }));

        // A property hidden by a derived one (new) isn't a second member: the derived one is written, as System.Text.Json does.
        Assert.Equal("{\"Name\":5,\"Value\":\"v\"}", redaction.Serialize(new HidingName()));
    }

    [Fact]
    public void WritePropertiesAndCapture_NeverReadALabelToJudgeIt_UnlessItIsPlain()
    {
        var redaction = ValueRedaction.Default;
        int reads = 0;
        IEnumerable<string> Label()
        {
            reads++; // a sequence the workflow can read once, or whose reading blocks, such as a queue's
            yield return "Accept";
        }
        static KeyValuePair<string, object?>[] Pair(string label, object? value) => new[] { new KeyValuePair<string, object?>(label, value), new KeyValuePair<string, object?>("Value", "v") };

        // A label that isn't plain withholds the Value unread; one that is sent is read once, by its writer.
        Assert.Equal(new[] { KeyValuePair.Create("Name", "[\"Accept\"]"), KeyValuePair.Create("Value", "[redacted]") }, redaction.WriteProperties(Pair("Name", Label()), redaction.Serialize));
        Assert.Equal(1, reads);

        // One that isn't sent (every Key) is never read, here or before extensions receive captured arguments.
        reads = 0;
        Assert.Equal(new[] { KeyValuePair.Create("Value", "[redacted]") }, redaction.WriteProperties(Pair("Key", Label()), redaction.Serialize));
        Assert.True(redaction.PairWithholdsValue(Pair("Key", Label())));
        Assert.Equal(0, reads);

        // Text, an enum or a plain value is still judged by what it says.
        Assert.Contains(KeyValuePair.Create("Value", "v"), redaction.WriteProperties(Pair("Name", DayOfWeek.Monday), redaction.Format));
        Assert.Contains(KeyValuePair.Create("Value", "v"), redaction.WriteProperties(Pair("Name", 42), redaction.Format));
        Assert.Contains(KeyValuePair.Create("Value", "v"), redaction.WriteProperties(Pair("Key", "Accept"), redaction.Format));
        Assert.Contains(KeyValuePair.Create("Value", "[redacted]"), redaction.WriteProperties(Pair("Name", HttpRequestHeader.Authorization), redaction.Format));
    }

    [Fact]
    public void Serialize_NeverReadsAMemberItsJsonNameWithholds_NorAKeyWithNoValueToLabel()
    {
        var redaction = ValueRedaction.Default;
        var duplicate = new Counting<string>("x");
        var escaped = new Counting<string>("x");
        var lone = new Counting<string>("x");
        var named = new JsonNamedData();
        var renamed = new RenamedValue();

        Assert.Equal("{\"[unformattable:String]\":\"[redacted]\"}", redaction.Serialize(new JsonObject { ["{\"a\":1,\"a\":2}"] = JsonValue.Create(duplicate) }));
        redaction.Serialize(new JsonObject { ["{\"\\u0070assword\":1}"] = JsonValue.Create(escaped) });
        Assert.Equal("{\"Key\":\"[redacted]\"}", redaction.Serialize(new JsonObject { ["Key"] = JsonValue.Create(lone) }));
        redaction.Serialize(named);
        Assert.Equal("{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}", redaction.Serialize(renamed)); // its only Value is withheld by name
        Assert.Equal(0, duplicate.Read + escaped.Read + lone.Read + named.Reads() + renamed.Reads());
    }

    [Fact]
    public void FormatAndSerialize_FindAMarkerAnywhereInALabelNameOrKey_AndJsonThatCantBeChecked()
    {
        var redaction = ValueRedaction.Default;
        var relaxed = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        string Quote(string text) => System.Text.Json.JsonSerializer.Serialize(text, relaxed);
        static Dictionary<string, object?> Bag(params (string Name, object? Value)[] entries) => entries.ToDictionary(e => e.Name, e => e.Value);
        const string marked = "{\"Header\":\"[truncated]\"}";
        const string duplicated = "{\"a\":1,\"a\":2}";

        // A label with a marker inside it, or JSON that can't be checked, withholds the Value: in an object, in JSON
        // text, and among named values.
        foreach (string label in new[] { marked, duplicated })
        {
            Assert.DoesNotContain(Secret, redaction.Serialize(new { Name = label, Value = Secret }));
            Assert.DoesNotContain(Secret, redaction.Format("{\"Name\":" + Quote(label) + ",\"Value\":\"" + Secret + "\"}"));
            Assert.Contains(KeyValuePair.Create("Value", "[redacted]"), redaction.WriteProperties(Bag(("Name", label), ("Value", Secret)), redaction.Format));
        }

        // A member's name with a marker inside it, as written or once redacted: its value is withheld, and not read.
        var held = new Counting<string>("x");
        Assert.Equal("{\"{\\\"Header\\\":\\\"[truncated]\\\"}\":\"[redacted]\"}", redaction.Serialize(new JsonObject { [marked] = JsonValue.Create(held) }));
        Assert.DoesNotContain(Secret, redaction.Format("{" + Quote(marked) + ":\"" + Secret + "\"}"));
        Assert.DoesNotContain(Secret, redaction.Format("{" + Quote("{\"Name\":{},\"Value\":1}") + ":\"" + Secret + "\"}"));
        Assert.Equal(0, held.Read);

        // A dictionary key with a marker inside it, as text or as characters.
        Assert.DoesNotContain(Secret, redaction.Serialize(new Dictionary<string, string> { ["{\"Header\":\"[unformattable:String]\"}"] = Secret }));
        Assert.DoesNotContain(Secret, redaction.Serialize(new Dictionary<object, string> { ["x[truncated]".ToCharArray()] = Secret }));
    }

    [Fact]
    public void Serialize_JudgesTheEntriesOfADictionaryThatIsOnlyGeneric_Together()
    {
        var redaction = ValueRedaction.Default;
        var readOnly = new GenericOnlyReadOnlyMap(new Dictionary<string, string> { ["Name"] = "Authorization", ["Value"] = "Bearer " + Secret });
        var writable = new GenericOnlyMap { ["Name"] = "Authorization", ["Value"] = "Bearer " + Secret };

        Assert.Equal("{\"Name\":\"Authorization\",\"Value\":\"[redacted]\"}", redaction.Serialize(readOnly));
        Assert.Equal("{\"Name\":\"Authorization\",\"Value\":\"[redacted]\"}", redaction.Serialize(writable));
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Headers = new object[] { readOnly, writable } }));
        Assert.Equal("{\"Name\":\"Customer\",\"Value\":\"Ada\"}", redaction.Serialize(new GenericOnlyMap { ["Name"] = "Customer", ["Value"] = "Ada" }));
    }

    [Fact]
    public void FormatAndSerialize_SeeJsonInAnArrayThatStartsWithAJavaScriptValue()
    {
        var redaction = ValueRedaction.Default;
        foreach (string first in new[] { "NaN", "Infinity", "-Infinity", "undefined", "new Date(0)" })
        {
            string text = "[" + first + ",{\"password\":\"" + Secret + "\"}]";
            Assert.DoesNotContain(Secret, redaction.Format(text));
            Assert.DoesNotContain(Secret, redaction.Serialize(new { Body = text }));
        }

        Assert.Equal("[INFO] started", redaction.Format("[INFO] started"));
        Assert.Equal("[Nancy] said hi", redaction.Format("[Nancy] said hi"));
    }

    [Fact]
    public void FormatAndSerialize_CheckAnExceptionsMessage_AndAnObjectsOwnStringForm_AsAnyText()
    {
        var redaction = ValueRedaction.Default;
        var error = new InvalidOperationException("{\"password\":\"" + Secret + "\"}");

        Assert.Equal("System.InvalidOperationException: {\"password\":\"[redacted]\"}", redaction.Format(error));
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Error = error }));
        Assert.Equal("{\"Password\":\"[redacted]\"}", redaction.Format(new JsonStringForm()));
        Assert.Equal("System.InvalidOperationException: plain words", redaction.Format(new InvalidOperationException("plain words")));
        Assert.Equal("plain words", redaction.Format(new PlainStringForm()));
    }

    [Fact]
    public void Serialize_NeverWalksAKeyItWouldWithholdWhole_AndWithholdsTheValueBesideIt()
    {
        var redaction = ValueRedaction.Default;
        int reads = 0;
        IEnumerable<string> Once()
        {
            reads++; // a sequence the workflow reads once, or whose reading blocks
            yield return "Accept";
        }

        Assert.Equal("{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}", redaction.Serialize(new { Key = Once(), Value = "v" }));
        Assert.Equal("{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}", redaction.Serialize(new Dictionary<string, object> { ["Key"] = Once(), ["Value"] = "v" }));
        Assert.Equal(0, reads);

        // Text, an enum or a plain value under Key is still a label, judged by what it says.
        Assert.Equal("{\"Key\":\"Accept\",\"Value\":\"v\"}", redaction.Serialize(new { Key = "Accept", Value = "v" }));
        Assert.Equal("{\"Key\":1,\"Value\":\"v\"}", redaction.Serialize(new KeyValuePair<int, string>(1, "v")));
        Assert.Equal("{\"Key\":\"Monday\",\"Value\":\"v\"}", redaction.Serialize(new Dictionary<string, object> { ["Key"] = DayOfWeek.Monday, ["Value"] = "v" }));

        // Under Name, which is sent, a sequence is read once, to write it.
        Assert.Equal("{\"Name\":[\"Accept\"],\"Value\":\"v\"}", redaction.Serialize(new { Name = Once(), Value = "v" }));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void FormatAndSerialize_NeverReadALiveObjectANodeHoldsUnderKey()
    {
        var redaction = ValueRedaction.Default;
        int reads = 0;
        IEnumerable<string> Once()
        {
            reads++; // a sequence the workflow reads once, or whose reading blocks
            yield return "Accept";
        }

        Assert.Equal("{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}", redaction.Format(new JsonObject { ["Key"] = JsonValue.Create(Once()), ["Value"] = "v" }));
        Assert.Equal("{\"Body\":{\"Key\":\"[redacted]\",\"Value\":\"[redacted]\"}}",
            redaction.Serialize(new { Body = new JsonObject { ["Key"] = new JsonArray(JsonValue.Create(Once())), ["Value"] = "v" } }));
        Assert.Equal(0, reads);

        // Text under Key is still a label, judged by what it says, and the members after it are read as ever; under
        // Name, which is sent, a live sequence is read once, to write it.
        Assert.Equal("{\"Key\":\"Accept\",\"Note\":[1],\"Value\":\"v\"}",
            redaction.Format(new JsonObject { ["Key"] = "Accept", ["Note"] = JsonValue.Create(new List<int> { 1 }), ["Value"] = "v" }));
        Assert.Equal("{\"Name\":[\"Accept\"],\"Value\":\"v\"}", redaction.Format(new JsonObject { ["Name"] = JsonValue.Create(Once()), ["Value"] = "v" }));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void FormatAndSerialize_WithholdASensitiveJsonElement_HeldInANodeOrAProperty()
    {
        var redaction = new ValueRedaction(sensitiveTypeNames: new[] { typeof(System.Text.Json.JsonElement).FullName! });
        string json = "{\"note\":\"" + Secret + "\"}";
        var parsed = JsonNode.Parse(json)!;
        using var document = System.Text.Json.JsonDocument.Parse(json);

        Assert.Equal("[redacted:JsonElement]", redaction.Format(document.RootElement));
        Assert.Equal("{\"note\":\"[redacted:JsonElement]\"}", redaction.Format(parsed));
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Body = parsed }));
        Assert.Equal("\"[redacted:JsonElement]\"", redaction.Format(JsonValue.Create(document.RootElement.GetProperty("note"))));
        Assert.Equal("{\"note\":\"[redacted:JsonElement]\"}", redaction.Format(document.RootElement.EnumerateObject().Single()));
        Assert.DoesNotContain(Secret, redaction.Serialize(new { Property = document.RootElement.EnumerateObject().Single() }));

        // Not configured, the same element is written, its names checked.
        Assert.Equal(json, ValueRedaction.Default.Format(JsonNode.Parse(json)));
    }

    [Fact]
    public void Format_WithholdsASensitiveTokenSubclass_ThatCopyingWouldTurnIntoItsBase()
    {
        var redaction = new ValueRedaction(sensitiveTypeNames: new[] { typeof(SecretJObject).FullName! });
        var token = new JObject { ["inner"] = new SecretJObject { ["data"] = Secret }, ["note"] = "ok" };

        string text = redaction.Format(token);

        Assert.DoesNotContain(Secret, text);
        Assert.Contains("\"note\":\"ok\"", text);
    }

    [Fact]
    public void FormatAndSerialize_WithholdTheValueOfAPlainNameOrTupleKeyWithAMarker_ButKeepTheCutMarker()
    {
        var redaction = ValueRedaction.Default;
        var held = new Counting<string>("x");

        Assert.DoesNotContain(Secret, redaction.Format("{\"x[truncated]\":\"" + Secret + "\"}"));
        Assert.Equal("{\"x[truncated]\":\"[redacted]\"}", redaction.Serialize(new JsonObject { ["x[truncated]"] = JsonValue.Create(held) }));
        Assert.Equal(0, held.Read);
        Assert.DoesNotContain(Secret, redaction.Serialize(new Dictionary<(string, int), string> { [("[truncated]", 0)] = Secret }));
        Assert.DoesNotContain(Secret, redaction.Serialize(new Dictionary<(string, int), string> { [("{\"a\":1,\"a\":2}", 0)] = Secret }));
    }

    [Fact]
    public void Serialize_WithholdsTheValueOfAKeyThatCantBeRead()
    {
        // JSON with a name twice can be parsed but not checked: the key is withheld, and its value with it.
        Assert.Equal("{\"[unformattable:String]\":\"[redacted]\"}",
            ValueRedaction.Default.Serialize(new Dictionary<string, string> { ["{\"a\":1,\"a\":2}"] = Secret }));
    }

    [Fact]
    public void Serialize_CountsPropertyNamesAgainstTheTextLimit()
    {
        var items = new Counting<LongNamed>(new LongNamed());

        ValueRedaction.Default.Serialize(new { Items = items });

        Assert.InRange(items.Read, 1, 60); // room for about 6,000 characters of 200-character names
    }

    [Fact]
    public void Format_RedactsEveryValueField_AndLabelsWithEscapedNames()
    {
        Assert.Equal("{\"name\":\"Authorization\",\"value\":\"[redacted]\",\"Value\":\"[redacted]\"}",
            ValueRedaction.Default.Format($"{{\"name\":\"Authorization\",\"value\":\"Bearer {Secret}\",\"Value\":\"metadata\"}}"));
        Assert.DoesNotContain(Secret, ValueRedaction.Default.Format(new JsonObject { ["Name"] = "{\"\\u0070assword\":\"x\"}", ["Value"] = Secret }));
    }

    [Fact]
    public void Serialize_NeverRunsTheFactoryOfALazySubclass()
    {
        int created = 0;

        string text = ValueRedaction.Default.Serialize(new { Later = new Deferred(() => { created++; return Secret; }) });

        Assert.Equal("{\"Later\":\"[unformattable:Deferred]\"}", text);
        Assert.Equal(0, created);
    }

    // ---------- excludedLoggedData

    [Theory]
    [InlineData("Private:*", "Private: read the vault", true)]
    [InlineData("Private:*", "private:x", true)]
    [InlineData("*password*", "Type the PASSWORD", true)]
    [InlineData("Step ?", "Step 1", true)]
    [InlineData("Step ?", "Step 12", false)]
    [InlineData("a.b", "aXb", false)]
    [InlineData("Private:*", "Not Private: x", false)]
    public void ExcludedLoggedDataPatterns_UseWildcards_CaseIgnored(string pattern, string displayName, bool matches)
        => Assert.Equal(matches, CapturePolicy.Compile(pattern).IsMatch(displayName));

    [Fact]
    public void ExcludedLoggedData_IsReadFromProjectJson_OrUiPathsDefaults()
    {
        Assert.Equal(CapturePolicy.DefaultExclusions, CapturePolicy.ReadExcludedLoggedData(null));
        Assert.Equal(CapturePolicy.DefaultExclusions, CapturePolicy.ReadExcludedLoggedData(NewDirectory()));
        Assert.Equal(CapturePolicy.DefaultExclusions, CapturePolicy.ReadExcludedLoggedData(ProjectWith("{\"runtimeOptions\":{}}")));
        Assert.Equal(new[] { "Probe ?", "*vault*" }, CapturePolicy.ReadExcludedLoggedData(
            ProjectWith("{\"runtimeOptions\":{\"excludedLoggedData\":[\"Probe ?\",\"*vault*\",\"\",3]}}")));
        Assert.Empty(CapturePolicy.ReadExcludedLoggedData(ProjectWith("{\"runtimeOptions\":{\"excludedLoggedData\":[]}}")));
    }

    [Fact]
    public void ExcludedLoggedData_FallsBackToTheDefaults_AndWarns_WhenProjectJsonIsBroken()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using var scope = new RuntimeScope(host);

        var patterns = CapturePolicy.ReadExcludedLoggedData(ProjectWith("{ not json"));

        Assert.Equal(CapturePolicy.DefaultExclusions, patterns);
        Assert.Contains(((RecordingExecutorRuntime)(object)host).Messages, m => m.Contains("could not read excludedLoggedData"));
    }

    // ---------- capture through a running workflow

    [Fact]
    public void Capture_KeepsInputs_DropsSensitiveNamesAndOutputs_AndRedactsSensitiveTypes()
    {
        var recorder = Register();

        Run(Probe.Create("Probe"));

        var closed = recorder.At("Closed");
        Assert.Equal("hello", closed["Message"]);
        Assert.False(closed.ContainsKey("Attempts")); // InOut can carry what the activity wrote: an output
        Assert.Equal("[redacted:NetworkCredential]", closed["Login"]);
        Assert.Equal("[redacted:SecureString]", closed["Pin"]);
        Assert.False(closed.ContainsKey("Password"));
        Assert.False(closed.ContainsKey("Fetched")); // an output
        Assert.Equal("DataTable(rows: 2; columns: Name:String, Amount:Decimal)", recorder.Redaction!.Format(closed["Orders"]));
        Assert.Equal("DataRow(columns: Name:String, Amount:Decimal)", recorder.Redaction.Format(closed["Line"]));
        Assert.Equal("System.InvalidOperationException: boom", recorder.Redaction.Format(closed["Error"]));
        Assert.Equal("2026-12-16T10:30:00.0000000Z", recorder.Redaction.Format(closed["When"]));
        Assert.DoesNotContain(Secret, recorder.Redaction.Format(closed["Payload"]));
        Assert.All(closed.Values, v => Assert.DoesNotContain(Secret, recorder.Redaction.Format(v)));
    }

    [Fact]
    public void Capture_IncludesOutputs_OnlyWhenTheProjectAsksForThem()
    {
        var settings = new DictionarySettingsReader(new Dictionary<string, object>
        {
            [SuperExtensionsSettingKeys.CaptureOutputArguments] = true,
        });
        var recorder = new ArgumentRecorder();
        var root = Probe.Create("Probe");
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: true, projectSettings: settings).Invoke();

        var closed = recorder.At("Closed");
        Assert.Equal("fetched", closed["Fetched"]);
        Assert.Equal("0", closed["Attempts"]);
        Assert.All(closed.Values, value => Assert.IsType<string>(value));
        Assert.False(closed.ContainsKey("Password"));
        Assert.Equal("[redacted:NetworkCredential]", closed["Login"]);
    }

    [Theory]
    [InlineData("Private: read the vault")]
    [InlineData("Type the Password")]
    public void Capture_SendsNoValues_ForActivitiesUiPathsDefaultsExclude(string displayName)
    {
        var recorder = Register();

        Run(Probe.Create(displayName));

        Assert.NotEmpty(recorder.Calls);
        Assert.All(recorder.Calls, c => Assert.Empty(c.Arguments));
    }

    [Fact]
    public void Capture_SendsNoValues_WhenTheActivityIsPrivate()
    {
        var recorder = Register();
        var probe = Probe.Create("Probe");
        probe.Private = true;

        Run(probe);

        Assert.NotEmpty(recorder.Calls);
        Assert.All(recorder.Calls, c => Assert.Empty(c.Arguments));
    }

    [Fact]
    public void Capture_HonoursTheProjectsOwnExcludedLoggedData()
    {
        string project = ProjectWith("{\"runtimeOptions\":{\"excludedLoggedData\":[\"Probe ?\"]}}");
        CapturePolicy.SelfHostedProjectDirectory = () => project;
        var recorder = Register();

        Run(new Sequence { Activities = { Probe.Create("Probe 1"), Probe.Create("Private: kept") } });

        Assert.All(recorder.Calls.Where(c => c.DisplayName == "Probe 1"), c => Assert.Empty(c.Arguments));
        // The project's list replaces UiPath's defaults, so "Private:*" no longer applies.
        Assert.Equal("hello", recorder.Calls.Single(c => c.DisplayName == "Private: kept" && c.State == "Closed").Arguments["Message"]);
    }

    [Fact]
    public void Capture_UnderARobot_ReadsExcludedLoggedData_FromTheProcessFolderTheRobotReports()
    {
        string project = ProjectWith("{\"runtimeOptions\":{\"excludedLoggedData\":[\"Probe ?\"]}}");
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        ((RecordingExecutorRuntime)(object)host).JobInformation = FakeJobInformation.Create(project);
        var recorder = Register();
        var root = new Sequence { Activities = { new SuperInitialize(), Probe.Create("Probe 1"), Probe.Create("Private: kept") } };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(host); // the Robot provides IExecutorRuntime as a workflow extension

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Contains(recorder.Calls, c => c.DisplayName == "Probe 1");
        Assert.All(recorder.Calls.Where(c => c.DisplayName == "Probe 1"), c => Assert.Empty(c.Arguments));
        Assert.Equal("hello", recorder.Calls.Single(c => c.DisplayName == "Private: kept" && c.State == "Closed").Arguments["Message"]);
    }

    [Fact]
    public void BufferedRecordsContainIdentityOnlyAndOptInStartsAtBinding()
    {
        var recorder = Register();
        var root = new Sequence
        {
            Activities = { Probe.Create("Earlier"), new SuperInitialize(), Probe.Create("Later") }
        };
        new WorkflowInvoker(root).Invoke(TimeSpan.FromSeconds(30));
        Assert.Empty(Assert.Single(recorder.Calls, c => c.DisplayName == "Earlier" && c.State == "Closed").Arguments);
        var after = Assert.Single(recorder.Calls, c => c.DisplayName == "Later" && c.State == "Closed");
        Assert.Equal("hello", after.Arguments["Message"]);
    }

    [Fact]
    public void CaptureProfile_NeverMaterializesValuesEagerly()
    {
        var dispatcher = new ExtensionDispatchTrackingParticipant(new Sequence(), captureArguments: true);

        var query = Assert.Single(dispatcher.TrackingProfile.Queries.OfType<ActivityStateQuery>());
        Assert.Empty(query.Arguments);
        Assert.Empty(query.Variables);
        var lifetime = Assert.Single(dispatcher.TrackingProfile.Queries.OfType<WorkflowInstanceQuery>());
        Assert.Contains(WorkflowInstanceStates.Persisted, lifetime.States);
        Assert.Contains(WorkflowInstanceStates.Unloaded, lifetime.States);
        Assert.Contains(WorkflowInstanceStates.Aborted, lifetime.States);
    }

    // ---------- helpers

    internal static SecureString SecureText(string text)
    {
        var secure = new SecureString();
        foreach (char c in text)
        {
            secure.AppendChar(c);
        }
        secure.MakeReadOnly();
        return secure;
    }

    internal static DataTable Orders()
    {
        var table = new DataTable("Orders");
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Amount", typeof(decimal));
        table.Rows.Add("first", 1.5m);
        table.Rows.Add(Secret, 2m);
        return table;
    }

    private static ArgumentRecorder Register()
    {
        var recorder = new ArgumentRecorder();
        SuperExtensions.Register(recorder);
        return recorder;
    }

    private static void Run(Activity root)
    {
        var invoker = new WorkflowInvoker(root);
        invoker.UseSuperExtensions(root, captureArguments: true);
        invoker.Invoke();
    }

    private string NewDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "super-dp01-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        _directories.Add(directory);
        return directory;
    }

    private string ProjectWith(string json)
    {
        string directory = NewDirectory();
        File.WriteAllText(Path.Combine(directory, "project.json"), json);
        return directory;
    }

    private sealed class ThrowingGetter
    {
        public int Reads { get; private set; }

        public string Value
        {
            get
            {
                Reads++;
                throw new InvalidOperationException("a getter ran");
            }
        }

        public override string ToString() => nameof(ThrowingGetter);
    }

    private sealed class ThrowingToString
    {
        public override string ToString() => throw new InvalidOperationException("no");
    }

    private sealed record ApiAuth(string ClientId, string ClientSecret);

    private readonly record struct LoginPair(string User, string Password);

    private struct PlainLogin
    {
        public string User { get; set; }

        public string Password { get; set; }

        public override string ToString() => $"{User}:{Password}";
    }

    private sealed class LeakyGetter
    {
        public string Value => throw new InvalidOperationException("invalid credential: " + Secret);
    }

    /// <summary>A list that can't be read, whose own string form is a secret.</summary>
    public sealed class Envelope<T>
    {
        public T? Value { get; set; }
    }

    public readonly struct Blob : IFormattable
    {
        public Blob(byte[] raw) => Raw = raw;

        public byte[] Raw { get; }

        public string ToString(string? format, IFormatProvider? formatProvider) => Convert.ToBase64String(Raw);
    }

    public sealed class LabelLast
    {
        public string? Value { get; set; }

        public string? Name { get; set; }
    }

    public sealed record KeyHolder
    {
        public object? Owner { get; init; }
    }

    private sealed class SecretJObject : JObject
    {
    }

    private sealed class GenericOnlyReadOnlyMap : IReadOnlyDictionary<string, string>
    {
        private readonly IReadOnlyDictionary<string, string> _entries;

        public GenericOnlyReadOnlyMap(IReadOnlyDictionary<string, string> entries) => _entries = entries;

        public string this[string key] => _entries[key];
        public IEnumerable<string> Keys => _entries.Keys;
        public IEnumerable<string> Values => _entries.Values;
        public int Count => _entries.Count;
        public bool ContainsKey(string key) => _entries.ContainsKey(key);
        public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string value) => _entries.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _entries.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class GenericOnlyMap : IDictionary<string, string>
    {
        private readonly IDictionary<string, string> _entries = new Dictionary<string, string>();

        public string this[string key] { get => _entries[key]; set => _entries[key] = value; }
        public ICollection<string> Keys => _entries.Keys;
        public ICollection<string> Values => _entries.Values;
        public int Count => _entries.Count;
        public bool IsReadOnly => false;
        public void Add(string key, string value) => _entries.Add(key, value);
        public void Add(KeyValuePair<string, string> item) => _entries.Add(item);
        public void Clear() => _entries.Clear();
        public bool Contains(KeyValuePair<string, string> item) => _entries.Contains(item);
        public bool ContainsKey(string key) => _entries.ContainsKey(key);
        public void CopyTo(KeyValuePair<string, string>[] array, int arrayIndex) => _entries.CopyTo(array, arrayIndex);
        public bool Remove(string key) => _entries.Remove(key);
        public bool Remove(KeyValuePair<string, string> item) => _entries.Remove(item);
        public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string value) => _entries.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _entries.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class JsonStringForm
    {
        public override string ToString() => "{\"Password\":\"" + Secret + "\"}";
    }

    private sealed class PlainStringForm
    {
        public override string ToString() => "plain words";
    }

    private enum LabelField
    {
        Name,
        Header,
    }

    private sealed class CutNamed
    {
        internal int Reads;

        [JsonPropertyName("[truncated]")]
        public string Data
        {
            get
            {
                Reads++;
                return "x";
            }
        }
    }

    private class NamedBase
    {
        public string Name => "base";

        public string Value => "v";
    }

    private sealed class HidingName : NamedBase
    {
        public new int Name => 5;
    }

    private sealed class SharedJsonName
    {
        [JsonPropertyName("Header")]
        public string First => "Authorization";

        [JsonPropertyName("Header")]
        public string Second => "Counter";
    }

    private sealed class RenamedLabel
    {
        [JsonPropertyName("Name")]
        public string Label => "password";

        public string Name => "Counter";

        public string Value => Secret;
    }

    private sealed class JsonNamedData
    {
        private readonly Counting<string> _data = new("x");

        [JsonPropertyName("{\"a\":1,\"a\":2}")]
        public IEnumerable<string> Data => _data;

        public int Reads() => _data.Read;
    }

    private sealed class RenamedValue
    {
        private readonly Counting<string> _key = new("x");

        public IEnumerable<string> Key => _key;

        [JsonPropertyName("Value")]
        public string Password => Secret;

        public int Reads() => _key.Read;
    }

    private sealed class GuardedLogin
    {
        private int _reads;

        public string User => "ana";

        public IEnumerable<string> Password
        {
            get
            {
                _reads++;
                return new[] { Secret };
            }
        }

        public int Reads() => _reads;
    }

    private sealed class GuardedPair
    {
        private readonly string _name;
        private int _reads;

        public GuardedPair(string name) => _name = name;

        public IEnumerable<string> Value
        {
            get
            {
                _reads++;
                return new[] { "x" };
            }
        }

        public string Name => _name;

        public int Reads() => _reads;
    }

    private sealed class Group : IGrouping<string, string>
    {
        private readonly IEnumerable<string> _items;

        public Group(string key, IEnumerable<string> items)
        {
            Key = key;
            _items = items;
        }

        public string Key { get; }

        public IEnumerator<string> GetEnumerator() => _items.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CountingLabel
    {
        public int Reads { get; private set; }

        public string Text
        {
            get
            {
                Reads++;
                return "password";
            }
        }
    }

    private sealed class LongNamed
    {
        private const string Ten = "nnnnnnnnnn";
        private const string Hundred = Ten + Ten + Ten + Ten + Ten + Ten + Ten + Ten + Ten + Ten;

        [JsonPropertyName(Hundred + Hundred)]
        public object? Field { get; set; }
    }

    private sealed class Deferred : Lazy<string>
    {
        public Deferred(Func<string> factory)
            : base(factory)
        {
        }
    }

    /// <summary>A tuple that holds itself.</summary>
    private sealed class SelfTuple : System.Runtime.CompilerServices.ITuple
    {
        public int Length => 1;

        public object? this[int index] => this;
    }

    /// <summary>The same text without end; reading far past the limit fails the test rather than hanging it.</summary>
    private sealed class Counting<T> : IEnumerable<T>
    {
        private readonly T _item;

        public Counting(T item) => _item = item;

        public int Read { get; private set; }

        public IEnumerator<T> GetEnumerator()
        {
            while (true)
            {
                if (++Read > 1_000)
                {
                    throw new InvalidOperationException("read far past the limit");
                }
                yield return _item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Nulls without end; reading far past the limit on values fails the test rather than hanging it.</summary>
    private sealed class EndlessNulls : IEnumerable<object?>
    {
        public int Read { get; private set; }

        public IEnumerator<object?> GetEnumerator()
        {
            while (true)
            {
                if (++Read > 50_000)
                {
                    throw new InvalidOperationException("read far past the limit");
                }
                yield return null;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public readonly record struct Price(decimal Amount, string Currency, string ApiKey) : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => $"{Amount} {Currency} {ApiKey}";
    }

    public sealed class BadgeId
    {
        public override string ToString() => Secret;
    }

    public sealed class RenamedLogin
    {
        [JsonPropertyName("user")]
        public string? UserName { get; set; }

        [JsonPropertyName("value")]
        public string? Password { get; set; }
    }

    private sealed class BrokenList : IEnumerable<string>
    {
        public IEnumerator<string> GetEnumerator() => throw new InvalidOperationException("broken: " + Secret);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() => Secret;
    }

    public class BaseDto
    {
        public string? Value { get; set; }
    }

    public sealed class SensitiveDto : BaseDto
    {
    }

    private static Node Cycle()
    {
        var a = new Node { Name = "a" };
        a.Next = new Node { Name = "b", Next = a };
        return a;
    }

    private sealed class Node
    {
        public string? Name { get; set; }

        public Node? Next { get; set; }
    }
}

/// <summary>An activity with an argument of every kind DP-01 cares about.</summary>
public sealed class Probe : CodeActivity
{
    public InArgument<string> Message { get; set; } = new();
    public InArgument<string> Password { get; set; } = new();
    public InArgument<NetworkCredential> Login { get; set; } = new();
    public InArgument<SecureString> Pin { get; set; } = new();
    public InArgument<DataTable> Orders { get; set; } = new();
    public InArgument<DataRow> Line { get; set; } = new();
    public InArgument<JObject> Payload { get; set; } = new();
    public InArgument<Exception> Error { get; set; } = new();
    public InArgument<DateTime> When { get; set; } = new();
    public InOutArgument<int> Attempts { get; set; } = new();
    public OutArgument<string> Fetched { get; set; } = new();

    /// <summary>Studio's "Private" checkbox, as UiPath activities expose it.</summary>
    public bool Private { get; set; }

    public static Probe Create(string displayName)
    {
        var table = SafeCaptureTests.Orders();
        return new Probe
        {
            DisplayName = displayName,
            Message = new InArgument<string>("hello"),
            Password = new InArgument<string>(SafeCaptureTests.Secret),
            Login = new InArgument<NetworkCredential>(_ => new NetworkCredential("ana", SafeCaptureTests.Secret)),
            Pin = new InArgument<SecureString>(_ => SafeCaptureTests.SecureText(SafeCaptureTests.Secret)),
            Orders = new InArgument<DataTable>(_ => table),
            Line = new InArgument<DataRow>(_ => table.Rows[1]),
            Payload = new InArgument<JObject>(_ => JObject.Parse($"{{\"user\":\"ana\",\"token\":\"{SafeCaptureTests.Secret}\"}}")),
            Error = new InArgument<Exception>(_ => new InvalidOperationException("boom")),
            When = new InArgument<DateTime>(new DateTime(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc)),
            Attempts = new InOutArgument<int>(), // unbound: its value is the default
            Fetched = new OutArgument<string>(),
        };
    }

    protected override void Execute(CodeActivityContext context)
    {
        Fetched.Set(context, "fetched");
    }
}

/// <summary>
/// Records the arguments every <see cref="Probe"/> callback receives. Its constructor isn't public, so extension
/// discovery doesn't register it in other tests.
/// </summary>
public sealed class ArgumentRecorder : IActivityExtension
{
    internal ArgumentRecorder()
    {
    }

    public List<(string DisplayName, string State, IReadOnlyDictionary<string, object?> Arguments)> Calls { get; } = new();

    public ValueRedaction? Redaction { get; private set; }

    public string Name => "ArgumentRecorder";
    public Type DeclaringType => typeof(ArgumentRecorder);
    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";
    public IReadOnlyList<ExtensionPropertyDefinition> Properties { get; } = Array.Empty<ExtensionPropertyDefinition>();
    public bool CapturesArguments => true;

    public bool AppliesTo(Activity activity) => activity is Probe;

    public void OnBeforeExecute(ExtensionExecutionContext context) => Record(context);

    public void OnAfterExecute(ExtensionExecutionContext context) => Record(context);

    public IReadOnlyDictionary<string, object?> At(string state) => Calls.Single(c => c.State == state).Arguments;

    private void Record(ExtensionExecutionContext context)
    {
        Redaction = context.Redaction;
        Calls.Add((context.Activity.Name, context.State, new Dictionary<string, object?>(context.Arguments)));
    }
}

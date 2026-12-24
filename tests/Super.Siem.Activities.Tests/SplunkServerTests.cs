using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.OpenTelemetry.Activities.Tests;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>
/// The sink against Splunk Enterprise in a container. tools/integration/splunk starts it, after its user has
/// accepted the terms of Splunk. Every other test uses <see cref="HecServer"/>.
/// </summary>
public sealed class SplunkServerTests : IDisposable
{
    private const string Url = "SUPER_SPLUNK_URL", Index = "super_test";
    private readonly HttpClient _api = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly List<string> _reports = [];
    private readonly string _run = "run-" + Guid.NewGuid().ToString("N")[..12];

    private static string Read(string name) => Environment.GetEnvironmentVariable("SUPER_SPLUNK_" + name)!;

    public SplunkServerTests() => _api.DefaultRequestHeaders.Authorization =
        new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:" + Read("PASSWORD"))));

    public void Dispose() => _api.Dispose();

    [IntegrationFact(Url)]
    public async Task ARecordArrivesWithItsNamesAndItsTime()
    {
        await CreateIndex();
        var time = new DateTime(DateTime.UtcNow.AddMinutes(-5).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc).AddMilliseconds(125);
        foreach (bool compress in new[] { false, true })
            await Export(await CreateToken(acknowledge: false), acknowledge: false, compress, Item(time));

        var found = await Search(2);
        Assert.All(found, row => Assert.Equal((Index, "super:security", _run, "robot-host"),
            (row["index"], row["sourcetype"], row["source"], row["host"])));
        Assert.All(found, row => Assert.Equal(((DateTimeOffset)time).ToUnixTimeMilliseconds(),
            (long)(1000 * decimal.Parse(row["epoch"], CultureInfo.InvariantCulture))));
        Assert.Empty(_reports);
    }

    [IntegrationFact(Url)]
    public async Task NothingIsLostWhenSplunkRestartsWhileEventsWaitForTheirAcknowledgement()
    {
        await CreateIndex();
        string token = await CreateToken(acknowledge: true);
        var events = Enumerable.Range(0, 2000).Select(_ => Item(DateTime.UtcNow)).ToArray();
        await Export(token, acknowledge: true, compress: false, events[..200]);
        var rest = Export(token, acknowledge: true, compress: false, events[200..]);
        await Post("/services/server/control/restart", []);
        await rest;

        var expected = events.Select(item => JsonDocument.Parse(item.Properties["Record"]).RootElement.GetProperty(SecurityRecord.Prefix + "id").GetString()!).ToHashSet();
        Assert.Equal(expected, (await Search(expected.Count)).Select(row => row["event_id"]).ToHashSet());
    }

    [IntegrationFact(Url)]
    public async Task ADisabledTokenAndAnUnknownIndexAreRefusedAsDocumented()
    {
        await CreateIndex();
        string name = _run + "-disabled", token = await CreateToken(acknowledge: false, name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Export(token, false, false,
            Item(DateTime.UtcNow), new SplunkTarget("not_there", null).Apply(Item(DateTime.UtcNow)), Item(DateTime.UtcNow), Item(DateTime.UtcNow)));
        Assert.Contains("code 7", Assert.Single(_reports));
        // Only the refused event is missing.
        Assert.Equal(3, (await Search(3)).Count);

        await Post($"/services/data/inputs/http/{name}/disable", []);
        _reports.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Export(token, false, false, Item(DateTime.UtcNow)));
        Assert.StartsWith("Splunk refused the token", Assert.Single(_reports));
    }

    private async Task Export(string token, bool acknowledge, bool compress, params SinkEvent[] batch)
    {
        using var sink = new SplunkSink(new(new Uri(Read("URL") + "/services/collector/event"), token,
            new(Index, "super:security", _run, "robot-host"), compress, acknowledge),
            new SecurityHttp(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, "Splunk", (message, _) => _reports.Add(message)));
        await sink.ExportAsync(batch, default);
    }

    private static SinkEvent Item(DateTime time) => new(SecurityRecord.Name, new Dictionary<string, string>
    {
        ["Record"] = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            [Security + "time"] = time.ToString("O"), [Security + "id"] = Guid.NewGuid().ToString(), [SecurityRecord.Name] = "test"
        })
    }, time);

    private async Task<JsonElement> Post(string path, Dictionary<string, string> form)
    {
        form["output_mode"] = "json";
        using var response = await _api.PostAsync(Read("API") + path, new FormUrlEncodedContent(form));
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {text}");
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    private async Task CreateIndex()
    {
        using var existing = await _api.GetAsync($"{Read("API")}/services/data/indexes/{Index}");
        if (!existing.IsSuccessStatusCode) await Post("/services/data/indexes", new() { ["name"] = Index });
    }

    private async Task<string> CreateToken(bool acknowledge, string? name = null)
    {
        name ??= $"{_run}-{Guid.NewGuid():N}";
        var created = await Post("/services/data/inputs/http", new()
        {
            ["name"] = name, ["index"] = "main", ["indexes"] = "main," + Index, ["useACK"] = acknowledge ? "1" : "0"
        });
        return created.GetProperty("entry"u8)[0].GetProperty("content"u8).GetProperty("token"u8).GetString()!;
    }

    /// <summary>The events of this test. An event can take a moment before a search finds it.</summary>
    private async Task<List<Dictionary<string, string>>> Search(int count)
    {
        for (var wait = Stopwatch.StartNew(); ; await Task.Delay(1000))
        {
            var rows = new List<Dictionary<string, string>>();
            try
            {
                var answer = await Post("/services/search/jobs", new()
                {
                    ["exec_mode"] = "oneshot", ["count"] = "0",
                    ["search"] = $"search index={Index} source={_run} earliest=-1h | eval epoch=strftime(_time, \"%s.%3N\") | dedup event_id | table epoch index sourcetype source host event_id"
                });
                rows = answer.GetProperty("results"u8).Deserialize<List<Dictionary<string, string>>>()!;
            }
            // The management port also restarts.
            catch (Exception) when (wait.Elapsed < TimeSpan.FromMinutes(1)) { }
            if (rows.Count >= count || wait.Elapsed > TimeSpan.FromMinutes(2)) return rows;
        }
    }
}

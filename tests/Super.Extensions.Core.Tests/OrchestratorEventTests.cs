using System.Net;
using System.Text.Json;
using Super.Orchestrator;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Extensions.Core.Tests;

/// <summary>Windows over the audit and job lists while they change, and the one change that the client can make.</summary>
public sealed class OrchestratorEventTests : IDisposable
{
    private static readonly OrchestratorDeployment OnPremises = OrchestratorDeployment.Standalone(new Uri("https://orch.example/robot/"));
    private readonly OrchestratorModel _model = new();
    private readonly OrchestratorFixture _wire = new();
    private readonly DateTimeOffset _from, _to;

    public OrchestratorEventTests()
    {
        (_from, _to) = (_model.Now.AddHours(-1), _model.Now.AddMinutes(-1));
        _wire.Reply = (request, _) =>
        {
            var (status, json) = _model.Answer(request.Method, request.Uri.AbsoluteUri, request.Content ?? "");
            var response = Json(json, status);
            response.Headers.Date = _model.Now;
            if (status == 429) response.Headers.TryAddWithoutValidation("Retry-After", "7");
            return Task.FromResult(response);
        };
    }

    public void Dispose() => _wire.Dispose();

    private Task<OrchestratorWindow> Read(OrchestratorEventList list, DateTimeOffset? minimum = null) => list.Read(_from, _to, minimum ?? _to, default);

    private static IEnumerable<int> Ids(OrchestratorWindow window) => window.Records.Select(item => item.GetProperty("Id").GetInt32());

    private OrchestratorEventList List(OrchestratorClient client, bool jobs) => jobs ? client.JobEvents(Folder) : client.TenantAudit();

    private void Add(bool jobs, int id, DateTimeOffset time)
    {
        if (jobs) _model.AddJob(time, id: id);
        else _model.AddAudit(time, id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordThatArrivesBetweenTwoPagesIsNeitherLostNorRepeated(bool jobs)
    {
        for (var id = 1000; id < 1250; id++) Add(jobs, id, _from.AddSeconds(id - 1000));
        var arrivals = 0;
        // A record of another server node becomes visible late. It has a lower ID and moves all later ones.
        _model.After = url =>
        {
            if (url.Contains("$skip=99&") && arrivals++ == 0) Add(jobs, 7, _from.AddSeconds(1));
        };
        using var client = _wire.Bind();
        var window = await Read(List(client, jobs));
        Assert.Equal([7, .. Enumerable.Range(1000, 250)], Ids(window));
        Assert.Equal(_to, window.To);
        // Two pages, then the third shows the gap, and then all three again.
        Assert.Equal(6, _model.Requests.Count);
    }

    [Fact]
    public async Task AJobThatLeavesTheWindowDoesNotHideTheNextOne()
    {
        for (var id = 1; id <= 150; id++) _model.AddJob(_from.AddHours(-2), _from.AddSeconds(id), id: id);
        var left = 0;
        // Orchestrator writes a new start time when a suspended job resumes.
        _model.After = url =>
        {
            if (url.Contains("$skip=0&") && left++ == 0) _model.Jobs[3]["StartTime"] = OrchestratorModel.Time(_model.Now);
        };
        using var client = _wire.Bind();
        Assert.Equal(Enumerable.Range(1, 150).Except([4]), Ids(await Read(client.JobEvents(Folder))));
    }

    [Fact]
    public async Task AListThatNeverStandsStillFailsInsteadOfLosingRecords()
    {
        for (var id = 1000; id < 1200; id++) _model.AddAudit(_from.AddSeconds(1), id);
        var next = 999;
        _model.After = url => { if (url.Contains("$skip=0&")) _model.AddAudit(_from, next--); };
        using var client = _wire.Bind();
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => Read(client.TenantAudit()));
        Assert.Contains("changed while they were read", error.Message);
        Assert.Equal(10, _model.Requests.Count);
    }

    [Fact]
    public async Task EachOfTheThreeTimesPutsAJobInTheWindowAndNoArgumentIsRequested()
    {
        var day = _from.AddDays(-1);
        _model.AddJob(_from, id: 1);
        _model.AddJob(day, _from.AddSeconds(1), id: 2);
        _model.AddJob(day, day, _to.AddTicks(-1), "Successful", id: 3);
        _model.AddJob(day, day, _to, "Successful", id: 4);
        _model.AddJob(_from.AddTicks(-1), id: 5);
        using var client = _wire.Bind();
        Assert.Equal([1, 2, 3], Ids(await Read(client.JobEvents(Folder))));
        Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(Assert.Single(_wire.Sent).Folders));
        Assert.All(_model.Requests, request => Assert.DoesNotMatch("Argument|Export|Info|Environment", request.Url));
        Assert.Contains("$top=100&", _model.Requests[0].Url);
    }

    [Fact]
    public async Task TheAuditOfATenantNeverAsksForTheParametersOfACall()
    {
        _model.AddAudit(_from);
        using var client = _wire.Bind();
        var record = Assert.Single((await Read(client.TenantAudit())).Records);
        Assert.DoesNotContain("parameters-marker", record.GetRawText());
        Assert.DoesNotContain("Parameters", _model.Requests[0].Url);
        Assert.Empty(Assert.Single(_wire.Sent).Folders);
    }

    [Fact]
    public async Task ALargeWindowEndsEarlierButNeverBeforeTheMinimum()
    {
        // 5,400 records in the first six minutes of the hour.
        for (var id = 1; id <= 5400; id++) _model.AddAudit(_from.AddMilliseconds(id * 60), id);
        using var client = _wire.Bind();
        var window = await Read(client.TenantAudit(), _from.AddSeconds(1));
        Assert.InRange(window.To, _from.AddMinutes(1), _from.AddMinutes(5));
        Assert.Equal(_model.TenantAudits.Count(item => DateTimeOffset.Parse((string)item["ExecutionTime"]!) < window.To), window.Records.Count);
        var full = await Read(client.TenantAudit(), _from.AddMinutes(10));
        Assert.Equal((_from.AddMinutes(10), 5400), (full.To, full.Records.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALongAuditOfAnOrganizationComesInParts(bool unified)
    {
        // As above, and with more than 5,000 records in one second.
        for (var i = 0; i < 5400; i++) Add(_from.AddMilliseconds(i * 60), i);
        for (var i = 5400; i < 10500; i++) Add(_from.AddMinutes(20).AddTicks(i), i);
        void Add(DateTimeOffset time, int i)
        {
            if (unified) _model.AddUnifiedAudit(time, $"{i:00000}");
            else _model.AddOrganizationAudit(time, $"{i:00000}");
        }
        using var client = _wire.Bind();
        var list = unified ? client.UnifiedOrganizationAudit() : client.OrganizationAudit(null);
        var (from, parts) = (_from, new List<OrchestratorWindow>());
        while (from < _to)
        {
            parts.Add(await list.Read(from, _to, from.AddSeconds(1), default));
            Assert.True(parts[^1].To > from);
            from = parts[^1].To;
        }
        Assert.Equal(_to, from);
        Assert.InRange(parts[0].To, _from.AddMinutes(1), _from.AddMinutes(5.5));
        Assert.InRange(parts[0].Records.Count, 1, 5000);
        Assert.Contains(parts, part => part.Records.Count == 5100);
        Assert.Equal(Enumerable.Range(0, 10500).Select(i => $"{i:00000}"),
            parts.SelectMany(part => part.Records).Select(item => item.GetProperty(unified ? "id" : "message").GetString()!));
        // The older audit is read once. A request for an earlier time reads it again.
        if (unified) return;
        var requests = _model.Requests.Count;
        Assert.InRange(requests, 105, 110);
        Assert.Equal(_from.AddMinutes(2), (await list.Read(_from, _from.AddMinutes(2), _from.AddSeconds(1), default)).To);
        Assert.True(_model.Requests.Count > requests);
    }

    [Fact]
    public async Task ARateLimitDelaysTheNextPageAndTheWindowCompletes()
    {
        for (var id = 1; id <= 150; id++) _model.AddAudit(_from, id);
        var refused = 0;
        _model.Before = url => url.Contains("$skip=99&") && refused++ < 2 ? (429, "{}") : null;
        using var client = _wire.Bind();
        Assert.Equal(150, (await Read(client.TenantAudit())).Records.Count);
        Assert.Equal(2, _wire.Waits.Count);
        Assert.All(_wire.Waits, wait => Assert.InRange(wait, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(8)));
    }

    [Theory]
    [InlineData("""{"@odata.count":2,"value":[{"Id":2},{"Id":1}]}""")]
    [InlineData("""{"@odata.count":1,"value":[{"Key":"none"}]}""")]
    [InlineData("""{"value":[]}""")]
    [InlineData("[]")]
    public async Task AnUnexpectedListIsAnError(string json)
    {
        _model.Before = _ => (200, json);
        using var client = _wire.Bind();
        await Assert.ThrowsAsync<OrchestratorException>(() => Read(client.TenantAudit()));
        await Assert.ThrowsAsync<OrchestratorException>(() => Read(client.UnifiedOrganizationAudit()));
        await Assert.ThrowsAsync<OrchestratorException>(() => Read(client.OrganizationAudit(null)));
    }

    [Fact]
    public async Task TheTimeComesFromTheAnswerOfOrchestratorAndNotFromTheTokenServer()
    {
        _wire.Now = _model.Now.AddDays(3);
        using var client = _wire.Bind("OR.Default");
        foreach (var list in new[] { client.TenantAudit(), client.JobEvents(Folder), client.OrganizationAudit(null), client.UnifiedOrganizationAudit() })
        {
            _model.Now = _model.Now.AddMinutes(1);
            Assert.Equal(_model.Now, await list.Now(default));
        }
        _wire.Reply = (_, _) => Task.FromResult(Json(Empty));
        await Assert.ThrowsAsync<OrchestratorException>(() => client.TenantAudit().Now(default));
    }

    [Fact]
    public async Task TheOrganizationAuditIsReadBackToTheStartWhileNewRecordsArrive()
    {
        for (var i = 0; i < 260; i++) _model.AddOrganizationAudit(_from.AddSeconds(i), $"event {i:000}");
        _model.AddOrganizationAudit(_from.AddSeconds(-1), "too old");
        for (var i = 0; i < 300; i++) _model.AddOrganizationAudit(_from.AddDays(-i - 1), "older");
        // More than one page arrives between two requests, so the second page holds only new records.
        _model.After = _ => { for (var i = 0; i < 130 && _model.Requests.Count < 3; i++) _model.AddOrganizationAudit(_to.AddSeconds(i), "late " + i); };
        using var client = _wire.Bind();
        var window = await Read(client.OrganizationAudit(null));
        Assert.Equal(Enumerable.Range(0, 260).Select(i => $"event {i:000}"), window.Records.Select(item => item.GetProperty("message").GetString()!));
        Assert.All(_model.Requests, request => Assert.StartsWith("https://cloud.uipath.com/acme/audit_/api/auditlogs?language=en&top=100&", request.Url));
    }

    [Fact]
    public async Task EqualTimesAtTheEndOfAPageAreReadAgain()
    {
        for (var i = 0; i < 95; i++) _model.AddOrganizationAudit(_from.AddMinutes(1).AddTicks(-i), "first " + i);
        for (var i = 0; i < 10; i++) _model.AddOrganizationAudit(_from.AddSeconds(5), "same " + i);
        // The server returns the ten in the opposite order for the second page.
        _model.After = _ => _model.OrganizationAudits.Reverse(95, 10);
        using var client = _wire.Bind();
        Assert.Equal(105, (await Read(client.OrganizationAudit(null))).Records.Count);
    }

    [Fact]
    public async Task RecordsThatArriveBetweenTwoPagesStayInTheOrderOfTheirTimes()
    {
        for (var i = 0; i < 4960; i++) _model.AddOrganizationAudit(_from.AddMilliseconds(i * 60), $"event {i:0000}");
        // They are newer than all others, in the same window and more than one page.
        _model.After = _ =>
        {
            for (var i = 0; i < 150 && _model.Requests.Count == 1; i++) _model.AddOrganizationAudit(_from.AddMinutes(20).AddSeconds(i), "late " + i);
        };
        using var client = _wire.Bind();
        var list = client.OrganizationAudit(null);
        var messages = new List<string>();
        for (var (from, parts) = (_from, 0); from < _to; parts++)
        {
            var part = await list.Read(from, _to, from.AddSeconds(1), default);
            var times = part.Records.Select(item => DateTimeOffset.Parse(item.GetProperty("createdOn").GetString()!)).ToArray();
            Assert.Equal(times.Order(), times);
            Assert.All(times, time => Assert.InRange(time, from, part.To.AddTicks(-1)));
            messages.AddRange(part.Records.Select(item => item.GetProperty("message").GetString()!));
            from = part.To;
            Assert.True(parts > 0 || from < _to, "One part would not check the border between two.");
        }
        Assert.Equal(Enumerable.Range(0, 4960).Select(i => $"event {i:0000}"), messages.Take(4960));
        Assert.All(messages.Skip(4960), message => Assert.StartsWith("late ", message));
        Assert.True(messages.Count > 4960);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(100, 3)]
    [InlineData(101, 0)]
    [InlineData(101, 3)]
    [InlineData(201, 0)]
    [InlineData(201, 3)]
    [InlineData(350, 0)]
    [InlineData(350, 3)]
    public async Task MoreEqualTimesThanAPageHoldsAreAllReadInAnyOrder(int same, int others)
    {
        for (var i = 0; i < others; i++) _model.AddOrganizationAudit(_from.AddSeconds(i), "old " + i);
        for (var i = 0; i < same; i++) _model.AddOrganizationAudit(_from.AddSeconds(5), "same " + i);
        // Two equal entries on one page do not look like a lost one.
        if (others > 0) _model.OrganizationAudits.Insert(others, _model.OrganizationAudits[others].DeepClone().AsObject());
        for (var i = 0; i < others; i++) _model.AddOrganizationAudit(_from.AddSeconds(10 + i), "new " + i);
        var twins = others > 0 ? 1 : 0;
        // Each answer has the equal entries in the opposite order of the one before.
        _model.After = _ =>
        {
            _model.OrganizationAudits.Reverse(others, same + twins);
            if (others > 0 && _model.Requests.Count == 3) _model.AddOrganizationAudit(_to.AddSeconds(1), "after the window");
        };
        using var client = _wire.Bind();
        var messages = (await Read(client.OrganizationAudit(null))).Records.Select(item => item.GetProperty("message").GetString()!).ToArray();
        Assert.Equal(Enumerable.Range(0, others).Select(i => "old " + i), messages[..others]);
        Assert.Equal(Enumerable.Range(0, same).Select(i => "same " + i).Order(), messages[others..^others].Order());
        Assert.Equal(Enumerable.Range(0, others).Select(i => "new " + i), messages[^others..]);
        Assert.InRange(_model.Requests.Count, 1, 60);
    }

    [Fact]
    public async Task AnEntryThatNoPageShowsIsAnErrorAndNotAGap()
    {
        void Hide(DateTimeOffset time)
        {
            _model.OrganizationAudits.Clear();
            for (var i = 0; i < 150; i++) _model.AddOrganizationAudit(time, "same " + i);
            var hidden = _model.OrganizationAudits[0];
            // The first page has it at the end of the list, and every other page at the start.
            _model.Before = url =>
            {
                _model.OrganizationAudits.Remove(hidden);
                _model.OrganizationAudits.Insert(url.Contains("&skip=0&") ? 0 : 149, hidden);
                return null;
            };
        }
        Hide(_from.AddSeconds(5));
        using var client = _wire.Bind();
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => Read(client.OrganizationAudit(null)));
        Assert.Contains("page of the organization audit has the time 2026-12-01T11:00:05Z", error.Message);
        Assert.InRange(_model.Requests.Count, 10, 40);
        // Entries outside the window do not have to be complete.
        Hide(_to);
        Assert.Empty((await Read(client.OrganizationAudit(null))).Records);
        Hide(_from.AddTicks(-1));
        Assert.Empty((await Read(client.OrganizationAudit(null))).Records);
    }

    [Fact]
    public async Task AnOrganizationAuditThatLosesOrMixesRecordsIsRejected()
    {
        for (var i = 0; i < 150; i++) _model.AddOrganizationAudit(_from.AddSeconds(i), "event " + i);
        var removed = 0;
        _model.After = _ => { if (removed++ == 0) _model.OrganizationAudits.RemoveRange(140, 10); };
        using var client = _wire.Bind();
        Assert.Equal(140, (await Read(client.OrganizationAudit(null))).Records.Count);
        _model.Before = _ => (200, """{"totalCount":2,"results":[{"createdOn":"2026-12-01T11:00:00+00:00"},{"createdOn":"2026-12-01T11:30:00+00:00"}]}""");
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => Read(client.OrganizationAudit(null)));
        Assert.Contains("not sorted", error.Message);
    }

    [Theory]
    [InlineData("acme inc", "https://orch.example/robot/acme%20inc/audit_/api/auditlogs")]
    [InlineData("6BC22550-4ec9-489b-a7be-f3dd4b26a4f0", "https://orch.example/robot/audit_/api/auditlogs/6bc22550-4ec9-489b-a7be-f3dd4b26a4f0")]
    public void AStandaloneInstallationNeedsTheOrganization(string organization, string address)
    {
        using var client = _wire.Bind(tenant: OnPremises);
        Assert.Equal(address, client.OrganizationAudit(organization).Address);
        Assert.Throws<ArgumentException>(() => client.OrganizationAudit(" "));
        Assert.Throws<ArgumentException>(() => client.OrganizationAudit(".."));
        Assert.Throws<ArgumentException>(client.UnifiedOrganizationAudit);
        using var cloud = _wire.Bind();
        Assert.Throws<ArgumentException>(() => cloud.OrganizationAudit(organization));
    }

    [Fact]
    public void ARobotTokenCannotReadAnOrganization()
    {
        using var client = OrchestratorClient.FromRobot(OnPremises.BaseUrl, (_, _) => Task.FromResult("token"), HttpProfile.Resolve(_wire));
        Assert.Throws<InvalidOperationException>(() => client.OrganizationAudit("acme"));
        Assert.Throws<InvalidOperationException>(client.UnifiedOrganizationAudit);
    }

    [Fact]
    public async Task TheUnifiedAuditFollowsItsCursorOnOneHost()
    {
        for (var i = 0; i < 450; i++) _model.AddUnifiedAudit(_from.AddSeconds(i / 3), $"id-{i:000}");
        _model.AddUnifiedAudit(_to, "at the end");
        _model.After = _ => _model.AddUnifiedAudit(_to.AddSeconds(1));
        using var client = _wire.Bind();
        var window = await Read(client.UnifiedOrganizationAudit());
        Assert.Equal(Enumerable.Range(0, 450).Select(i => $"id-{i:000}"), window.Records.Select(item => item.GetProperty("id").GetString()!));
        Assert.Equal(3, _model.Requests.Count);
        Assert.All(_model.Requests, request => Assert.StartsWith("https://cloud.uipath.com/acme/orgaudit_/api/query/events?from=2026-12-01T11:00:00Z&", request.Url));
    }

    [Fact]
    public async Task ManyRecordsAtTheExcludedEndDoNotHideOlderOnes()
    {
        for (var i = 0; i < 250; i++) _model.AddUnifiedAudit(_from.AddSeconds(i), $"id-{i:000}");
        for (var i = 0; i < 650; i++) _model.AddUnifiedAudit(_to, $"end-{i:000}");
        using var client = _wire.Bind();
        var window = await Read(client.UnifiedOrganizationAudit());
        Assert.Equal(Enumerable.Range(0, 250).Select(i => $"id-{i:000}"), window.Records.Select(item => item.GetProperty("id").GetString()!));
        Assert.Equal((_to, 5), (window.To, _model.Requests.Count));
    }

    [Fact]
    public async Task AUnifiedAuditThatRepeatsAPageIsRejected()
    {
        for (var i = 0; i < 650; i++) _model.AddUnifiedAudit(_to, $"end-{i:000}");
        string? second = null;
        var cursors = 0;
        // The address of the next page changes, but its records do not.
        _model.Before = url =>
        {
            if (!url.Contains("&before=")) return null;
            second ??= """{"auditEvents":[{"id":"end-100","createdOn":"2026-12-01T11:59:00Z"}],"previous":"?before=2026-12-01T11:59:00Z&beforeId=""";
            return (200, second + $"{cursors++}\"}}");
        };
        using var client = _wire.Bind();
        await Assert.ThrowsAsync<OrchestratorException>(() => Read(client.UnifiedOrganizationAudit()));
        Assert.Equal(3, _model.Requests.Count);
    }

    [Theory]
    [InlineData("https://cloud.uipath.com/acme/ops/orchestrator_", "https://cloud.uipath.com/acme/", "https://cloud.uipath.com/acme/identity_/connect/token", false)]
    [InlineData("https://suite.example/default/ops/orchestrator_/", "https://suite.example/default/", "https://suite.example/default/identity_/connect/token", false)]
    [InlineData("https://orch.example", "https://orch.example/", "https://orch.example/identity/connect/token", true)]
    public void TheAddressTellsTheDeployment(string address, string organization, string token, bool standalone)
    {
        var deployment = OrchestratorDeployment.FromAddress(address);
        Assert.Equal((organization, token, standalone), (deployment.Organization.AbsoluteUri, deployment.TokenEndpoint.AbsoluteUri, deployment.IsStandalone));
        Assert.Throws<ArgumentException>(() => OrchestratorDeployment.FromAddress("cloud.uipath.com/acme"));
        Assert.Throws<ArgumentException>(() => OrchestratorDeployment.FromAddress("http://orch.example"));
    }

    [Fact]
    public async Task AChangedAssetKeepsItsOtherFields()
    {
        _model.AddAsset("Checkpoint", "{}");
        using var client = _wire.Bind();
        Assert.True(await client.ReplaceTextAssetAsync(Folder, "Checkpoint", "{}", "new", default));
        Assert.Equal(("new", "Kept"), ((string?)_model.Assets[0]["StringValue"], (string?)_model.Assets[0]["Description"]));
        var put = _wire.Sent.Last();
        Assert.Equal(("PUT", "https://cloud.uipath.com/acme/ops/orchestrator_/odata/Assets(1000)"), (put.Method, put.Uri.AbsoluteUri));
        Assert.Equal("X-UIPATH-OrganizationUnitId=71", Assert.Single(put.Folders));
        // Another writer was faster, or this value arrived with an earlier request.
        Assert.False(await client.ReplaceTextAssetAsync(Folder, "Checkpoint", "{}", "newer", default));
        Assert.True(await client.ReplaceTextAssetAsync(Folder, "Checkpoint", "{}", "new", default));
        Assert.Single(_model.Requests, request => request.Method == "PUT");
        await Assert.ThrowsAsync<OrchestratorException>(() => client.ReplaceTextAssetAsync(Folder, "Missing", "{}", "new", default));
    }

    [Theory]
    [InlineData(429, 2)]
    [InlineData(500, 1)]
    [InlineData(403, 1)]
    public async Task OnlyAChangeThatOrchestratorRefusedForItsRateIsSentAgain(int status, int puts)
    {
        _model.AddAsset("Checkpoint", "{}");
        _model.Before = url => url.EndsWith("Assets(1000)") && _model.Requests.Count == 2 ? (status, "{}") : null;
        using var client = _wire.Bind();
        var change = client.ReplaceTextAssetAsync(Folder, "Checkpoint", "{}", "new", default);
        if (status == 429) Assert.True(await change);
        else await Assert.ThrowsAsync<OrchestratorException>(() => change);
        Assert.Equal(puts, _model.Requests.Count(request => request.Method == "PUT"));
    }

    [Fact]
    public async Task ALostAnswerToAChangeIsReportedAsUnknown()
    {
        _model.AddAsset("Checkpoint", "{}");
        var reply = _wire.Reply!;
        _wire.Reply = (request, token) => request.Method == "PUT" ? throw new HttpRequestException(Secret) : reply(request, token);
        using var client = _wire.Bind();
        var error = await Assert.ThrowsAsync<OrchestratorException>(() => client.ReplaceTextAssetAsync(Folder, "Checkpoint", "{}", "new", default));
        Assert.Contains("can have taken effect", error.Message);
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.Single(_wire.Sent, request => request.Method == "PUT");
    }
}

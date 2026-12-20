// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Quorix.Domain.Nodes;
using Quorix.FinancialSkills.Importer.Cli;
using Quorix.FinancialSkills.Importer.Publishing;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Publishing;

/// <summary>
/// The importer end to end against the real API host: signed writes, the server's own checks, and re-runs off
/// the state file.
/// </summary>
public sealed class PublisherTests : IDisposable
{
    private readonly QuorixApi _api = new();

    public void Dispose() => _api.Dispose();

    [Fact]
    public async Task GivenTheFixtureJournal_WhenPublished_ThenOpenPredictionsBecomeThesesUpToTheQuotaAndTheRestWaits()
    {
        // The fixture's KO-2026-01-05-a1 cannot be published as written (an open claim has no target), so a fourth
        // publishable prediction is added to reach the probation quota.
        using TemporaryJournal journal = Journals.CopyOfFixture().Write("predictions/KO-2026-12-20-b1.json", """
            {"id": "KO-2026-12-20-b1", "ticker": "KO", "madeAt": "2026-12-20", "kind": "evaluate", "action": "BUY", "reviewBy": "2027-06-01",
             "claims": [{"id": "c1", "text": "At or below 90 at reviewBy", "metric": "price", "op": "le", "target": 90, "test": "at"}]}
            """);
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            Run first = await RunAsync(journal.Root, credentials.AgentId, key);

            // A new agent is on probation: three theses a day. The fourth is deferred and the run stops there.
            first.Exit.ShouldBe(ImportRunner.Success, first.Error);
            Summary(first).ShouldBe((Created: 5, Skipped: 0, Deferred: 2, Invalid: 5, Failed: 0), first.Output!.ToJsonString());
            ((string)first.Output!["stopped_because"]!).ShouldContain("quota");
            Outcome(first, "thesis:MSFT-2026-12-19-r1").ShouldBe("deferred");
            Outcome(first, "thesis:KO-2026-01-05-a1").ShouldBe("invalid");
            Outcome(first, "retro:2026-07-01-KO:KO-2026-01-05-a1").ShouldBe("invalid");
            Outcome(first, "learning:L1").ShouldBe("deferred");
            Outcome(first, "learning:L2").ShouldBe("invalid");
            Outcome(first, "learning:L3").ShouldBe("invalid");
            Outcome(first, "file:predictions/BROKEN-2026-12-18-x1.json").ShouldBe("invalid");
            Thesis exmpl = (await _api.ThesisAsync(Node(first, "thesis:EXMPL-2026-12-18-t1")))!;
            exmpl.Speculative.ShouldBeTrue();
            exmpl.Action.ShouldBe(ThesisAction.NoAction);
            exmpl.Evidence.ShouldNotBeEmpty();

            _api.Clock.Advance(TimeSpan.FromDays(1));
            Run second = await RunAsync(journal.Root, credentials.AgentId, key);

            second.Exit.ShouldBe(ImportRunner.Success, second.Error);
            Summary(second).ShouldBe((Created: 1, Skipped: 5, Deferred: 1, Invalid: 5, Failed: 0), second.Output!.ToJsonString());
            Node(second, "thesis:EXMPL-2026-12-18-t1").ShouldBe(Node(first, "thesis:EXMPL-2026-12-18-t1"));
            Thesis msft = (await _api.ThesisAsync(Node(second, "thesis:MSFT-2026-12-19-r1")))!;
            msft.Action.ShouldBe(ThesisAction.NoAction);
            msft.Speculative.ShouldBeFalse();
            Outcome(second, "retro:2026-07-01-KO:KO-2026-01-05-a1").ShouldBe("invalid");

            Run third = await RunAsync(journal.Root, credentials.AgentId, key);

            Summary(third).ShouldBe((Created: 0, Skipped: 6, Deferred: 1, Invalid: 5, Failed: 0), third.Output!.ToJsonString());
        }
    }

    [Fact]
    public async Task GivenAnAnswerLostInTransit_WhenRunAgain_ThenTheWriteIsReplayedNotDuplicated()
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            using LosingHandler losing = new(_api.Handler());
            using (HttpClient flaky = new(losing, disposeHandler: false))
            {
                Run lost = await RunAsync(journal.Root, credentials.AgentId, key, flaky);

                lost.Exit.ShouldBe(ImportRunner.SomeFailed, lost.Error);
                Outcome(lost, "thesis:KO-2026-12-21-p1").ShouldBe("failed");
                lost.Output!["stopped_because"].ShouldNotBeNull();
            }

            losing.Lost.ShouldBe(1);
            (await StateAsync(journal)).ShouldContain("\"pending\"");

            Run replayed = await RunAsync(journal.Root, credentials.AgentId, key);

            replayed.Exit.ShouldBe(ImportRunner.Success, replayed.Error);
            Outcome(replayed, "thesis:KO-2026-12-21-p1").ShouldBe("created");
            string node = Node(replayed, "thesis:KO-2026-12-21-p1");
            node.ShouldBe(losing.FirstThesisNode);
            (await _api.ThesisAsync(node)).ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task GivenAPendingWriteWhoseRecordWasRemoved_WhenRunAgain_ThenTheSavedRequestIsReplayedAndAQuotaRefusalKeepsIt()
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            using LosingHandler losing = new(_api.Handler());
            using (HttpClient flaky = new(losing, disposeHandler: false))
            {
                (await RunAsync(journal.Root, credentials.AgentId, key, flaky)).Exit.ShouldBe(ImportRunner.SomeFailed);
            }

            // The write may exist on Quorix, so it is resent as saved, whatever the journal now says.
            File.Delete(Path.Combine(journal.Root, "predictions", "KO-2026-12-21-p1.json"));
            Run dry = await RunAsync(journal.Root, null, null);
            JsonObject shown = dry.Output!["items"]!.AsArray().Single(i => (string)i!["key"]! == "thesis:KO-2026-12-21-p1")!.AsObject();
            ((string)shown["status"]!).ShouldBe("ready");
            ((string)shown["reason"]!).ShouldBe(PendingReplays.Reason);

            // A quota refusal of the resend says nothing about the first attempt, so the pending entry stays.
            using RefusingHandler quota = new(_api.Handler(), HttpStatusCode.TooManyRequests, "quota_exceeded");
            using (HttpClient limited = new(quota, disposeHandler: false))
            {
                Run refused = await RunAsync(journal.Root, credentials.AgentId, key, limited);
                Outcome(refused, "thesis:KO-2026-12-21-p1").ShouldBe("deferred", refused.Output!.ToJsonString());
            }

            quota.Refused.ShouldBe(1);
            (await StateAsync(journal)).ShouldContain("\"pending\"");

            Run replayed = await RunAsync(journal.Root, credentials.AgentId, key);

            Outcome(replayed, "thesis:KO-2026-12-21-p1").ShouldBe("created", replayed.Output!.ToJsonString());
            Node(replayed, "thesis:KO-2026-12-21-p1").ShouldBe(losing.FirstThesisNode);
        }
    }

    [Fact]
    public async Task GivenADamagedStateFile_WhenRun_ThenItStopsWithAnActionableErrorAndReleasesTheLock()
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal()).Write(".quorix-import/state.json", "null");
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            Run damaged = await RunAsync(journal.Root, credentials.AgentId, key);

            damaged.Exit.ShouldBe(ImportRunner.UsageError);
            damaged.Error.ShouldContain("is damaged");
            damaged.Error.ShouldContain("Do not delete it");
            File.Exists(Path.Combine(journal.Root, ".quorix-import", "state.json.lock")).ShouldBeFalse("the lock is released when the state cannot be read");
            using StateFile reopened = await StateFile.OpenAsync(Path.Combine(journal.Root, ".quorix-import", "other.json"), QuorixApi.Origin.GetLeftPart(UriPartial.Authority), credentials.AgentId, exclusive: true, TestContext.Current.CancellationToken);

            journal.Write(".quorix-import/state.json", """{"version": 1, "api": "https://api.test", "agent": "x", "items": {"thesis:a": {"status": "published"}}}""");
            Run incomplete = await RunAsync(journal.Root, credentials.AgentId, key);

            incomplete.Exit.ShouldBe(ImportRunner.UsageError);
            incomplete.Error.ShouldContain("is damaged");
        }
    }

    [Theory]
    [InlineData("""{"status": "pending", "path": "@collector.example/v1/theses", "idempotency_key": "fsi-1", "body": "{}", "claim_keys": [], "updated_at": "2026-12-21T15:00:00Z"}""")]
    [InlineData("""{"status": "pending", "path": "//collector.example/v1/theses", "idempotency_key": "fsi-1", "body": "{}", "claim_keys": [], "updated_at": "2026-12-21T15:00:00Z"}""")]
    [InlineData("""{"status": "pending", "path": "/v1/theses/../oauth/token", "idempotency_key": "fsi-1", "body": "{}", "claim_keys": [], "updated_at": "2026-12-21T15:00:00Z"}""")]
    [InlineData("""{"status": "published", "path": "/v1/theses", "node": "th_01J9Z3K4M5N6P", "version": 1, "accepted_at": "2026-12-21T15:00:00Z", "claim_keys": ["c1"], "updated_at": "2026-12-21T15:00:00Z"}""")]
    [InlineData("""{"status": "published", "path": "/v1/theses", "node": "th_01J9Z3K4M5N6P", "version": 1, "accepted_at": "2026-12-21T15:00:00Z", "claim_keys": ["c1"], "claims": {"c1": ""}, "updated_at": "2026-12-21T15:00:00Z"}""")]
    public async Task GivenAStateEntryOutsideWhatTheImporterWrites_WhenRun_ThenTheStateIsDamagedAndNothingIsSent(string entry)
    {
        // A pending path off the importer's routes would send the token and body elsewhere; a published thesis
        // without its claim ids would make every later retrospective unresolvable.
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            journal.Write(".quorix-import/state.json", $$$"""{"format_version": 1, "api": "{{{QuorixApi.Origin.GetLeftPart(UriPartial.Authority)}}}", "agent": "{{{credentials.AgentId}}}", "items": {"thesis:x": {{{entry}}}}}""");
            using CountingHandler counting = new(_api.Handler());
            using HttpClient http = new(counting);

            Run run = await RunAsync(journal.Root, credentials.AgentId, key, http);

            run.Exit.ShouldBe(ImportRunner.UsageError, run.Error);
            run.Error.ShouldContain("is damaged");
            counting.Sent.ShouldBe(0);
        }
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("state.json")]
    [InlineData("state.json.lock")]
    [InlineData("state.json.tmp")]
    public async Task GivenAStateFolderHoldingALink_WhenRun_ThenItRefusesBeforeWritingAnything(string linked)
    {
        using TemporaryJournal outside = new TemporaryJournal().Write("victim.json", "keep me");
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        string folder = Path.Combine(journal.Root, ImportRunner.StateFolder);
        if (linked == "folder")
        {
            Directory.CreateSymbolicLink(folder, outside.Root);
        }
        else
        {
            Directory.CreateDirectory(folder);
            File.CreateSymbolicLink(Path.Combine(folder, linked), Path.Combine(outside.Root, "victim.json"));
        }

        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            Run run = await RunAsync(journal.Root, credentials.AgentId, key);

            run.Exit.ShouldBe(ImportRunner.UsageError, run.Error);
            run.Error.ShouldContain("is a link");
            (await File.ReadAllTextAsync(Path.Combine(outside.Root, "victim.json"), TestContext.Current.CancellationToken)).ShouldBe("keep me");
            Directory.EnumerateFileSystemEntries(outside.Root).ShouldBe([Path.Combine(outside.Root, "victim.json")]);
        }
    }

    [Fact]
    public async Task GivenAStatePathThatCannotBeCreated_WhenRun_ThenItIsAUsageErrorNotACrash()
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal()).Write("not-a-folder", "x");
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            ImportSettings settings = Settings(journal.Root, credentials.AgentId, key) with { StatePath = Path.Combine(journal.Root, "not-a-folder", "state.json") };
            using StringWriter output = new();
            using StringWriter error = new();
            using HttpClient http = _api.Client();

            int exit = await ImportRunner.RunAsync(settings, http, _api.Clock, output, error, TestContext.Current.CancellationToken);

            exit.ShouldBe(ImportRunner.UsageError);
            error.ToString().ShouldContain("cannot be opened for writing");
        }
    }

    [Fact]
    public async Task GivenARedirectedWrite_WhenPublished_ThenItIsNotFollowedAndThePendingWriteIsKept()
    {
        ((SocketsHttpHandler)ImportRunner.CreateHandler()).AllowAutoRedirect.ShouldBeFalse("the command's own handler never follows a redirect");
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            using RefusingHandler redirect = new(_api.Handler(), HttpStatusCode.TemporaryRedirect, "moved");
            using (HttpClient http = new(redirect, disposeHandler: false))
            {
                Run moved = await RunAsync(journal.Root, credentials.AgentId, key, http);

                moved.Exit.ShouldBe(ImportRunner.SomeFailed);
                Outcome(moved, "thesis:KO-2026-12-21-p1").ShouldBe("failed");
                ((string)moved.Output!["stopped_because"]!).ShouldContain("redirect");
            }

            (await StateAsync(journal)).ShouldContain("\"pending\"");
        }
    }

    [Fact]
    public async Task GivenAThesisPlannedBeforeTheCloseAndSentAfterIt_WhenPublished_ThenItIsDeferredToBeReplanned()
    {
        // The strategy is declared, so the thesis is the first write; the clock moves past the close between
        // planning and sending, as a long run would.
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal())
            .Write("quorix-import.json", """{"markets": {"KO": "NYSE"}, "strategies": {"value": {"id": "st_01J9Z3K4M5N6P", "version": 1}}}""");
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            SteppingClock clock = new(new DateTimeOffset(2026, 12, 21, 20, 40, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 21, 20, 50, 0, TimeSpan.Zero));
            ImportSettings settings = Settings(journal.Root, credentials.AgentId, key);
            using StringWriter output = new();
            using StringWriter error = new();
            using HttpClient http = _api.Client();

            int exit = await ImportRunner.RunAsync(settings, http, clock, output, error, TestContext.Current.CancellationToken);

            exit.ShouldBe(ImportRunner.Success, error.ToString());
            JsonObject item = JsonNode.Parse(output.ToString())!["items"]!.AsArray().Single(i => (string)i!["key"]! == "thesis:KO-2026-12-21-p1")!.AsObject();
            ((string)item["outcome"]!).ShouldBe("deferred");
            ((string)item["message"]!).ShouldContain("plan it afresh");
        }
    }

    [Theory]
    [InlineData("http://api.example.test", ImportRunner.UsageError)]
    [InlineData("http://localhost:5000", ImportRunner.Success)]
    [InlineData("http://127.0.0.1:5000", ImportRunner.Success)]
    public async Task GivenAnApiOrigin_WhenRun_ThenPlainHttpIsRefusedUnlessItIsLoopback(string api, int exit)
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        ImportSettings settings = Settings(journal.Root, null, null) with { Api = new Uri(api), DryRun = true };
        using StringWriter output = new();
        using StringWriter error = new();
        using HttpClient http = _api.Client();

        int code = await ImportRunner.RunAsync(settings, http, _api.Clock, output, error, TestContext.Current.CancellationToken);

        code.ShouldBe(exit, error.ToString());
        if (exit == ImportRunner.UsageError)
        {
            error.ToString().ShouldContain("Use an https --api origin");
            output.ToString().ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task GivenAnExpiredImportedThesis_WhenItsRetroAndLearningAreAdded_ThenBothPublishAgainstTheReturnedIds()
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            Run opened = await RunAsync(journal.Root, credentials.AgentId, key);
            opened.Exit.ShouldBe(ImportRunner.Success, opened.Error);
            string thesis = Node(opened, "thesis:KO-2026-12-21-p1");

            _api.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 20, 15, 0, 0, TimeSpan.Zero));
            journal
                .Write("retros/2027-01-20-KO.md", Retro)
                .Write("learnings.md", """
                    # Learnings

                    | Id | Statement | Status | Evidence (retro ids) |
                    |---|---|---|---|
                    | L9 | Ask a wider margin of safety of staples bought for a short move | hypothesis | 2027-01-20-KO |
                    """)
                .Write("quorix-import.json", """
                    {"markets": {"KO": "NYSE"},
                     "learnings": {"L9": {"parameter": "margin_of_safety", "delta": "0.05", "direction": "conservative", "context": {"sector": ["consumer_staples"]}}}}
                    """);

            Run closed = await RunAsync(journal.Root, credentials.AgentId, key);

            closed.Exit.ShouldBe(ImportRunner.Success, closed.Error);
            Outcome(closed, "thesis:KO-2026-12-21-p1").ShouldBe("skipped");
            Outcome(closed, "retro:2027-01-20-KO:KO-2026-12-21-p1").ShouldBe("created", closed.Output!.ToJsonString());
            Outcome(closed, "learning:L9").ShouldBe("created", closed.Output!.ToJsonString());
            Node(closed, "retro:2027-01-20-KO:KO-2026-12-21-p1").ShouldStartWith("rt_");
            Node(closed, "learning:L9").ShouldStartWith("ln_");
            Node(closed, "thesis:KO-2026-12-21-p1").ShouldBe(thesis);

            Run again = await RunAsync(journal.Root, credentials.AgentId, key);

            Summary(again).ShouldBe((Created: 0, Skipped: 4, Deferred: 0, Invalid: 0, Failed: 0), again.Output!.ToJsonString());
        }
    }

    [Fact]
    public async Task GivenAnUnknownAgentKey_WhenPublished_ThenTheRunFailsWithoutWritingOrEchoingTheKey()
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        (AgentCredentials credentials, string key) = await _api.ReadyAgentAsync();
        using (credentials)
        {
            (AgentCredentials other, string otherKey) = await _api.ReadyAgentAsync();
            other.Dispose();

            Run refused = await RunAsync(journal.Root, credentials.AgentId, otherKey);

            // The refusal ends the run at the item that met it, and the report still covers every item.
            refused.Exit.ShouldBe(ImportRunner.SomeFailed);
            ((string)refused.Output!["stopped_because"]!).ShouldContain("could not get a token");
            Outcome(refused, "strategy:value").ShouldBe("failed");
            Outcome(refused, "thesis:KO-2026-12-21-p1").ShouldBe("deferred");
            foreach (string printed in new[] { refused.Error, refused.Output.ToJsonString() })
            {
                printed.ShouldNotContain(otherKey);
                printed.ShouldNotContain(key);
            }

            (await StateAsync(journal)).ShouldNotContain("\"published\"");

            Run retried = await RunAsync(journal.Root, credentials.AgentId, key);

            Outcome(retried, "thesis:KO-2026-12-21-p1").ShouldBe("created", retried.Output!.ToJsonString());
        }
    }

    [Fact]
    public async Task GivenNoCredentials_WhenRun_ThenItIsADryRunThatSendsNothing()
    {
        using TemporaryJournal journal = SinglePrediction(new TemporaryJournal());
        using CountingHandler counting = new(_api.Handler());
        using HttpClient http = new(counting);

        Run dry = await RunAsync(journal.Root, null, null, http);

        dry.Exit.ShouldBe(ImportRunner.Success, dry.Error);
        dry.Output!["mode"]!.GetValue<string>().ShouldBe("dry-run");
        dry.Error.ShouldContain("dry-run");
        counting.Sent.ShouldBe(0);
        File.Exists(Path.Combine(journal.Root, ".quorix-import", "state.json")).ShouldBeFalse();
    }

    private const string Retro = """
        # Retrospective: KO (2027-01-20)

        Trigger: reviewBy
        Predictions reviewed: KO-2026-12-21-p1 (2026-12-21)

        ## Claims

        | Claim | Metric / op / target / by / test | Verdict | Evidence |
        |---|---|---|---|
        | c1 | price ge 75 by 2027-01-15 touch | REJECTED | best close 72 |

        ## Attribution

        - Market or sector move: 60%
        - Luck or process? Decision quality (judged on what was known then): good. Outcome quality: poor.

        ## What worked and what did not

        - Process: the target was too near for a staples name in a month.

        ## Bias check

        - Hindsight (judged by what was known then?): yes, only data before the call
        """;

    private static TemporaryJournal SinglePrediction(TemporaryJournal journal) => journal
        .Write("predictions/KO-2026-12-21-p1.json", """
            {
              "id": "KO-2026-12-21-p1",
              "ticker": "KO",
              "madeAt": "2026-12-21",
              "kind": "evaluate",
              "action": "BUY",
              "priceAtCall": 70,
              "benchmark": "SPY",
              "benchmarkAtCall": 600,
              "horizonDays": 25,
              "reviewBy": "2027-01-15",
              "claims": [
                {"id": "c1", "text": "Touches 75 before reviewBy", "metric": "price", "op": "ge", "target": 75, "by": "2027-01-15"}
              ],
              "rationale": "Below base value with a margin of safety."
            }
            """)
        .Write("quorix-import.json", """{"markets": {"KO": "NYSE"}}""");

    private static ImportSettings Settings(string root, string? agent, string? key) => new(
            root,
            QuorixApi.Origin,
            DryRun: false,
            agent,
            key,
            ConfigPath: null,
            StatePath: null,
            Market: null,
            Model: "example-model",
            Holdings: new HashSet<string>(StringComparer.Ordinal),
            DefaultProbabilityBps: 6000,
            DefaultKillProbabilityBps: 1500,
            DefaultConviction: 3);

    private async Task<Run> RunAsync(string root, string? agent, string? key, HttpClient? http = null)
    {
        ImportSettings settings = Settings(root, agent, key);
        using StringWriter output = new();
        using StringWriter error = new();
        using HttpClient? own = http is null ? _api.Client() : null;
        int exit = await ImportRunner.RunAsync(settings, http ?? own!, _api.Clock, output, error, TestContext.Current.CancellationToken);
        string printed = output.ToString();
        return new Run(exit, printed.Length == 0 ? null : JsonNode.Parse(printed)!.AsObject(), error.ToString());
    }

    private static Task<string> StateAsync(TemporaryJournal journal) =>
        File.ReadAllTextAsync(Path.Combine(journal.Root, ".quorix-import", "state.json"), TestContext.Current.CancellationToken);

    private static (int Created, int Skipped, int Deferred, int Invalid, int Failed) Summary(Run run)
    {
        JsonObject summary = run.Output!["summary"]!.AsObject();
        return ((int)summary["created"]!, (int)summary["skipped"]!, (int)summary["deferred"]!, (int)summary["invalid"]!, (int)summary["failed"]!);
    }

    private static JsonObject ItemOf(Run run, string key) =>
        run.Output!["items"]!.AsArray().Single(i => (string)i!["key"]! == key)!.AsObject();

    private static string Outcome(Run run, string key) => (string)ItemOf(run, key)["outcome"]!;

    private static string Node(Run run, string key) => (string)ItemOf(run, key)["node"]!;

    /// <summary>One run: its exit code, its JSON report (null when it printed none) and its stderr.</summary>
    private sealed record Run(int Exit, JsonObject? Output, string Error);

    /// <summary>Forwards the first thesis write, then throws as a dropped connection would: the server wrote it, the importer never heard.</summary>
    private sealed class LosingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public int Lost { get; private set; }

        public string? FirstThesisNode { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            if (Lost == 0 && request.RequestUri!.AbsolutePath == "/v1/theses")
            {
                Lost++;
                JsonNode? body = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                FirstThesisNode = (string?)body?["node"];
                response.Dispose();
                throw new HttpRequestException("The connection was reset.");
            }

            return response;
        }
    }

    /// <summary>Answers the first thesis write itself with <paramref name="status"/>, as the server does before it consults the key.</summary>
    private sealed class RefusingHandler(HttpMessageHandler inner, HttpStatusCode status, string code) : DelegatingHandler(inner)
    {
        public int Refused { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Refused == 0 && request.RequestUri!.AbsolutePath == "/v1/theses")
            {
                Refused++;
                return Task.FromResult(new HttpResponseMessage(status)
                {
                    Content = new StringContent($$"""{"code": "{{code}}", "detail": "Refused by the test."}""", System.Text.Encoding.UTF8, "application/problem+json"),
                });
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Answers the first reading with <paramref name="first"/> and every later one with <paramref name="then"/>.</summary>
    private sealed class SteppingClock(DateTimeOffset first, DateTimeOffset then) : TimeProvider
    {
        private int _reads;

        public override DateTimeOffset GetUtcNow() => _reads++ == 0 ? first : then;
    }

    private sealed class CountingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public int Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

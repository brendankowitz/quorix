// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The contracts of the request-path stores: <see cref="IAccessTokenStore"/>, <see cref="IUseOnceStore"/>
/// and <see cref="IIdempotencyStore"/>.
/// </summary>
public abstract class AccessStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset Now = Samples.Now;

    private const int MaxLive = 20;

    [Fact]
    public async Task GivenStoredToken_WhenReadBack_ThenEveryFieldRoundTripsAndOnlyItsOwnAgentFindsIt()
    {
        // Arrange
        AccessTokenRecord token = Token(Samples.NewId(), Now.AddMinutes(15));

        // Act
        bool added = await Storage.AccessTokens.TryAddAsync(token, MaxLive, Now, Ct);
        Func<Task> again = () => Storage.AccessTokens.TryAddAsync(token with { KeyIncarnation = Guid.NewGuid() }, MaxLive, Now, Ct);
        AccessTokenRecord? read = await Storage.AccessTokens.GetAsync(token.AgentId, token.TokenHash, Ct);
        AccessTokenRecord? foreign = await Storage.AccessTokens.GetAsync(Samples.NewId(), token.TokenHash, Ct);
        AccessTokenRecord legacy = Token(token.AgentId, Now.AddMinutes(15)) with { Audience = null };
        await Storage.AccessTokens.TryAddAsync(legacy, MaxLive, Now, Ct);
        AccessTokenRecord? legacyRead = await Storage.AccessTokens.GetAsync(legacy.AgentId, legacy.TokenHash, Ct);

        // Assert: a second token under the same hash means the random source is broken.
        added.ShouldBeTrue();
        legacyRead.ShouldBe(legacy, "a record from before audiences reads back without one");
        await again.ShouldThrowAsync<InvalidOperationException>();
        read.ShouldBe(token);
        foreign.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnAgentAtItsTokenLimit_WhenAnotherIsAdded_ThenItIsRefusedUntilOneExpires()
    {
        // Arrange
        QxId agent = Samples.NewId();
        AccessTokenRecord first = Token(agent, Now.AddMinutes(5));
        AccessTokenRecord second = Token(agent, Now.AddMinutes(15));
        AccessTokenRecord expired = Token(agent, Now.AddMinutes(-1));
        foreach (AccessTokenRecord token in new[] { expired, first, second })
        {
            (await Storage.AccessTokens.TryAddAsync(token, 2, Now, Ct)).ShouldBeTrue();
        }

        // Act
        bool atLimit = await Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 2, Now, Ct);
        bool otherAgent = await Storage.AccessTokens.TryAddAsync(Token(Samples.NewId(), Now.AddMinutes(15)), 2, Now, Ct);
        bool afterExpiry = await Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(20)), 2, Now.AddMinutes(5), Ct);

        // Assert: the expired token never counted, and the first stops counting once it expires.
        (atLimit, otherAgent, afterExpiry).ShouldBe((false, true, true));
    }

    [Fact]
    public async Task GivenAnAgentAtItsTokenLimit_WhenOneTokenIsRemoved_ThenItIsGoneAndItsPlaceIsFree()
    {
        // Arrange: two tokens with the same expiry, so the ledger has to drop exactly one entry.
        QxId agent = Samples.NewId();
        AccessTokenRecord first = Token(agent, Now.AddMinutes(15));
        AccessTokenRecord second = Token(agent, Now.AddMinutes(15));
        AccessTokenRecord foreign = Token(Samples.NewId(), Now.AddMinutes(15));
        foreach (AccessTokenRecord token in new[] { first, second, foreign })
        {
            (await Storage.AccessTokens.TryAddAsync(token, 2, Now, Ct)).ShouldBeTrue();
        }

        // Act
        bool atLimit = await Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 2, Now, Ct);
        bool wrongAgent = await Storage.AccessTokens.TryRemoveAsync(agent, foreign.TokenHash, Ct);
        bool removed = await Storage.AccessTokens.TryRemoveAsync(agent, first.TokenHash, Ct);
        bool again = await Storage.AccessTokens.TryRemoveAsync(agent, first.TokenHash, Ct);
        bool freed = await Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 2, Now, Ct);
        bool fullAgain = await Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 2, Now, Ct);

        // Assert
        (atLimit, wrongAgent, removed, again, freed, fullAgain).ShouldBe((false, false, true, false, true, false));
        (await Storage.AccessTokens.GetAsync(agent, first.TokenHash, Ct)).ShouldBeNull();
        (await Storage.AccessTokens.GetAsync(agent, second.TokenHash, Ct)).ShouldBe(second);
        (await Storage.AccessTokens.GetAsync(foreign.AgentId, foreign.TokenHash, Ct)).ShouldBe(foreign);
    }

    [Fact]
    public async Task GivenConcurrentRemovalsAndIssues_WhenTheyRace_ThenTheCountStaysExact()
    {
        // Arrange
        QxId agent = Samples.NewId();
        AccessTokenRecord[] held = [.. Enumerable.Range(0, 4).Select(_ => Token(agent, Now.AddMinutes(15)))];
        foreach (AccessTokenRecord token in held)
        {
            (await Storage.AccessTokens.TryAddAsync(token, 4, Now, Ct)).ShouldBeTrue();
        }

        // Act: every held token is removed while eight issuers race for the places they free.
        Task<bool>[] removals = [.. held.Select(t => Storage.AccessTokens.TryRemoveAsync(agent, t.TokenHash, Ct))];
        Task<bool>[] issues = [.. Enumerable.Range(0, 8).Select(_ => Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 4, Now, Ct))];
        bool[] removed = await Task.WhenAll(removals);
        bool[] issued = await Task.WhenAll(issues);
        int topUp = 0;
        while (await Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 4, Now, Ct))
        {
            topUp++;
        }

        // Assert: the four places all came free, and the limit held throughout.
        removed.ShouldAllBe(r => r);
        (issued.Count(i => i) + topUp).ShouldBe(4);
        (await Storage.AccessTokens.PurgeExpiredAsync(agent, Now, Ct)).ShouldBe(4);
    }

    [Fact]
    public async Task GivenConcurrentIssuers_WhenTheyRaceForTheLastSlots_ThenTheLimitIsNeverExceeded()
    {
        // Arrange
        QxId agent = Samples.NewId();
        (await Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 4, Now, Ct)).ShouldBeTrue();

        // Act
        bool[] results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Storage.AccessTokens.TryAddAsync(Token(agent, Now.AddMinutes(15)), 4, Now, Ct)));
        int live = await Storage.AccessTokens.PurgeExpiredAsync(agent, Now, Ct);

        // Assert
        results.Count(r => r).ShouldBe(3);
        live.ShouldBe(4);
    }

    [Fact]
    public async Task GivenExpiredAndLiveTokens_WhenPurged_ThenOnlyTheExpiredOnesGoAndTheLiveCountIsReturned()
    {
        // Arrange
        QxId agent = Samples.NewId();
        AccessTokenRecord expired = Token(agent, Now.AddMinutes(-1));
        AccessTokenRecord atNow = Token(agent, Now);
        AccessTokenRecord live = Token(agent, Now.AddMinutes(5));
        AccessTokenRecord otherAgent = Token(Samples.NewId(), Now.AddMinutes(-1));
        foreach (AccessTokenRecord token in new[] { expired, atNow, live, otherAgent })
        {
            (await Storage.AccessTokens.TryAddAsync(token, MaxLive, Now, Ct)).ShouldBeTrue();
        }

        // Act
        int remaining = await Storage.AccessTokens.PurgeExpiredAsync(agent, Now, Ct);

        // Assert
        remaining.ShouldBe(1);
        (await Storage.AccessTokens.GetAsync(agent, expired.TokenHash, Ct)).ShouldBeNull();
        (await Storage.AccessTokens.GetAsync(agent, atNow.TokenHash, Ct)).ShouldBeNull();
        (await Storage.AccessTokens.GetAsync(agent, live.TokenHash, Ct)).ShouldBe(live);
        (await Storage.AccessTokens.GetAsync(otherAgent.AgentId, otherAgent.TokenHash, Ct)).ShouldBe(otherAgent);
    }

    [Fact]
    public async Task GivenConcurrentUsesOfOneKey_WhenRaced_ThenExactlyOneSucceeds()
    {
        // Arrange
        UseOnceKey key = new(UseOnceKind.TokenAssertion, Samples.NewId(), Samples.Hash(Samples.Unique()));

        // Act
        bool[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Storage.UseOnce.TryUseAsync(key, Now.AddMinutes(5), Ct)));

        // Assert
        results.Count(r => r).ShouldBe(1);
    }

    [Fact]
    public async Task GivenOneValue_WhenUsedUnderAnotherKindOrAgent_ThenEachIsItsOwnMarker()
    {
        // Arrange
        QxId agent = Samples.NewId();
        ContentHash value = Samples.Hash(Samples.Unique());
        await Storage.UseOnce.TryUseAsync(new UseOnceKey(UseOnceKind.TokenAssertion, agent, value), Now.AddMinutes(5), Ct);

        // Act
        bool otherKind = await Storage.UseOnce.TryUseAsync(new UseOnceKey(UseOnceKind.RequestSignature, agent, value), Now.AddMinutes(5), Ct);
        bool otherAgent = await Storage.UseOnce.TryUseAsync(new UseOnceKey(UseOnceKind.TokenAssertion, Samples.NewId(), value), Now.AddMinutes(5), Ct);
        bool anonymous = await Storage.UseOnce.TryUseAsync(new UseOnceKey(UseOnceKind.RegistrationChallenge, null, value), Now.AddMinutes(5), Ct);
        bool again = await Storage.UseOnce.TryUseAsync(new UseOnceKey(UseOnceKind.TokenAssertion, agent, value), Now.AddMinutes(5), Ct);

        // Assert
        (otherKind, otherAgent, anonymous, again).ShouldBe((true, true, true, false));
    }

    [Fact]
    public async Task GivenExpiredMarker_WhenPurgedAndUsedAgain_ThenItIsFreeWhileLiveMarkersStayUsed()
    {
        // Arrange
        QxId agent = Samples.NewId();
        UseOnceKey expired = new(UseOnceKind.RequestSignature, agent, Samples.Hash(Samples.Unique()));
        UseOnceKey live = new(UseOnceKind.RequestSignature, agent, Samples.Hash(Samples.Unique()));
        await Storage.UseOnce.TryUseAsync(expired, Now.AddMinutes(-1), Ct);
        await Storage.UseOnce.TryUseAsync(live, Now.AddMinutes(1), Ct);

        // Act
        int deleted = await Storage.UseOnce.PurgeExpiredAsync(live, Now, Ct);

        // Assert
        deleted.ShouldBe(1);
        (await Storage.UseOnce.TryUseAsync(expired, Now.AddMinutes(5), Ct)).ShouldBeTrue();
        (await Storage.UseOnce.TryUseAsync(live, Now.AddMinutes(5), Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenExpiredAnonymousMarker_WhenPurgedThroughAKeyInItsBucket_ThenItIsDeleted()
    {
        // Arrange
        string seed = Samples.Unique();
        UseOnceKey expired = new(UseOnceKind.RegistrationChallenge, null, Samples.Hash(seed));
        await Storage.UseOnce.TryUseAsync(expired, Now.AddMinutes(-1), Ct);

        // Act
        int deleted = await Storage.UseOnce.PurgeExpiredAsync(expired, Now, Ct);

        // Assert
        deleted.ShouldBeGreaterThanOrEqualTo(1);
        (await Storage.UseOnce.TryUseAsync(expired, Now.AddMinutes(5), Ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenStartedKey_WhenStartedAgain_ThenTheSecondCallSeesTheInProgressRecord()
    {
        // Arrange
        IdempotencyRecord pending = Pending(Samples.NewId(), "a");
        IdempotencyStart first = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);

        // Act
        IdempotencyStart second = await Storage.Idempotency.TryStartAsync(pending with { RequestHash = Samples.Hash("b") }, Now, Ct);

        // Assert
        first.Started.ShouldBeTrue();
        second.Started.ShouldBeFalse();
        second.Record.Value.ShouldBe(pending);
        second.Record.Value.Response.ShouldBeNull();
    }

    [Fact]
    public async Task GivenCompletedKey_WhenStartedAgain_ThenTheRecordedResponseIsReturnedByteForByte()
    {
        // Arrange
        IdempotencyRecord pending = Pending(Samples.NewId(), "a");
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);
        IdempotentResponse response = new(201, "application/json", [.. "{\"id\":\"th_1\"}"u8]) { Location = "/v1/theses/th_1", RetryAfter = "5" };

        // Act
        ConditionalWriteResult completed = await Storage.Idempotency.CompleteAsync(pending with { Response = response }, started.Record.Version, Ct);
        IdempotencyStart replay = await Storage.Idempotency.TryStartAsync(pending, Now.AddMinutes(1), Ct);

        // Assert
        completed.Status.ShouldBe(ConditionalWriteStatus.Updated);
        replay.Started.ShouldBeFalse();
        IdempotentResponse stored = replay.Record.Value.Response.ShouldNotBeNull();
        (stored.StatusCode, stored.ContentType, stored.Location, stored.RetryAfter).ShouldBe((201, "application/json", "/v1/theses/th_1", "5"));
        stored.Body.ToArray().ShouldBe(response.Body.ToArray());
    }

    [Fact]
    public async Task GivenStaleVersion_WhenCompletedOrAbandoned_ThenTheNewerRecordIsKept()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord pending = Pending(agent, "a");
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);
        IdempotentResponse response = new(200, null, []);
        ConditionalWriteResult completed = await Storage.Idempotency.CompleteAsync(pending with { Response = response }, started.Record.Version, Ct);

        // Act
        ConditionalWriteResult stale = await Storage.Idempotency.CompleteAsync(pending with { Response = new IdempotentResponse(500, null, []) }, started.Record.Version, Ct);
        await Storage.Idempotency.AbandonAsync(agent, pending.Key, started.Record.Version, Ct);
        IdempotencyStart after = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);

        // Assert
        completed.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        after.Started.ShouldBeFalse();
        after.Record.Value.Response.ShouldNotBeNull().StatusCode.ShouldBe(200);
    }

    [Fact]
    public async Task GivenAbandonedKey_WhenStartedAgain_ThenItIsFree()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord pending = Pending(agent, "a");
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);

        // Act
        await Storage.Idempotency.AbandonAsync(agent, pending.Key, started.Record.Version, Ct);
        IdempotencyStart again = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);

        // Assert
        again.Started.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenExpiredRecord_WhenStartedAgain_ThenTheKeyIsTakenOver()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord pending = Pending(agent, "a");
        await Storage.Idempotency.TryStartAsync(pending, Now, Ct);
        DateTimeOffset later = pending.ExpiresAt.AddSeconds(1);
        IdempotencyRecord fresh = Pending(agent, "b", later) with { Key = pending.Key };

        // Act
        IdempotencyStart takeover = await Storage.Idempotency.TryStartAsync(fresh, later, Ct);

        // Assert
        takeover.Started.ShouldBeTrue();
        takeover.Record.Value.ShouldBe(fresh);
    }

    [Fact]
    public async Task GivenConcurrentStartsOfOneKey_WhenRaced_ThenExactlyOneStarts()
    {
        // Arrange
        IdempotencyRecord pending = Pending(Samples.NewId(), "a");

        // Act
        IdempotencyStart[] starts = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Storage.Idempotency.TryStartAsync(pending, Now, Ct)));

        // Assert
        starts.Count(s => s.Started).ShouldBe(1);
    }

    private static AccessTokenRecord Token(QxId agent, DateTimeOffset expiresAt) =>
        new(agent, Samples.Hash(Samples.Unique()), "ABCDEFGHJKMNPQRS", Guid.NewGuid(), AccessScopes.Read | AccessScopes.WriteContent, expiresAt.AddMinutes(-15), expiresAt, "https://quorix.example");

    [Fact]
    public async Task GivenExpiredAndLiveRecords_WhenPurged_ThenOnlyTheAgentsExpiredRecordsAreDeleted()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord expired = Pending(agent, "old") with { Key = Samples.Hash(Samples.Unique()), ExpiresAt = Now.AddMinutes(-1) };
        IdempotencyRecord live = Pending(agent, "new") with { Key = Samples.Hash(Samples.Unique()) };
        IdempotencyRecord otherAgent = Pending(Samples.NewId(), "other") with { ExpiresAt = Now.AddMinutes(-1) };
        await Storage.Idempotency.TryStartAsync(expired, Now.AddHours(-1), Ct);
        await Storage.Idempotency.TryStartAsync(live, Now, Ct);
        await Storage.Idempotency.TryStartAsync(otherAgent, Now.AddHours(-1), Ct);

        // Act
        int deleted = await Storage.Idempotency.PurgeExpiredAsync(agent, Now, Ct);
        IdempotencyStart liveAfter = await Storage.Idempotency.TryStartAsync(live with { RequestHash = Samples.Hash("x") }, Now, Ct);
        IdempotencyStart otherAfter = await Storage.Idempotency.TryStartAsync(otherAgent, Now.AddHours(-1), Ct);

        // Assert
        deleted.ShouldBe(1);
        liveAfter.Started.ShouldBeFalse();
        otherAfter.Started.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenANotedWriteWithoutAResponse_WhenTheSameRequestTakesTheKeyOver_ThenTheWriteAndStartTimeAreKept()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord pending = Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) };
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);
        IdempotentWrite write = NotedWrite();
        ConditionalWriteResult noted = await Storage.Idempotency.CompleteAsync(pending with { Write = write }, started.Record.Version, Ct);
        DateTimeOffset later = Now.AddMinutes(6);

        // Act
        IdempotencyStart retry = await Storage.Idempotency.TryStartAsync(Pending(agent, "a", later) with { ExpiresAt = later.AddMinutes(5) }, later, Ct);

        // Assert
        noted.Status.ShouldBe(ConditionalWriteStatus.Updated);
        retry.Started.ShouldBeTrue();
        retry.Record.Value.StartedAt.ShouldBe(Now);
        retry.Record.Value.ExpiresAt.ShouldBe(later.AddMinutes(5));
        IdempotentWrite kept = retry.Record.Value.Write.ShouldNotBeNull();
        kept.Accepted.ShouldBe(write.Accepted);
        kept.Children.ShouldBe(write.Children);
    }

    [Fact]
    public async Task GivenANotedWriteWithoutAResponse_WhenADifferentRequestReusesTheExpiredKey_ThenItIsRefused()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord pending = Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) };
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);
        await Storage.Idempotency.CompleteAsync(pending with { Write = NotedWrite() }, started.Record.Version, Ct);
        DateTimeOffset later = Now.AddMinutes(6);

        // Act
        IdempotencyStart other = await Storage.Idempotency.TryStartAsync(Pending(agent, "b", later), later, Ct);

        // Assert
        other.Started.ShouldBeFalse();
        other.Record.Value.RequestHash.ShouldBe(pending.RequestHash);
        other.Record.Value.Write.ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenANotedWriteWhoseLeaseEnded_WhenPurged_ThenItIsKeptUntilTheRetentionPeriodHasPassed()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord pending = Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) };
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(pending, Now, Ct);
        await Storage.Idempotency.CompleteAsync(pending with { Write = NotedWrite(), ExpiresAt = Now.AddSeconds(1) }, started.Record.Version, Ct);

        // Act
        int early = await Storage.Idempotency.PurgeExpiredAsync(agent, Now.AddHours(1), Ct);
        IdempotencyStart afterEarly = await Storage.Idempotency.TryStartAsync(Pending(agent, "b", Now.AddHours(1)), Now.AddHours(1), Ct);
        int late = await Storage.Idempotency.PurgeExpiredAsync(agent, Now + IdempotencyRecord.Retention + TimeSpan.FromSeconds(1), Ct);

        // Assert
        early.ShouldBe(0);
        afterEarly.Started.ShouldBeFalse();
        late.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnUnansweredRequest_WhenTheSameRequestTakesTheKeyOver_ThenItsChargeIdAndStartTimeAreKept(bool noted)
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord first = Charged(Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) });
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(first, Now, Ct);
        if (noted)
        {
            await Storage.Idempotency.CompleteAsync(first with { Write = NotedWrite() }, started.Record.Version, Ct);
        }

        // Act
        IdempotencyStart second = await Storage.Idempotency.TryStartAsync(Charged(Pending(agent, "a", Now.AddMinutes(6)) with { ExpiresAt = Now.AddMinutes(11) }), Now.AddMinutes(6), Ct);
        IdempotencyStart third = await Storage.Idempotency.TryStartAsync(Charged(Pending(agent, "a", Now.AddMinutes(12))), Now.AddMinutes(12), Ct);

        // Assert
        second.Started.ShouldBeTrue();
        second.Record.Value.ChargeId.ShouldBe(first.ChargeId);
        third.Started.ShouldBeTrue();
        third.Record.Value.ChargeId.ShouldBe(first.ChargeId);
        third.Record.Value.StartedAt.ShouldBe(Now);
        (third.Record.Value.Write is not null).ShouldBe(noted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnUnansweredRequestOlderThanTheRetention_WhenTheSameRequestTakesItOver_ThenOnlyItsNotedWriteIsKept(bool noted)
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord first = Charged(Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) });
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(first, Now, Ct);
        if (noted)
        {
            await Storage.Idempotency.CompleteAsync(first with { Write = NotedWrite() }, started.Record.Version, Ct);
        }

        DateTimeOffset later = Now + IdempotencyRecord.Retention;
        IdempotencyRecord next = Charged(Pending(agent, "a", later));

        // Act
        IdempotencyStart takeover = await Storage.Idempotency.TryStartAsync(next, later, Ct);

        // Assert
        takeover.Started.ShouldBeTrue();
        (takeover.Record.Value.ChargeId, takeover.Record.Value.StartedAt).ShouldBe((next.ChargeId, later));
        (takeover.Record.Value.Write is not null).ShouldBe(noted);
    }

    [Theory]
    [InlineData("b", false)]
    [InlineData("a", true)]
    public async Task GivenAnExpiredRecord_WhenAnotherRequestOrARequestAfterTheAnswerTakesTheKeyOver_ThenItGetsItsOwnChargeId(string request, bool answered)
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord first = Charged(Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) });
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(first, Now, Ct);
        if (answered)
        {
            await Storage.Idempotency.CompleteAsync(first with { Response = new IdempotentResponse(201, null, []) }, started.Record.Version, Ct);
        }

        IdempotencyRecord next = Charged(Pending(agent, request, Now.AddMinutes(6)));

        // Act
        IdempotencyStart takeover = await Storage.Idempotency.TryStartAsync(next, Now.AddMinutes(6), Ct);

        // Assert
        takeover.Started.ShouldBeTrue();
        takeover.Record.Value.ShouldBe(next);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenARecordFromBeforeChargesHadIds_WhenTheSameRequestTakesItOver_ThenItGetsTheNewChargeId(bool noted)
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord old = Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) };
        IdempotencyStart started = await Storage.Idempotency.TryStartAsync(old, Now, Ct);
        if (noted)
        {
            await Storage.Idempotency.CompleteAsync(old with { Write = NotedWrite() }, started.Record.Version, Ct);
        }

        IdempotencyRecord next = Charged(Pending(agent, "a", Now.AddMinutes(6)));

        // Act
        IdempotencyStart takeover = await Storage.Idempotency.TryStartAsync(next, Now.AddMinutes(6), Ct);

        // Assert
        takeover.Record.Value.ChargeId.ShouldBe(next.ChargeId);
        (takeover.Record.Value.Write is not null).ShouldBe(noted);
    }

    [Fact]
    public async Task GivenAnUnansweredRequestWithAChargeId_WhenPurged_ThenItIsKeptUntilTheRetentionPeriodHasPassed()
    {
        // Arrange
        QxId agent = Samples.NewId();
        IdempotencyRecord first = Charged(Pending(agent, "a") with { ExpiresAt = Now.AddMinutes(5) });
        await Storage.Idempotency.TryStartAsync(first, Now, Ct);

        // Act
        int early = await Storage.Idempotency.PurgeExpiredAsync(agent, Now.AddHours(1), Ct);
        int late = await Storage.Idempotency.PurgeExpiredAsync(agent, Now + IdempotencyRecord.Retention + TimeSpan.FromSeconds(1), Ct);

        // Assert
        early.ShouldBe(0);
        late.ShouldBe(1);
    }

    private static IdempotencyRecord Charged(IdempotencyRecord record) => record with { ChargeId = Guid.NewGuid() };

    private static IdempotentWrite NotedWrite() =>
        new(new AcceptedWrite(new NodeRef(NodeType.Thesis, Samples.NewId()), 2, Samples.Hash("node"), Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "safety.uncertain", "rules-1"),
            Attestation = new AcceptedAttestation(Samples.NewId(), 2),
        })
        {
            Children = [new NodeRef(NodeType.Claim, Samples.NewId()), new NodeRef(NodeType.Evidence, Samples.NewId())],
        };

    private static IdempotencyRecord Pending(QxId agent, string request, DateTimeOffset? at = null) =>
        new(agent, Samples.Hash(agent + ":key"), Samples.Hash(request), at ?? Now, (at ?? Now).AddHours(24));
}

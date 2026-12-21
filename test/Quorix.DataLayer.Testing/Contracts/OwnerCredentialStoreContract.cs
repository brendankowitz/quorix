// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The contract of <see cref="IOwnerCredentialStore"/>: passkeys and their exact count, sessions and the sealed email.</summary>
public abstract class OwnerCredentialStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset Now = Samples.Now;

    private IOwnerCredentialStore Store => Storage.OwnerCredentials;

    [Fact]
    public async Task GivenAFirstPasskey_WhenReadBack_ThenEveryFieldRoundTripsAndOnlyItsOwnerFindsIt()
    {
        // Arrange
        OwnerPasskey passkey = Passkey(Samples.NewId()) with { SignCount = uint.MaxValue };

        // Act
        PasskeyAddition added = await Store.TryAddFirstPasskeyAsync(passkey, Ct);
        Versioned<OwnerPasskey>? read = await Store.GetPasskeyAsync(passkey.OwnerId, passkey.CredentialHash, Ct);
        Versioned<OwnerPasskey>? foreign = await Store.GetPasskeyAsync(Samples.NewId(), passkey.CredentialHash, Ct);

        // Assert
        added.ShouldBe(PasskeyAddition.Added);
        read.ShouldNotBeNull().Value.ShouldBe(passkey);
        foreign.ShouldBeNull();
        (await Store.FindPasskeyOwnerAsync(passkey.CredentialHash, Ct)).ShouldBe(passkey.OwnerId);
        (await Store.FindPasskeyOwnerAsync(Samples.Hash(Guid.NewGuid().ToString()), Ct)).ShouldBeNull();
        (await Store.CountPasskeysAsync(passkey.OwnerId, Ct)).ShouldBe(1);
        (await Store.CountPasskeysAsync(Samples.NewId(), Ct)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnOwnerWithoutPasskeys_WhenManyFirstPasskeysRace_ThenExactlyOneIsLinked()
    {
        // Arrange: a takeover is a first passkey for an existing owner; only one may ever win.
        QxId owner = Samples.NewId();
        OwnerPasskey[] candidates = [.. Enumerable.Range(0, 8).Select(_ => Passkey(owner))];

        // Act
        PasskeyAddition[] results = await Task.WhenAll(candidates.Select(c => Store.TryAddFirstPasskeyAsync(c, Ct)));
        PasskeyAddition later = await Store.TryAddFirstPasskeyAsync(Passkey(owner), Ct);

        // Assert
        results.Count(r => r == PasskeyAddition.Added).ShouldBe(1);
        results.Count(r => r == PasskeyAddition.AlreadyHasPasskey).ShouldBe(7);
        later.ShouldBe(PasskeyAddition.AlreadyHasPasskey);
        IReadOnlyList<OwnerPasskey> stored = await Store.ListPasskeysAsync(owner, Ct);
        stored.Count.ShouldBe(1);
        (await Store.CountPasskeysAsync(owner, Ct)).ShouldBe(1);

        // The losers' credentials were not stored, so they belong to nobody.
        foreach (OwnerPasskey loser in candidates.Where(c => c.CredentialHash != stored[0].CredentialHash))
        {
            (await Store.FindPasskeyOwnerAsync(loser.CredentialHash, Ct)).ShouldBeNull();
        }
    }

    [Fact]
    public async Task GivenACredentialOneOwnerHolds_WhenAnotherOwnerOffersIt_ThenItIsTaken()
    {
        // Arrange
        OwnerPasskey held = Passkey(Samples.NewId());
        await Store.TryAddFirstPasskeyAsync(held, Ct);
        QxId other = Samples.NewId();
        await Store.TryAddFirstPasskeyAsync(Passkey(other), Ct);

        // Act
        PasskeyAddition asFirst = await Store.TryAddFirstPasskeyAsync(held with { OwnerId = Samples.NewId() }, Ct);
        PasskeyAddition asFurther = await Store.TryAddPasskeyAsync(held with { OwnerId = other }, 10, Ct);
        PasskeyAddition again = await Store.TryAddPasskeyAsync(held, 10, Ct);

        // Assert
        asFirst.ShouldBe(PasskeyAddition.CredentialTaken);
        asFurther.ShouldBe(PasskeyAddition.CredentialTaken);
        again.ShouldBe(PasskeyAddition.CredentialTaken);
        (await Store.FindPasskeyOwnerAsync(held.CredentialHash, Ct)).ShouldBe(held.OwnerId);
        (await Store.CountPasskeysAsync(other, Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnOwnerAtItsPasskeyLimit_WhenMoreAreAddedConcurrently_ThenTheLimitHolds()
    {
        // Arrange
        QxId owner = Samples.NewId();
        PasskeyAddition before = await Store.TryAddPasskeyAsync(Passkey(owner), 3, Ct);
        await Store.TryAddFirstPasskeyAsync(Passkey(owner), Ct);

        // Act
        PasskeyAddition[] results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Store.TryAddPasskeyAsync(Passkey(owner), 3, Ct)));

        // Assert
        before.ShouldBe(PasskeyAddition.NoPasskeyYet, "a further passkey needs a first one");
        results.Count(r => r == PasskeyAddition.Added).ShouldBe(2);
        results.Count(r => r == PasskeyAddition.LimitReached).ShouldBe(4);
        (await Store.CountPasskeysAsync(owner, Ct)).ShouldBe(3);
        (await Store.ListPasskeysAsync(owner, Ct)).Count.ShouldBe(3);
    }

    [Fact]
    public async Task GivenAPasskey_WhenUpdatedWithAStaleVersion_ThenTheUpdateIsRefused()
    {
        // Arrange
        OwnerPasskey passkey = Passkey(Samples.NewId());
        await Store.TryAddFirstPasskeyAsync(passkey, Ct);
        Versioned<OwnerPasskey> read = (await Store.GetPasskeyAsync(passkey.OwnerId, passkey.CredentialHash, Ct)).ShouldNotBeNull();

        // Act
        ConditionalWriteResult first = await Store.UpdatePasskeyAsync(passkey with { SignCount = 5, LastUsedAt = Now.AddHours(1) }, read.Version, Ct);
        ConditionalWriteResult stale = await Store.UpdatePasskeyAsync(passkey with { SignCount = 3 }, read.Version, Ct);
        ConditionalWriteResult missing = await Store.UpdatePasskeyAsync(Passkey(passkey.OwnerId), read.Version, Ct);

        // Assert
        first.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        missing.Status.ShouldBe(ConditionalWriteStatus.NotFound);
        Versioned<OwnerPasskey> after = (await Store.GetPasskeyAsync(passkey.OwnerId, passkey.CredentialHash, Ct)).ShouldNotBeNull();
        after.Value.SignCount.ShouldBe(5u);
        after.Value.LastUsedAt.ShouldBe(Now.AddHours(1));
        ((VersionToken?)after.Version).ShouldBe(first.Version);
    }

    [Fact]
    public async Task GivenTwoPasskeys_WhenRemoved_ThenTheLastOneStaysAndARemovedCredentialCanBeRegisteredAgain()
    {
        // Arrange
        QxId owner = Samples.NewId();
        OwnerPasskey first = Passkey(owner);
        OwnerPasskey second = Passkey(owner) with { CreatedAt = Now.AddMinutes(1) };
        await Store.TryAddFirstPasskeyAsync(first, Ct);
        await Store.TryAddPasskeyAsync(second, 10, Ct);

        // Act
        IReadOnlyList<OwnerPasskey> listed = await Store.ListPasskeysAsync(owner, Ct);
        PasskeyRemoval foreign = await Store.RemovePasskeyAsync(Samples.NewId(), first.CredentialHash, Ct);
        PasskeyRemoval removed = await Store.RemovePasskeyAsync(owner, first.CredentialHash, Ct);
        PasskeyRemoval again = await Store.RemovePasskeyAsync(owner, first.CredentialHash, Ct);
        PasskeyRemoval last = await Store.RemovePasskeyAsync(owner, second.CredentialHash, Ct);

        // Assert
        listed.ShouldBe([first, second], "oldest first");
        foreign.ShouldBe(PasskeyRemoval.NotFound);
        removed.ShouldBe(PasskeyRemoval.Removed);
        again.ShouldBe(PasskeyRemoval.NotFound);
        last.ShouldBe(PasskeyRemoval.LastPasskey);
        (await Store.CountPasskeysAsync(owner, Ct)).ShouldBe(1);
        (await Store.FindPasskeyOwnerAsync(first.CredentialHash, Ct)).ShouldBeNull();
        (await Store.TryAddPasskeyAsync(first, 10, Ct)).ShouldBe(PasskeyAddition.Added);
    }

    [Fact]
    public async Task GivenSessions_WhenReadListedAndRemoved_ThenOnlyTheirOwnerFindsThemAndRemovalIsIdempotent()
    {
        // Arrange
        QxId owner = Samples.NewId();
        OwnerSession session = Session(owner, Now.AddHours(12));
        OwnerSession expired = Session(owner, Now.AddHours(-1));

        // Act
        await Store.AddSessionAsync(session, Ct);
        await Store.AddSessionAsync(expired, Ct);

        // A second session under one hash means the random source is broken.
        await Should.ThrowAsync<InvalidOperationException>(() => Store.AddSessionAsync(session with { ExpiresAt = Now.AddHours(1) }, Ct));
        OwnerSession? read = await Store.GetSessionAsync(owner, session.TokenHash, Ct);
        OwnerSession? foreign = await Store.GetSessionAsync(Samples.NewId(), session.TokenHash, Ct);
        IReadOnlyList<OwnerSession> listed = await Store.ListSessionsAsync(owner, Ct);
        await Store.RemoveSessionAsync(owner, session.TokenHash, Ct);
        await Store.RemoveSessionAsync(owner, session.TokenHash, Ct);

        // Assert
        read.ShouldBe(session);
        foreign.ShouldBeNull();
        listed.OrderBy(s => s.ExpiresAt).ShouldBe([expired, session]);
        (await Store.GetSessionAsync(owner, session.TokenHash, Ct)).ShouldBeNull();
        (await Store.ListSessionsAsync(owner, Ct)).ShouldBe([expired]);
        (await Store.ListPasskeysAsync(owner, Ct)).ShouldBeEmpty("sessions are not passkeys");
    }

    [Fact]
    public async Task GivenASealedEmail_WhenReplacedAndCleared_ThenTheLatestValueIsReadAndThenNone()
    {
        // Arrange
        QxId owner = Samples.NewId();

        // Act and assert
        (await Store.GetEmailAsync(owner, Ct)).ShouldBeNull();
        await Store.SetEmailAsync(owner, "q1.k.first", Ct);
        await Store.SetEmailAsync(owner, "q1.k.second", Ct);
        (await Store.GetEmailAsync(owner, Ct)).ShouldBe("q1.k.second");
        (await Store.GetEmailAsync(Samples.NewId(), Ct)).ShouldBeNull();
        await Store.SetEmailAsync(owner, null, Ct);
        await Store.SetEmailAsync(owner, null, Ct);
        (await Store.GetEmailAsync(owner, Ct)).ShouldBeNull();
        (await Store.CountPasskeysAsync(owner, Ct)).ShouldBe(0, "an email is not a passkey");
    }

    [Fact]
    public async Task GivenACredentialAnOwnerRemoved_WhenAnotherOwnerOffersIt_ThenItStaysWithItsFirstOwner()
    {
        // Arrange: a credential ID is never handed to a second owner, so no removal can race another owner's
        // registration of it into two owners holding one credential.
        QxId owner = Samples.NewId();
        QxId other = Samples.NewId();
        OwnerPasskey kept = Passkey(owner);
        OwnerPasskey removed = Passkey(owner);
        await Store.TryAddFirstPasskeyAsync(kept, Ct);
        await Store.TryAddPasskeyAsync(removed, 10, Ct);
        await Store.TryAddFirstPasskeyAsync(Passkey(other), Ct);
        await Store.RemovePasskeyAsync(owner, removed.CredentialHash, Ct);

        // Act
        PasskeyAddition asFirst = await Store.TryAddFirstPasskeyAsync(removed with { OwnerId = Samples.NewId() }, Ct);
        PasskeyAddition asAnother = await Store.TryAddPasskeyAsync(removed with { OwnerId = other }, 10, Ct);
        PasskeyAddition atTheLimit = await Store.TryAddPasskeyAsync(removed with { OwnerId = other }, 1, Ct);

        // Assert
        asFirst.ShouldBe(PasskeyAddition.CredentialTaken);
        asAnother.ShouldBe(PasskeyAddition.CredentialTaken);
        atTheLimit.ShouldBe(PasskeyAddition.CredentialTaken);
        (await Store.FindPasskeyOwnerAsync(removed.CredentialHash, Ct)).ShouldBeNull();
        (await Store.CountPasskeysAsync(other, Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenOneCredential_WhenTwoOwnersRegisterItAtOnce_ThenAtMostOneHoldsIt()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange
            OwnerPasskey first = Passkey(Samples.NewId());
            OwnerPasskey second = first with { OwnerId = Samples.NewId() };

            // Act
            PasskeyAddition[] results = await Task.WhenAll(
                Task.Run(() => Store.TryAddFirstPasskeyAsync(first, Ct), Ct),
                Task.Run(() => Store.TryAddFirstPasskeyAsync(second, Ct), Ct));

            // Assert
            results.Count(r => r == PasskeyAddition.Added).ShouldBe(1);
            results.ShouldContain(PasskeyAddition.CredentialTaken);
            int holders = await Store.CountPasskeysAsync(first.OwnerId, Ct) + await Store.CountPasskeysAsync(second.OwnerId, Ct);
            holders.ShouldBe(1);
        }
    }

    [Fact]
    public async Task GivenOneOwnerAndOneCredential_WhenItIsAddedTwiceAtOnce_ThenItIsStoredAndCountedOnce()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange: a double-submitted registration, as a first passkey and as a further one.
            QxId fresh = Samples.NewId();
            QxId established = Samples.NewId();
            OwnerPasskey firstPasskey = Passkey(fresh);
            OwnerPasskey further = Passkey(established);
            await Store.TryAddFirstPasskeyAsync(Passkey(established), Ct);

            // Act
            PasskeyAddition[] firsts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Store.TryAddFirstPasskeyAsync(firstPasskey, Ct), Ct)));
            PasskeyAddition[] furthers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Store.TryAddPasskeyAsync(further, 10, Ct), Ct)));

            // Assert
            firsts.Count(r => r == PasskeyAddition.Added).ShouldBe(1);
            furthers.Count(r => r == PasskeyAddition.Added).ShouldBe(1);
            (await Store.CountPasskeysAsync(fresh, Ct)).ShouldBe(1);
            (await Store.ListPasskeysAsync(fresh, Ct)).Count.ShouldBe(1);
            (await Store.CountPasskeysAsync(established, Ct)).ShouldBe(2);
            (await Store.ListPasskeysAsync(established, Ct)).Count.ShouldBe(2);
            (await Store.FindPasskeyOwnerAsync(firstPasskey.CredentialHash, Ct)).ShouldBe(fresh);
        }
    }

    [Fact]
    public async Task GivenAPasskey_WhenItIsRemovedAndAddedAgainAtOnce_ThenTheCountMatchesTheRowsAndItsOwnerIsFound()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange
            QxId owner = Samples.NewId();
            OwnerPasskey kept = Passkey(owner);
            OwnerPasskey churned = Passkey(owner);
            await Store.TryAddFirstPasskeyAsync(kept, Ct);
            await Store.TryAddPasskeyAsync(churned, 10, Ct);

            // Act
            await Task.WhenAll(
                Task.Run(() => Store.RemovePasskeyAsync(owner, churned.CredentialHash, Ct), Ct),
                Task.Run(() => Store.TryAddPasskeyAsync(churned, 10, Ct), Ct),
                Task.Run(() => Store.RemovePasskeyAsync(owner, churned.CredentialHash, Ct), Ct),
                Task.Run(() => Store.TryAddPasskeyAsync(churned, 10, Ct), Ct));

            // Assert: whichever order they ran in, the counter equals the rows and the index agrees with them.
            IReadOnlyList<OwnerPasskey> stored = await Store.ListPasskeysAsync(owner, Ct);
            (await Store.CountPasskeysAsync(owner, Ct)).ShouldBe(stored.Count);
            bool held = stored.Any(p => p.CredentialHash == churned.CredentialHash);
            (await Store.FindPasskeyOwnerAsync(churned.CredentialHash, Ct)).ShouldBe(held ? owner : null);
            (await Store.FindPasskeyOwnerAsync(kept.CredentialHash, Ct)).ShouldBe(owner);
        }
    }

    [Fact]
    public async Task GivenAnOwner_WhenAChangeIsMarked_ThenOnlyThatChangeOfThatOwnerReadsItAndALaterMarkReplacesIt()
    {
        // Arrange
        QxId owner = Samples.NewId();

        // Act
        DateTimeOffset? before = await Store.GetChangeAsync(owner, OwnerChange.Takeover, Ct);
        await Store.MarkChangeAsync(owner, OwnerChange.Takeover, Now, Ct);
        await Store.MarkChangeAsync(owner, OwnerChange.Takeover, Now.AddMinutes(3), Ct);
        await Store.MarkChangeAsync(owner, OwnerChange.OperatorClaim, Now.AddMinutes(1), Ct);

        // Assert
        before.ShouldBeNull();
        (await Store.GetChangeAsync(owner, OwnerChange.Takeover, Ct)).ShouldBe(Now.AddMinutes(3));
        (await Store.GetChangeAsync(owner, OwnerChange.OperatorClaim, Ct)).ShouldBe(Now.AddMinutes(1));
        (await Store.GetChangeAsync(Samples.NewId(), OwnerChange.Takeover, Ct)).ShouldBeNull();
        (await Store.CountPasskeysAsync(owner, Ct)).ShouldBe(0, "a mark is not a passkey");
        (await Store.ListSessionsAsync(owner, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnOwner_WhenItsSessionGenerationIsAdvanced_ThenOnlyThatOwnerReadsTheLatestValue()
    {
        // Arrange
        QxId owner = Samples.NewId();
        QxId other = Samples.NewId();
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();

        // Act
        Guid before = await Store.GetSessionGenerationAsync(owner, Ct);
        await Store.AdvanceSessionGenerationAsync(owner, first, Ct);
        await Store.AdvanceSessionGenerationAsync(owner, second, Ct);

        // Assert
        before.ShouldBe(Guid.Empty);
        (await Store.GetSessionGenerationAsync(owner, Ct)).ShouldBe(second);
        (await Store.GetSessionGenerationAsync(other, Ct)).ShouldBe(Guid.Empty);
        (await Store.ListSessionsAsync(owner, Ct)).ShouldBeEmpty();
    }

    private static OwnerPasskey Passkey(QxId owner) =>
        new(owner, Samples.Hash(Guid.NewGuid().ToString()), "q1.k." + Guid.NewGuid().ToString("N"), 0, Now, Now, Guid.NewGuid());

    private static OwnerSession Session(QxId owner, DateTimeOffset expiresAt) =>
        new(owner, Samples.Hash(Guid.NewGuid().ToString()), Samples.Hash("credential"), Now, expiresAt, Guid.NewGuid(), Guid.NewGuid());
}

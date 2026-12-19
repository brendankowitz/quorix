// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Who redeemed an agent's claim ticket, when, and how: the claim's audit record. Written once with the
/// redemption (insert-if-absent) and never changed, so a retried claim leaves the first record in place.
/// </summary>
public sealed record AgentClaimRedemption
{
    /// <summary>Longest operator name.</summary>
    public const int MaxOperatorLength = 64;

    /// <param name="ownerId">The owner the ticket is redeemed for.</param>
    /// <param name="redeemedAt">When it was redeemed.</param>
    /// <param name="method">How.</param>
    /// <param name="operatorName">The operator who claimed the agent; present exactly when <paramref name="method"/> is <see cref="ClaimMethod.Operator"/>.</param>
    /// <exception cref="ArgumentException">The method is unknown, or the operator name is missing, malformed or given for an owner redemption.</exception>
    public AgentClaimRedemption(QxId ownerId, DateTimeOffset redeemedAt, ClaimMethod method, string? operatorName)
    {
        if (!Enum.IsDefined(method))
        {
            throw new ArgumentException($"Unknown claim method {(int)method}.", nameof(method));
        }

        if (method == ClaimMethod.Operator ? !IsValidOperatorName(operatorName) : operatorName is not null)
        {
            throw new ArgumentException(
                $"An operator claim names its operator ({OperatorNameRule}); an owner claim names none.",
                nameof(operatorName));
        }

        OwnerId = ownerId;
        RedeemedAt = redeemedAt;
        Method = method;
        OperatorName = operatorName;
    }

    /// <summary>The rule <see cref="IsValidOperatorName"/> checks, for error messages.</summary>
    public const string OperatorNameRule = "1-64 ASCII letters, digits or . _ : - characters, starting with a letter or digit";

    public QxId OwnerId { get; }

    public DateTimeOffset RedeemedAt { get; }

    public ClaimMethod Method { get; }

    /// <summary>The operator, for example <c>github:octocat</c>; null for an owner redemption.</summary>
    public string? OperatorName { get; }

    /// <summary>A redemption by the signed-in owner with the claim token.</summary>
    public static AgentClaimRedemption ByOwner(QxId ownerId, DateTimeOffset redeemedAt) => new(ownerId, redeemedAt, ClaimMethod.Owner, null);

    /// <summary>A redemption by the platform operator on the owner's behalf.</summary>
    public static AgentClaimRedemption ByOperator(QxId ownerId, DateTimeOffset redeemedAt, string operatorName) => new(ownerId, redeemedAt, ClaimMethod.Operator, operatorName);

    /// <summary>True for a name that meets <see cref="OperatorNameRule"/>. The name is stored and logged, so it admits no spaces, <c>@</c> or control characters.</summary>
    public static bool IsValidOperatorName([NotNullWhen(true)] string? name) =>
        name is { Length: > 0 and <= MaxOperatorLength }
        && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');
}

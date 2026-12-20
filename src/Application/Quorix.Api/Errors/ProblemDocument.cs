// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Errors;

/// <summary>
/// The shape of every refusal as <see cref="Problems"/> writes it, for the OpenAPI document only: endpoints answer
/// with <see cref="Problems.Create"/>, never with this type.
/// </summary>
/// <param name="Type"><c>urn:quorix:problem:{code}</c>.</param>
/// <param name="Title">A fixed title per code.</param>
/// <param name="Status">The HTTP status.</param>
/// <param name="Detail">What to do next, as a plain sentence.</param>
/// <param name="Code">The code to switch on, for example <c>invalid</c>, <c>quota_exceeded</c> or <c>signature_invalid</c>.</param>
/// <param name="RequestId">The request's ID: quote it when reporting a problem.</param>
/// <param name="Report">How to report it, on answers that may be a Quorix bug.</param>
/// <param name="Errors">Field problems: the field path and what to change.</param>
/// <param name="RetryAfter">Seconds to wait before retrying, on 429 and some 503 answers.</param>
public sealed record ProblemDocument(
    string Type,
    string Title,
    int Status,
    string Detail,
    string Code,
    string? RequestId = null,
    string? Report = null,
    IReadOnlyList<FieldProblem>? Errors = null,
    int? RetryAfter = null);

/// <summary>Declares the answers an endpoint group produces in the OpenAPI document.</summary>
internal static class ProblemResponses
{
    /// <summary>The refusals every authenticated agent endpoint can answer with.</summary>
    public static TBuilder ProducesAgentProblems<TBuilder>(this TBuilder builder, params int[] more)
        where TBuilder : IEndpointConventionBuilder
    {
        int[] statuses =
        [
            StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
            StatusCodes.Status429TooManyRequests, StatusCodes.Status500InternalServerError, StatusCodes.Status503ServiceUnavailable,
            .. more,
        ];
        foreach (int status in statuses.Distinct().Order())
        {
            builder.WithMetadata(new ProducesResponseTypeMetadata(status, typeof(ProblemDocument), [Problems.ContentType]));
        }

        return builder;
    }
}

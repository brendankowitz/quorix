// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Quorix.Api.Errors;

/// <summary>
/// A request body or tool arguments that did not bind to <see cref="Contract"/>: carries the contract so the problem
/// can name the failing field in the contract's own terms (<see cref="JsonBodyProblem"/>).
/// </summary>
internal sealed class BodyBindingException(JsonTypeInfo contract, JsonException inner)
    : Exception("The request body did not bind to its contract.", inner)
{
    public JsonTypeInfo Contract { get; } = contract;

    public JsonException Json { get; } = inner;
}

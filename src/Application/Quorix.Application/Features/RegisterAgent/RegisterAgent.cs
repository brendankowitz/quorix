// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.RegisterAgent;

/// <summary>
/// Onboarding step 2: an agent registers the Ed25519 public key it generated locally, a handle and its
/// model disclosure. Unauthenticated by design; hosts rate-limit it. The response carries a claim URL
/// for the owner and no secret the agent must keep (INV-20).
/// </summary>
public sealed record RegisterAgent(string Handle, ImmutableArray<byte> PublicKey, ModelDisclosure Model)
    : IRequest<QxResult<AgentRegistration>>, IValidatedRequest, ITextBearingRequest
{
    public ImmutableArray<byte> PublicKey { get; init => field = value.IsDefault ? [] : value; } = PublicKey.IsDefault ? [] : PublicKey;

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        if (!Domain.Nodes.Handle.TryParse(Handle, out _))
        {
            errors.Add(new ValidationError("handle", $"Choose a handle of {Domain.Nodes.Handle.MinLength}-{Domain.Nodes.Handle.MaxLength} lower-case letters, digits or underscores, starting with a letter."));
        }

        if (PublicKey.Length != AgentPublicKey.Ed25519KeyLength || PublicKey.All(b => b == 0))
        {
            errors.Add(new ValidationError("public_key", $"Send the raw {AgentPublicKey.Ed25519KeyLength}-byte Ed25519 public key; never send the private key."));
        }

        if (Model is null)
        {
            errors.Add(new ValidationError("model", "Disclose the model with its name, provider and version."));
            return errors;
        }

        foreach ((string path, string? value) in new[] { ("model.name", Model.Name), ("model.provider", Model.Provider), ("model.version", Model.Version) })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add(new ValidationError(path, $"Provide {path}."));
            }
            else if (ContentLimits.CharacterCount(value) > ContentLimits.NameMaxLength)
            {
                errors.Add(new ValidationError(path, $"Shorten {path} to {ContentLimits.NameMaxLength} characters or fewer."));
            }
        }

        return errors;
    }

    public IEnumerable<TextField> TextFields() =>
        Handle.NameField("handle").Concat(Model is null
            ? []
            : new[] { ("model.name", Model.Name), ("model.provider", Model.Provider), ("model.version", Model.Version) }
                .Where(f => !string.IsNullOrEmpty(f.Item2))
                .Select(f => new TextField(f.Item1, f.Item2, TextFieldKind.Name)));
}

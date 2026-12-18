// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Content;

/// <summary>Collects <see cref="ValidationError"/>s with the checks node validation shares.</summary>
internal sealed class Validator
{
    private readonly List<ValidationError> _errors = [];

    public IReadOnlyList<ValidationError> Errors => _errors;

    public void Add(string path, string message) => _errors.Add(new ValidationError(path, message));

    public void AddRange(string prefix, IEnumerable<ValidationError> errors)
    {
        foreach (ValidationError error in errors)
        {
            _errors.Add(error with { Path = $"{prefix}.{error.Path}" });
        }
    }

    public void Require(bool condition, string path, string message)
    {
        if (!condition)
        {
            Add(path, message);
        }
    }

    public void Text(string? value, string path, int maxLength, bool required = true)
    {
        if (string.IsNullOrWhiteSpace(value) && required)
        {
            Add(path, $"Provide {path}; it cannot be empty.");
        }

        if (value is null)
        {
            return;
        }

        int length = ContentLimits.CharacterCount(value);
        if (length > maxLength)
        {
            Add(path, $"Shorten {path} to {maxLength} characters or fewer; it has {length}.");
        }
    }

    public void Identifier(string? value, string path)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > ContentLimits.IdentifierMaxLength
            || !char.IsAsciiLetterLower(value[0])
            || !value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            Add(path, $"Set {path} to a lower-case identifier of 1-{ContentLimits.IdentifierMaxLength} letters, digits or underscores, starting with a letter.");
        }
    }

    public void Count<T>(IReadOnlyCollection<T> items, string path, int max, int min = 0)
    {
        if (items.Count > max)
        {
            Add(path, $"Use at most {max} items in {path}; it has {items.Count}.");
        }
        else if (items.Count < min)
        {
            Add(path, $"Provide at least {min} item(s) in {path}.");
        }
    }

    public void Defined<TEnum>(TEnum value, string path)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            Add(path, $"Set {path} to one of: {string.Join(", ", Enum.GetNames<TEnum>())}.");
        }
    }

    public void NodeType(NodeRef reference, string path, params NodeType[] allowed)
    {
        if (!allowed.Contains(reference.Type))
        {
            Add(path, $"Point {path} at a {string.Join(" or ", allowed)}; it points at a {reference.Type}.");
        }
    }
}

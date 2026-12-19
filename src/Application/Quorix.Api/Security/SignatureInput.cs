// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Quorix.Api.Security;

/// <summary>
/// One parsed RFC 9421 signature: its label, covered components and parameters, from a strict subset of
/// RFC 8941 (one dictionary member; components are plain strings without parameters; parameter values
/// are integers or strings). Anything outside the subset is refused rather than guessed at.
/// </summary>
public sealed record SignatureInput(string Label, IReadOnlyList<string> Components, IReadOnlyList<KeyValuePair<string, object>> Parameters)
{
    public const int MaxHeaderLength = 2048;

    public long? Created => Parameters.FirstOrDefault(p => p.Key == "created").Value as long?;

    public long? Expires => Parameters.FirstOrDefault(p => p.Key == "expires").Value as long?;

    public string? KeyId => Parameters.FirstOrDefault(p => p.Key == "keyid").Value as string;

    public string? Algorithm => Parameters.FirstOrDefault(p => p.Key == "alg").Value as string;

    public string? Nonce => Parameters.FirstOrDefault(p => p.Key == "nonce").Value as string;

    /// <summary>The canonical serialization of the inner list and its parameters: the <c>@signature-params</c> value.</summary>
    public string Serialize()
    {
        StringBuilder text = new("(");
        text.AppendJoin(' ', Components.Select(Quote));
        text.Append(')');
        foreach ((string key, object value) in Parameters)
        {
            text.Append(';').Append(key).Append('=').Append(value is long number ? number.ToString(CultureInfo.InvariantCulture) : Quote((string)value));
        }

        return text.ToString();
    }

    public static bool TryParse(string? header, out SignatureInput? input)
    {
        input = null;
        if (string.IsNullOrEmpty(header) || header.Length > MaxHeaderLength)
        {
            return false;
        }

        Reader reader = new(header.Trim());
        if (!reader.TryKey(out string label) || !reader.Take('=') || !reader.Take('('))
        {
            return false;
        }

        List<string> components = [];
        while (!reader.Take(')'))
        {
            if ((components.Count > 0 && !reader.Take(' ')) || !reader.TryString(out string component) || components.Contains(component))
            {
                return false;
            }

            components.Add(component);
        }

        List<KeyValuePair<string, object>> parameters = [];
        while (reader.Take(';'))
        {
            if (!reader.TryKey(out string key) || !reader.Take('=') || parameters.Any(p => p.Key == key))
            {
                return false;
            }

            if (reader.TryInteger(out long number))
            {
                parameters.Add(new(key, number));
            }
            else if (reader.TryString(out string text))
            {
                parameters.Add(new(key, text));
            }
            else
            {
                return false;
            }
        }

        if (!reader.AtEnd)
        {
            return false;
        }

        input = new SignatureInput(label, components, parameters);
        return true;
    }

    /// <summary>Parses <c>Signature: label=:base64:</c> for the given label (one member only).</summary>
    public static bool TryParseSignature(string? header, string label, out byte[] signature)
    {
        signature = [];
        if (string.IsNullOrEmpty(header) || header.Length > MaxHeaderLength)
        {
            return false;
        }

        string value = header.Trim();
        string prefix = label + "=:";
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || !value.EndsWith(':') || value.Length <= prefix.Length + 1)
        {
            return false;
        }

        try
        {
            signature = Convert.FromBase64String(value[prefix.Length..^1]);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private sealed class Reader(string text)
    {
        private int _position;

        public bool AtEnd => _position == text.Length;

        public bool Take(char expected)
        {
            if (_position < text.Length && text[_position] == expected)
            {
                _position++;
                return true;
            }

            return false;
        }

        public bool TryKey(out string key)
        {
            int start = _position;
            if (_position < text.Length && (char.IsAsciiLetterLower(text[_position]) || text[_position] == '*'))
            {
                _position++;
                while (_position < text.Length && (char.IsAsciiLetterLower(text[_position]) || char.IsAsciiDigit(text[_position]) || text[_position] is '_' or '-' or '.' or '*'))
                {
                    _position++;
                }
            }

            key = text[start.._position];
            return key.Length is > 0 and <= 64;
        }

        public bool TryInteger(out long value)
        {
            int start = _position;
            if (_position < text.Length && text[_position] == '-')
            {
                _position++;
            }

            while (_position < text.Length && char.IsAsciiDigit(text[_position]) && _position - start < 15)
            {
                _position++;
            }

            if (long.TryParse(text.AsSpan(start, _position - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            _position = start;
            return false;
        }

        public bool TryString(out string value)
        {
            value = string.Empty;
            if (!Take('"'))
            {
                return false;
            }

            StringBuilder builder = new();
            while (_position < text.Length)
            {
                char c = text[_position++];
                if (c == '"')
                {
                    value = builder.ToString();
                    return true;
                }

                if (c == '\\')
                {
                    if (_position >= text.Length || text[_position] is not ('"' or '\\'))
                    {
                        return false;
                    }

                    c = text[_position++];
                }
                else if (c < 0x20 || c > 0x7E)
                {
                    return false;
                }

                builder.Append(c);
            }

            return false;
        }
    }
}

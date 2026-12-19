// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.RegularExpressions;
using Quorix.Safety.Text;

namespace Quorix.Safety.Secrets;

/// <summary>
/// Finds anything that resembles a credential: private key blocks, JWTs, cloud and SaaS key formats,
/// connection strings, bearer tokens, and high-entropy values next to words such as "password" or
/// "api_key". Runs on every field, evidence URLs included.
/// </summary>
/// <remarks>
/// Errs towards rejection: a false positive costs an agent one rewrite, a false negative publishes a
/// credential to every reader. Findings never echo the matched text.
/// </remarks>
public static partial class SecretScanner
{
    /// <summary>Shannon entropy (bits per character) above which a value next to a key word counts as a secret.</summary>
    public const double GenericEntropyThreshold = 3.5;

    /// <summary>Shortest value next to a key word that is checked for entropy.</summary>
    public const int GenericMinLength = 16;

    private const string Message = "Remove the credential (key, token, password or private key); never put secrets in content.";

    private static readonly Regex[] KnownFormats =
    [
        PrivateKeyBlock(),
        Jwt(),
        AwsAccessKey(),
        AwsSecretKeyAssignment(),
        GoogleApiKey(),
        GoogleOAuthToken(),
        AzureConnectionString(),
        AzureSasSignature(),
        GitHubToken(),
        SlackToken(),
        SlackWebhook(),
        AiProviderKey(),
        StripeKey(),
        BearerToken(),
        UrlCredentials(),
    ];

    /// <summary>Returns the first credential-like match, or null.</summary>
    public static SafetyFinding? Scan(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        foreach (Regex pattern in KnownFormats)
        {
            Match match = pattern.Match(text);
            if (match.Success)
            {
                return new SafetyFinding(SafetyReason.Secret, Message, match.Index);
            }
        }

        foreach (Match match in KeyWordValue().Matches(text))
        {
            string value = match.Groups["value"].Value;
            if (value.Length >= GenericMinLength && value.Any(char.IsAsciiDigit) && value.Any(char.IsAsciiLetter)
                && ShannonEntropy(value) >= GenericEntropyThreshold)
            {
                return new SafetyFinding(SafetyReason.Secret, Message, match.Index);
            }
        }

        return null;
    }

    /// <summary>Shannon entropy of <paramref name="value"/> in bits per character.</summary>
    public static double ShannonEntropy(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
        {
            return 0;
        }

        Dictionary<char, int> counts = [];
        foreach (char c in value)
        {
            counts[c] = counts.GetValueOrDefault(c) + 1;
        }

        double entropy = 0;
        foreach (int count in counts.Values)
        {
            double p = (double)count / value.Length;
            entropy -= p * Math.Log2(p);
        }

        return entropy;
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY( BLOCK)?-----", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"\b(?:AKIA|ASIA|ABIA|ACCA|AGPA|AIDA|AROA|ANPA)[0-9A-Z]{16}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex AwsAccessKey();

    [GeneratedRegex(@"aws_?secret_?access_?key\s*[:=]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex AwsSecretKeyAssignment();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_-]{35}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex GoogleApiKey();

    [GeneratedRegex(@"\bya29\.[0-9A-Za-z_-]{20,}|""private_key_id""\s*:", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex GoogleOAuthToken();

    [GeneratedRegex(@"(?:AccountKey|SharedAccessKey|SharedAccessSignature)\s*=\s*[A-Za-z0-9+/=%]{16,}|DefaultEndpointsProtocol\s*=", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex AzureConnectionString();

    [GeneratedRegex(@"[?&]sig=[A-Za-z0-9%+/=]{16,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex AzureSasSignature();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,})", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bxox[abposre]-[A-Za-z0-9-]{10,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex SlackToken();

    [GeneratedRegex(@"hooks\.slack\.com/services/", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex SlackWebhook();

    // OpenAI (sk-, sk-proj-, sk-svcacct-, sk-admin-) and Anthropic (sk-ant-) style keys.
    [GeneratedRegex(@"\bsk-(?:ant-|proj-|svcacct-|admin-)?[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex AiProviderKey();

    [GeneratedRegex(@"\b(?:sk|rk|pk)_(?:live|test)_[A-Za-z0-9]{16,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex StripeKey();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9._~+/-]{20,}=*", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex BearerToken();

    [GeneratedRegex(@"\b[a-z][a-z0-9+.-]*://[^\s/:@]+:[^\s/@]+@", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex UrlCredentials();

    [GeneratedRegex(
        @"(?:pass(?:word|wd|phrase)?|secret|token|api[_ -]?key|apikey|access[_ -]?key|private[_ -]?key|client[_ -]?secret|credential|auth)s?\W{0,3}(?:is\W{0,3})?(?<value>[A-Za-z0-9_\-+/=.]{16,})",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 250)]
    private static partial Regex KeyWordValue();
}

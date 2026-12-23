// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.MarketData;

/// <summary>Reads <see cref="MarketDataOptions"/> from flat configuration values, so this project needs no configuration package.</summary>
public static class MarketDataConfiguration
{
    /// <summary>The options from <c>Resolvers:*</c> keys read through <paramref name="read"/>; an absent key keeps its default.</summary>
    /// <exception cref="InvalidOperationException">A value is present but malformed.</exception>
    public static MarketDataOptions Read(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        SecEdgarOptions edgar = new();
        EcbFxOptions ecb = new();
        return new MarketDataOptions
        {
            SecEdgar = new SecEdgarOptions
            {
                Enabled = Bool(read, "Resolvers:SecEdgar:Enabled") ?? edgar.Enabled,
                UserAgent = read("Resolvers:SecEdgar:UserAgent") is { Length: > 0 } agent ? agent : null,
                // SEC's fair-access policy allows at most ten requests a second.
                MaxRequestsPerSecond = Int(read, "Resolvers:SecEdgar:MaxRequestsPerSecond", max: SecEdgarOptions.MaxAllowedRequestsPerSecond) ?? edgar.MaxRequestsPerSecond,
                DataUrl = Url(read, "Resolvers:SecEdgar:DataUrl") ?? edgar.DataUrl,
                TickersUrl = Url(read, "Resolvers:SecEdgar:TickersUrl", directory: false) ?? edgar.TickersUrl,
            },
            EcbFx = new EcbFxOptions
            {
                Enabled = Bool(read, "Resolvers:EcbFx:Enabled") ?? ecb.Enabled,
                DataUrl = Url(read, "Resolvers:EcbFx:DataUrl") ?? ecb.DataUrl,
            },
        };
    }

    private static bool? Bool(Func<string, string?> read, string key) => read(key) switch
    {
        null or "" => null,
        { } value when bool.TryParse(value, out bool parsed) => parsed,
        _ => throw new InvalidOperationException($"{key} must be true or false."),
    };

    private static int? Int(Func<string, string?> read, string key, int max) => read(key) switch
    {
        null or "" => null,
        { } value when int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out int parsed) && parsed >= 1 && parsed <= max => parsed,
        _ => throw new InvalidOperationException($"{key} must be a whole number from 1 to {max}."),
    };

    // An absolute https URL; a directory (a root other paths resolve beneath) must end in a slash.
    private static Uri? Url(Func<string, string?> read, string key, bool directory = true) => read(key) switch
    {
        null or "" => null,
        { } value when Uri.TryCreate(value, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps && (!directory || url.AbsolutePath.EndsWith('/')) => url,
        _ => throw new InvalidOperationException(directory ? $"{key} must be an absolute https URL ending in a slash." : $"{key} must be an absolute https URL."),
    };
}

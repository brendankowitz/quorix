// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;

namespace Quorix.Markets;

/// <summary>
/// The current ISO 4217 codes of money in circulation, from the list the standard's maintenance agency published on
/// 17 September 2026. Kept in code rather than read from culture data, which differs between machines. Left out are the
/// codes nothing is quoted in: funds (<c>CLF</c>, <c>USN</c>), units of account (<c>XDR</c>), metals (<c>XAU</c>), testing
/// (<c>XTS</c>) and no currency (<c>XXX</c>).
/// </summary>
public static class CurrencyCodes
{
    private static readonly FrozenSet<string> Current = FrozenSet.ToFrozenSet(
        """
        AED AFN ALL AMD AOA ARS AUD AWG AZN BAM BBD BDT BHD BIF BMD BND BOB BRL BSD BTN
        BWP BYN BZD CAD CDF CHF CLP CNY COP CRC CUP CVE CZK DJF DKK DOP DZD EGP ERN ETB
        EUR FJD FKP GBP GEL GHS GIP GMD GNF GTQ GYD HKD HNL HTG HUF IDR ILS INR IQD IRR
        ISK JMD JOD JPY KES KGS KHR KMF KPW KRW KWD KYD KZT LAK LBP LKR LRD LSL LYD MAD
        MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN MYR MZN NAD NGN NIO NOK NPR NZD OMR
        PAB PEN PGK PHP PKR PLN PYG QAR RON RSD RUB RWF SAR SBD SCR SDG SEK SGD SHP SLE
        SOS SRD SSP STN SVC SYP SZL THB TJS TMT TND TOP TRY TTD TWD TZS UAH UGX USD UYU
        UZS VED VES VND VUV WST XAF XCD XCG XOF XPF YER ZAR ZMW ZWG
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
        StringComparer.Ordinal);

    /// <summary>True when <paramref name="code"/>, in upper case, is a current currency.</summary>
    public static bool IsCurrent(string? code) => code is not null && Current.Contains(code);
}

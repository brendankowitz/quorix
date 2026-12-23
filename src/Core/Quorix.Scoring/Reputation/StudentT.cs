// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>Quantiles of Student's t distribution, for intervals around a mean of few independent parts.</summary>
public static class StudentT
{
    // The 0.95 quantile of the standard normal distribution, which t approaches as its degrees of freedom grow.
    private const double Normal = 1.6448536269514722;

    // The 0.95 quantile for 1 to 30 degrees of freedom.
    private static readonly double[] Table =
    [
        6.313752, 2.919986, 2.353363, 2.131847, 2.015048, 1.943180, 1.894579, 1.859548, 1.833113, 1.812461,
        1.795885, 1.782288, 1.770933, 1.761310, 1.753050, 1.745884, 1.739607, 1.734064, 1.729133, 1.724718,
        1.720743, 1.717144, 1.713872, 1.710882, 1.708141, 1.705618, 1.703288, 1.701131, 1.699127, 1.697261,
    ];

    /// <summary>
    /// The 0.95 quantile, so that plus and minus this many standard errors spans 90%. Read from a table up to 30
    /// degrees of freedom, and from the expansion around the normal quantile above that.
    /// </summary>
    public static double Quantile95(int degreesOfFreedom)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(degreesOfFreedom, 1);
        if (degreesOfFreedom <= Table.Length)
        {
            return Table[degreesOfFreedom - 1];
        }

        double n = degreesOfFreedom;
        double z2 = Normal * Normal;
        double first = Normal * (z2 + 1) / 4;
        double second = Normal * ((((5 * z2) + 16) * z2) + 3) / 96;
        double third = Normal * ((((((3 * z2) + 19) * z2) + 17) * z2) - 15) / 384;
        return Normal + (first / n) + (second / (n * n)) + (third / (n * n * n));
    }
}

using System.Globalization;

namespace Zmist.Core.Costs;

/// <summary>An amount of US dollars stored as whole nanodollars (10⁻⁹ $), so sums stay exact.</summary>
public readonly record struct Money(long Nanodollars) : IComparable<Money>
{
    public static readonly Money Zero = new(0);

    public static Money FromDollars(double value) => new((long)Math.Round(value * 1_000_000_000, MidpointRounding.AwayFromZero));

    public double Dollars => Nanodollars / 1_000_000_000.0;

    /// <summary><c>$4</c>, <c>$0.12</c>, <c>$0.0002</c>: as few digits as the amount needs, at least cents.</summary>
    public string Formatted
    {
        get
        {
            var dollars = Dollars;
            int digits;
            if (dollars != 0 && Math.Abs(dollars) < 0.01)
            {
                digits = 4;
            }
            else if (dollars == Math.Round(dollars))
            {
                digits = 0;
            }
            else
            {
                digits = 2;
            }
            return dollars.ToString("C" + digits.ToString(CultureInfo.InvariantCulture), UsDollars);
        }
    }

    private static readonly NumberFormatInfo UsDollars = CreateUsDollars();

    private static NumberFormatInfo CreateUsDollars()
    {
        var format = (NumberFormatInfo)CultureInfo.GetCultureInfo("en-US").NumberFormat.Clone();
        format.CurrencyNegativePattern = 1;
        return format;
    }

    public static Money operator +(Money left, Money right) => new(left.Nanodollars + right.Nanodollars);

    public static Money operator *(Money left, long right) => new(left.Nanodollars * right);

    public static bool operator <(Money left, Money right) => left.Nanodollars < right.Nanodollars;

    public static bool operator >(Money left, Money right) => left.Nanodollars > right.Nanodollars;

    public static bool operator <=(Money left, Money right) => left.Nanodollars <= right.Nanodollars;

    public static bool operator >=(Money left, Money right) => left.Nanodollars >= right.Nanodollars;

    public int CompareTo(Money other) => Nanodollars.CompareTo(other.Nanodollars);

    public static Money Add(Money left, Money right) => left + right;

    public static Money Multiply(Money left, long right) => left * right;
}

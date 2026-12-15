namespace SpaceBattle.Lib;

/// <summary>
/// Angle as an exact fraction a/b (full turn = 1). Stored as a normalized fraction:
/// the constructor divides numerator and denominator by their GCD, so equal headings
/// always compare and hash equal (2/4 becomes 1/2). No float/double is computed or
/// stored, so there is no rounding drift; <see cref="ToRadians"/> is the only place
/// the value is approximated, and only when a consumer needs trigonometry.
/// </summary>
public class Angle
{
    private readonly int numerator;
    private readonly int denominator;

    public Angle(int n, int d)
    {
        if (d == 0)
        {
            throw new System.ArgumentException();
        }

        var gcd = GCD(System.Math.Abs(n), System.Math.Abs(d));
        this.numerator = n / gcd;
        this.denominator = d / gcd;
    }

    /// <summary>Fraction numerator (a), already reduced.</summary>
    public int Numerator => numerator;

    /// <summary>Fraction denominator (b), positive and already reduced.</summary>
    public int Denominator => denominator;

    /// <summary>(double)numerator / denominator; full turn = 1. Only for consumers that need trigonometry.</summary>
    public double ToRadians() => (double)numerator / denominator * System.Math.PI * 2.0;

    public override string ToString()
    {
        return $"{this.numerator} / {this.denominator}";
    }

    private static int GCD(int a, int b)
    {
        return b == 0 ? a : GCD(b, a % b);
    }

    public static Angle operator +(Angle a1, Angle a2)
    {
        return new Angle(a1.numerator * a2.denominator + a2.numerator * a1.denominator, a1.denominator * a2.denominator);
    }

    public static bool operator ==(Angle a1, Angle a2)
    {
        return !(a1.numerator != a2.numerator || a1.denominator != a2.denominator);
    }

    public static bool operator !=(Angle a1, Angle a2)
    {
        return !(a1 == a2);
    }

    public override bool Equals(object? obj)
    {
        return obj is Angle a &&
         numerator == a.numerator &&
         denominator == a.denominator;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(numerator, denominator);
    }
}

namespace SpaceBattle.Lib;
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
    public int Numerator => numerator;
    public int Denominator => denominator;
    public double ToRadians() => (double)numerator / denominator * System.Math.PI * 2.0;
    public override string ToString()

    {
        return $"{this.numerator} / {this.denominator}";
    }
    private static int GCD(int a, int b)
    {
        if (b == 0)
            return a;
        return GCD(b, a % b);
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

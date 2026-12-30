using System.Globalization;

namespace SpaceBattle.Server.Routing;
public readonly record struct EntityKey
{
    public const char GameKind = 'g';
    public const char UserKind = 'u';
    private const int HexDigits = 16;
    private const int KindPrefixLength = 2;
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;
    private readonly string _text;
    private EntityKey(char kind, string name, ulong hash)
    {
        Kind = kind;

        Name = name;
        Hash = hash;
        _text = string.Concat(kind, ".", hash.ToString("x16", CultureInfo.InvariantCulture));
    }
    public char Kind { get; }
    public string Name { get; }
    public ulong Hash { get; }
    public string Text => _text;
    public static EntityKey ForGame(string name) => new(GameKind, name, HashOf(name));
    public static EntityKey ForUser(string name) => new(UserKind, name, HashOf(name));
    public static ulong HashOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        unchecked
        {
            var hash = FnvOffsetBasis;
            foreach (var ch in name)

            {
                hash ^= ch;
                hash *= FnvPrime;
            }
            return hash;
        }
    }

    public static bool TryParse(string? text, out EntityKey key)

    {
        key = default;
        if (text is null ||
            text.Length != KindPrefixLength + HexDigits ||
            text[1] != '.' ||
            (text[0] != GameKind && text[0] != UserKind))
        {
            return false;

        }
        ulong hash = 0;

        for (var i = KindPrefixLength; i < text.Length; i++)
        {

            var digit = HexValue(text[i]);
            if (digit < 0)

                return false;
            hash = (hash << 4) | (uint)digit;
        }
        key = new EntityKey(text[0], string.Empty, hash);
        return true;
    }

    public static bool IsKeyText(string? name) => TryParse(name, out _);

    private static int HexValue(char ch)
    {
        if (ch >= '0' && ch <= '9')
            return ch - '0';
        if (ch >= 'a' && ch <= 'f')
            return ch - 'a' + 10;
        return -1;
    }
    public override string ToString() => _text ?? string.Empty;
}

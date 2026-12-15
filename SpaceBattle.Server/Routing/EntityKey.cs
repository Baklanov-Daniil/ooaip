using System.Globalization;

namespace SpaceBattle.Server.Routing;

/// <summary>
/// Stable hash identity of a registered game or player ("ключ"). The 64-bit FNV-1a hash of the
/// name is computed once, at registration, and never changes afterwards. Text form is
/// "g.&lt;16 hex digits&gt;" for games and "u.&lt;16 hex digits&gt;" for players: a client may send the
/// key instead of the name in <c>game_id</c>/<c>username</c>, and the server then finds the entity
/// by hash directly instead of hashing the name on every request.
/// </summary>
/// <remarks>
/// Names that already look like a key are rejected at registration, so a string is always either
/// a name or a key, never both. A key parsed from the wire carries only the hash (<see cref="Name"/>
/// is empty) until it is matched with a registered entity.
/// </remarks>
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

    /// <summary>'g' for games, 'u' for players.</summary>
    public char Kind { get; }

    /// <summary>Original name; empty for a key that was only parsed from text.</summary>
    public string Name { get; }

    /// <summary>64-bit FNV-1a hash of the name.</summary>
    public ulong Hash { get; }

    /// <summary>Canonical text form, e.g. "g.9e3779b174e2b5ce".</summary>
    public string Text => _text;

    public static EntityKey ForGame(string name) => new(GameKind, name, HashOf(name));

    public static EntityKey ForUser(string name) => new(UserKind, name, HashOf(name));

    /// <summary>64-bit FNV-1a over UTF-16 code units (ordinal, culture-independent).</summary>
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

    /// <summary>
    /// Parses the canonical key text "g.0123456789abcdef" (lowercase hex only). Any other
    /// string is a name, not a key.
    /// </summary>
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

    /// <summary>True when <paramref name="name"/> already has the reserved key form.</summary>
    public static bool IsKeyText(string? name) => TryParse(name, out _);

    private static int HexValue(char ch) => ch switch
    {
        >= '0' and <= '9' => ch - '0',
        >= 'a' and <= 'f' => ch - 'a' + 10,
        _ => -1
    };

    public override string ToString() => _text ?? string.Empty;
}

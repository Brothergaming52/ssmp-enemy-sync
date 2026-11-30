namespace EnemySyncRevamped.Core;

/// <summary>Stable 32-bit FNV-1a hash (identical on every machine and runtime).</summary>
public static class Fnv1a {
    private const uint OffsetBasis = 2166136261;
    private const uint Prime = 16777619;

    public static uint Hash(string? text) {
        uint hash = OffsetBasis;
        if (text == null) return hash;
        foreach (char c in text) {
            hash ^= (byte)(c & 0xFF);
            hash *= Prime;
            hash ^= (byte)(c >> 8);
            hash *= Prime;
        }
        return hash;
    }

    /// <summary>Signed variant used for animation clip names.</summary>
    public static int HashInt(string? text) => unchecked((int)Hash(text));
}

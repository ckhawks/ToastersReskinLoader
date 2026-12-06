namespace ToasterReskinLoader.emotes;

public static class TextHash
{
    const string UPPER_LOOKUP = "-------------------------------- !-#$%&-()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[-]^_`ABCDEFGHIJKLMNOPQRSTUVWXYZ{|}~-";

    // Mirrors UnityEngine.TextCore.Text.TextUtilities.GetHashCodeCaseInSensitive (internal),
    // which the legacy text generator uses to hash <sprite="name"> values.
    public static int CaseInsensitive(string s)
    {
        int hash = 0;
        foreach (char c in s)
        {
            hash = ((hash << 5) + hash) ^ ToUpperFast(c);
        }
        return hash;
    }

    // Mirrors UnityEngine.TextCore.NativeRichTextAssetRegistry.HashName (internal, Unity 6000.6+),
    // which keys s_SpriteAssetCache: FNV-1a over each UTF-16 char's two bytes, a-z uppercased.
    public static uint NativeRichText(string s)
    {
        uint hash = 2166136261u;
        foreach (char ch in s)
        {
            ushort c = ch;
            if (c >= 'a' && c <= 'z')
                c -= 32;
            hash ^= (byte)(c & 0xFF);
            hash *= 16777619u;
            hash ^= (byte)((c >> 8) & 0xFF);
            hash *= 16777619u;
        }
        return hash;
    }

    static char ToUpperFast(char c)
    {
        return c < UPPER_LOOKUP.Length ? UPPER_LOOKUP[c] : c;
    }
}

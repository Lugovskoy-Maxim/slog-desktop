using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace KeyFlow;

internal sealed class ContextModel
{
    private readonly ulong[] keys;
    private readonly ushort[] counts;

    public int Count => keys.Length;

    public ContextModel(string language)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"KeyFlow.Data.{language}.context.gz")
            ?? throw new InvalidDataException($"Локальная языковая модель {language} отсутствует в сборке KeyFlow.");
        using var reader = new BinaryReader(new BufferedStream(new GZipStream(stream, CompressionMode.Decompress), 65536));
        int count = reader.ReadInt32();
        keys = new ulong[count];
        counts = new ushort[count];
        for (int index = 0; index < count; index++)
        {
            keys[index] = reader.ReadUInt64();
            counts[index] = reader.ReadUInt16();
        }
    }

    public int Support(string previous, ReadOnlySpan<char> candidate)
    {
        int index = Array.BinarySearch(keys, PairKey(previous, candidate));
        return index >= 0 ? counts[index] : 0;
    }

    // Must match the training tool's stable UTF-16 hash.
    private static ulong PairKey(string previous, ReadOnlySpan<char> current)
    {
        const ulong prime = 1099511628211UL;
        ulong hash = 14695981039346656037UL;
        foreach (char ch in previous) hash = (hash ^ ch) * prime;
        hash = (hash ^ ' ') * prime;
        foreach (char ch in current) hash = (hash ^ ch) * prime;
        return hash;
    }
}

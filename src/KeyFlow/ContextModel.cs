using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace KeyFlow;

internal sealed class ContextModel
{
    private readonly ulong[] keys;
    private readonly ushort[] counts;
    private readonly int[] boundaries = new int[65537];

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
            boundaries[(int)(keys[index] >> 48) + 1]++;
            counts[index] = reader.ReadUInt16();
        }
        for (int i = 1; i < boundaries.Length; i++) boundaries[i] += boundaries[i - 1];
    }

    public int Support(string previous, ReadOnlySpan<char> candidate)
    {
        return Support(LeftKey(previous), candidate);
    }

    public int Support(ulong leftKey, ReadOnlySpan<char> candidate)
    {
        ulong key = leftKey;
        foreach (char ch in candidate) key = (key ^ ch) * 1099511628211UL;
        int bucket = (int)(key >> 48);
        int start = boundaries[bucket];
        int index = Array.BinarySearch(keys, start, boundaries[bucket + 1] - start, key);
        return index >= 0 ? counts[index] : 0;
    }

    // Must match the training tool's stable UTF-16 hash.
    public static ulong LeftKey(string previous)
    {
        const ulong prime = 1099511628211UL;
        ulong hash = 14695981039346656037UL;
        foreach (char ch in previous) hash = (hash ^ ch) * prime;
        return (hash ^ ' ') * prime;
    }
}

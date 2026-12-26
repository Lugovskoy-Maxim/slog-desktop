using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace KeyFlow;

internal sealed class WordLexicon
{
    private readonly byte[] forms;
    private readonly int[] offsets;
    private readonly Dictionary<uint, (int Start, int End)> ranges = new();
    private readonly Dictionary<string, int> frequencies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> corrections = new(StringComparer.Ordinal);

    private readonly uint[] extra;
    private readonly int root;
    public int ExtraCount { get; }
    public int Count => offsets.Length - 1 + ExtraCount;
    public int CorrectionCount => corrections.Count;

    public WordLexicon(string language)
    {
        using (var reader = new BinaryReader(Open($"{language}.extra.gz")))
        {
            ExtraCount = reader.ReadInt32();
            root = reader.ReadInt32();
            int length = reader.ReadInt32();
            if (length is <= 0 or >= 1 << 24 || (uint)root >= length || ExtraCount <= 0)
                throw new InvalidDataException("Повреждён дополнительный словарь.");
            extra = new uint[length];
            reader.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(extra.AsSpan()));
            if (!BitConverter.IsLittleEndian)
                for (int i = 0; i < length; i++) extra[i] = BinaryPrimitives.ReverseEndianness(extra[i]);
        }
        using (var reader = new BinaryReader(Open($"{language}.words.gz")))
        {
            int count = reader.ReadInt32();
            int length = reader.ReadInt32();
            forms = reader.ReadBytes(length);
            offsets = new int[count + 1];
            int cursor = 0;
            uint previous = 0;
            int start = 0;
            for (int index = 0; index < count; index++)
            {
                offsets[index] = cursor;
                int end = forms.AsSpan(cursor).IndexOf((byte)'\n');
                if (end <= 0) throw new InvalidDataException("Словарь KeyFlow не удалось прочитать.");
                uint prefix = Prefix(forms.AsSpan(cursor, end));
                if (prefix != previous)
                {
                    if (index > 0) ranges.Add(previous, (start, index));
                    previous = prefix;
                    start = index;
                }
                cursor += end + 1;
            }
            if (cursor != length) throw new InvalidDataException("Повреждён индекс словаря KeyFlow.");
            offsets[count] = cursor;
            if (count > 0) ranges.Add(previous, (start, count));
        }

        using (var reader = new StreamReader(Open($"{language}.freq.gz")))
            while (reader.ReadLine() is { } line)
            {
                int divider = line.LastIndexOf(' ');
                if (divider > 0 && int.TryParse(line.AsSpan(divider + 1), out int count))
                    frequencies.TryAdd(line[..divider], count);
            }

        using (var reader = new StreamReader(Open(language == "en" ? "en.typos.gz" : "ru-typos.tsv")))
            while (reader.ReadLine() is { } line)
            {
                int divider = line.IndexOf('\t');
                if (divider > 0 && divider < line.Length - 1) corrections.TryAdd(line[..divider], line[(divider + 1)..]);
            }
    }

    public int Frequency(string normalized) => frequencies.GetValueOrDefault(normalized);
    public int Frequency(ReadOnlySpan<char> normalized) =>
        frequencies.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(normalized, out int count) ? count : 0;
    public string? Correction(string normalized) => corrections.GetValueOrDefault(normalized);

    // Two Cyrillic letters or up to four ASCII characters. Short forms get
    // zero padding so they never read into the next dictionary entry.
    private static uint Prefix(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 4) return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        uint key = 0;
        for (int i = 0; i < bytes.Length; i++) key |= (uint)bytes[i] << (8 * i);
        return key;
    }

    public bool HasForm(string normalized)
    {
        if (normalized.Length is 0 or > 64) return false;
        Span<byte> query = stackalloc byte[Encoding.UTF8.GetMaxByteCount(normalized.Length)];
        int size = Encoding.UTF8.GetBytes(normalized.AsSpan(), query);
        if (!ranges.TryGetValue(Prefix(query[..size]), out var range)) return false;
        int lower = range.Start;
        int upper = range.End - 1;
        while (lower <= upper)
        {
            int index = lower + ((upper - lower) / 2);
            int order = forms.AsSpan(offsets[index], offsets[index + 1] - offsets[index] - 1).SequenceCompareTo(query[..size]);
            if (order == 0) return true;
            if (order < 0) lower = index + 1;
            else upper = index - 1;
        }
        return false;
    }

    // Supplemental words protect an exact spelling. They must not be used as
    // generated corrections or as evidence for automatic layout switching.
    public bool IsProtected(string word)
    {
        if (word.Length is < 5 or > 48) return false;
        Span<byte> bytes = stackalloc byte[Encoding.UTF8.GetMaxByteCount(word.Length)];
        int size = Encoding.UTF8.GetBytes(word, bytes);
        int node = root;
        foreach (byte value in bytes[..size])
        {
            int lo = node + 1, hi = node + (int)(extra[node] >> 1);
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                uint edge = extra[mid];
                uint label = edge >> 24;
                if (label == value) { node = (int)(edge & 0xFFFFFF); break; }
                if (label < value) lo = mid + 1;
                else hi = mid - 1;
            }
            if (lo > hi) return false;
        }
        return (extra[node] & 1) != 0;
    }

    private static Stream Open(string filename)
    {
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"KeyFlow.Data.{filename}")
            ?? throw new InvalidDataException($"Словарь {filename} отсутствует в сборке KeyFlow.");
        return filename.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(stream, CompressionMode.Decompress) : stream;
    }
}

using System;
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
    private readonly Dictionary<string, int> frequencies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> corrections = new(StringComparer.Ordinal);

    public int Count => offsets.Length - 1;
    public int CorrectionCount => corrections.Count;

    public WordLexicon(string language)
    {
        using (var reader = new BinaryReader(Open($"{language}.words.gz")))
        {
            int count = reader.ReadInt32();
            int length = reader.ReadInt32();
            forms = reader.ReadBytes(length);
            offsets = new int[count + 1];
            int cursor = 0;
            for (int index = 0; index < count; index++)
            {
                offsets[index] = cursor;
                int end = forms.AsSpan(cursor).IndexOf((byte)'\n');
                if (end < 0) throw new InvalidDataException("Словарь KeyFlow не удалось прочитать.");
                cursor += end + 1;
            }
            if (cursor != length) throw new InvalidDataException("Повреждён индекс словаря KeyFlow.");
            offsets[count] = cursor;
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
    public string? Correction(string normalized) => corrections.GetValueOrDefault(normalized);

    public bool HasForm(string normalized)
    {
        if (normalized.Length is 0 or > 64) return false;
        Span<byte> query = stackalloc byte[Encoding.UTF8.GetMaxByteCount(normalized.Length)];
        int size = Encoding.UTF8.GetBytes(normalized.AsSpan(), query);
        int lower = 0;
        int upper = Count - 1;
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

    private static Stream Open(string filename)
    {
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"KeyFlow.Data.{filename}")
            ?? throw new InvalidDataException($"Словарь {filename} отсутствует в сборке KeyFlow.");
        return filename.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(stream, CompressionMode.Decompress) : stream;
    }
}

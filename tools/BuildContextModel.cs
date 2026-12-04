#:package SharpZipLib@1.4.2
#:property PublishAot=false

using ICSharpCode.SharpZipLib.BZip2;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: dotnet run tools/BuildContextModel.cs -- <Tatoeba downloads directory> <KeyFlow Data directory>");
    return 1;
}

foreach (var (code, resource, alphabet) in new[]
{
    ("eng", "en", "[A-Za-z]+(?:[-'’][A-Za-z]+)*"),
    ("rus", "ru", "[А-Яа-яЁё]+(?:-[А-Яа-яЁё]+)*")
})
{
    string source = Path.Combine(args[0], $"{code}.tsv.bz2");
    string output = Path.Combine(args[1], $"{resource}.context.gz");
    var tokens = new Regex($"(?:{alphabet})|[^\\s]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    var pairs = new Dictionary<ulong, int>();
    using var reader = new StreamReader(new BZip2InputStream(File.OpenRead(source)));
    int sentenceCount = 0;
    while (reader.ReadLine() is { } line)
    {
        int id = line.IndexOf('\t');
        int language = id < 0 ? -1 : line.IndexOf('\t', id + 1);
        if (language < 0 || !line.AsSpan(id + 1, language - id - 1).SequenceEqual(code)) continue;
        var sentence = line.AsSpan(language + 1);
        string previous = "";
        foreach (var token in tokens.EnumerateMatches(sentence))
        {
            var word = sentence.Slice(token.Index, token.Length);
            if (!char.IsLetter(word[0]) || word.Length > 32)
            {
                previous = "";
                continue;
            }
            string current = word.ToString().ToLowerInvariant().Replace('’', '\'');
            if (previous.Length != 0)
            {
                ulong key = PairKey(previous, current);
                pairs[key] = pairs.GetValueOrDefault(key) + 1;
            }
            previous = current;
        }
        sentenceCount++;
    }

    if (sentenceCount < 100_000) throw new InvalidDataException($"Too few {code} sentences: {sentenceCount}.");
    var included = pairs.Where(pair => pair.Value >= 3).OrderBy(pair => pair.Key).ToArray();
    using (var writer = new BinaryWriter(new GZipStream(File.Create(output), CompressionLevel.SmallestSize), Encoding.UTF8))
    {
        writer.Write(included.Length);
        foreach (var (key, count) in included)
        {
            writer.Write(key);
            writer.Write((ushort)Math.Min(count, ushort.MaxValue));
        }
    }
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{code}: {sentenceCount:N0} sentences, {included.Length:N0} word pairs, {new FileInfo(output).Length:N0} bytes"));
}
return 0;

// Kept in sync with KeyFlow.ContextModel.PairKey, including the separator and UTF-16 hashing.
static ulong PairKey(string previous, string current)
{
    const ulong prime = 1099511628211UL;
    ulong hash = 14695981039346656037UL;
    foreach (char ch in previous) hash = (hash ^ ch) * prime;
    hash = (hash ^ ' ') * prime;
    foreach (char ch in current) hash = (hash ^ ch) * prime;
    return hash;
}

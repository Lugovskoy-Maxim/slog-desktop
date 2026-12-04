using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: dotnet run tools/BuildDictionaries.cs -- <downloads directory> <KeyFlow Data directory>");
    return 1;
}

string input = args[0];
string output = args[1];
var english = new HashSet<string>(StringComparer.Ordinal);
foreach (string file in new[] { "us.txt", "gb.txt" })
    foreach (string line in File.ReadLines(Path.Combine(input, file)))
        Add(english, line, russian: false);
foreach (string term in File.ReadLines(Path.Combine(output, "en-terminology.txt")))
    Add(english, term, russian: false);

var russian = ExpandRussian(Path.Combine(input, "ru.dic"), Path.Combine(input, "ru.aff"));
foreach (string term in File.ReadLines(Path.Combine(output, "ru-terminology.txt")))
    Add(russian, term, russian: true);

WriteWords(english, "en.words.gz");
WriteWords(russian, "ru.words.gz");
WriteFrequencies("en", english, limit: 160_000);
WriteFrequencies("ru", russian, limit: 220_000);

var englishCorrections = new SortedDictionary<string, string>(StringComparer.Ordinal);
foreach (string line in File.ReadLines(Path.Combine(input, "codespell.txt")))
{
    int split = line.IndexOf("->", StringComparison.Ordinal);
    if (split < 3) continue;
    var misspelled = line[..split];
    var corrected = line[(split + 2)..];
    if (misspelled.All(c => c is >= 'a' and <= 'z') && !english.Contains(misspelled) &&
        corrected.All(c => c is >= 'a' and <= 'z') && english.Contains(corrected))
        englishCorrections.TryAdd(misspelled, corrected);
}

using (var writer = new StreamWriter(CompressedOutput("en.typos.gz"), new UTF8Encoding(false)))
    foreach (var (wrong, right) in englishCorrections) writer.Write($"{wrong}\t{right}\n");
Console.WriteLine($"EN curated corrections: {englishCorrections.Count:N0}");
return 0;

HashSet<string> ExpandRussian(string dictionaryFile, string affixFile)
{
    var rules = new Dictionary<char, List<Suffix>>();
    foreach (string line in File.ReadLines(affixFile))
    {
        string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 0) continue;
        if (fields[0] is "PFX" or "FLAG" or "AF" or "NEEDAFFIX" or "FORBIDDENWORD" or "ONLYINCOMPOUND")
            throw new InvalidDataException($"Unsupported Russian affix directive: {fields[0]}.");
        if (fields[0] != "SFX" || fields.Length == 4) continue;
        if (fields.Length != 5 || fields[1].Length != 1 || fields[3].Contains('/'))
            throw new InvalidDataException($"Unexpected Russian suffix rule: {line}.");
        char flag = fields[1][0];
        if (!rules.TryGetValue(flag, out var group)) rules[flag] = group = [];
        group.Add(new Suffix(fields[2] == "0" ? "" : fields[2], fields[3] == "0" ? "" : fields[3],
            new Regex(fields[4] + "\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant)));
    }

    var words = new HashSet<string>(StringComparer.Ordinal);
    foreach (string line in File.ReadLines(dictionaryFile).Skip(1))
    {
        string entry = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        int slash = entry.IndexOf('/');
        string stem = slash >= 0 ? entry[..slash] : entry;
        if (!IsWord(stem, russian: true)) continue;
        string lower = Normalize(stem);
        words.Add(lower);
        if (slash < 0) continue;
        foreach (char flag in entry.AsSpan(slash + 1))
        {
            if (!rules.TryGetValue(flag, out var group))
                throw new InvalidDataException($"Undefined Russian suffix flag: {flag}.");
            foreach (var rule in group)
                if (lower.EndsWith(rule.Remove, StringComparison.Ordinal) && rule.Condition.IsMatch(lower))
                    Add(words, lower[..^rule.Remove.Length] + rule.Add, russian: true);
        }
    }
    return words;
}

void WriteWords(HashSet<string> set, string name)
{
    using var writer = new BinaryWriter(CompressedOutput(name), Encoding.UTF8);
    writer.Write(set.Count);
    writer.Write(set.Sum(word => Encoding.UTF8.GetByteCount(word) + 1));
    foreach (string word in set.Order(StringComparer.Ordinal))
    {
        writer.Write(Encoding.UTF8.GetBytes(word));
        writer.Write((byte)'\n');
    }
    Console.WriteLine($"{name}: {set.Count:N0} forms");
}

void WriteFrequencies(string language, HashSet<string> forms, int limit)
{
    using var writer = new StreamWriter(CompressedOutput($"{language}.freq.gz"), new UTF8Encoding(false));
    int written = 0;
    foreach (string line in File.ReadLines(Path.Combine(input, $"freq-{language}.txt")))
    {
        int space = line.LastIndexOf(' ');
        if (space < 1 || !int.TryParse(line.AsSpan(space + 1), out int frequency)) continue;
        if (frequency < 8) break;
        string word = Normalize(line[..space]);
        if (!IsWord(word, russian: language == "ru") || (frequency < 30 && !forms.Contains(word))) continue;
        writer.Write($"{word} {frequency}\n");
        if (++written == limit) break;
    }
    Console.WriteLine($"{language}.freq.gz: {written:N0} frequencies");
}

Stream CompressedOutput(string name) =>
    new GZipStream(File.Create(Path.Combine(output, name)), CompressionLevel.SmallestSize);

static void Add(HashSet<string> words, string word, bool russian)
{
    if (IsWord(word, russian)) words.Add(Normalize(word));
}

static string Normalize(string word) => word.ToLowerInvariant().Replace('’', '\'');

static bool IsWord(string word, bool russian)
{
    if (word.Length is < 1 or > 64 || !char.IsLetter(word[0]) ||
        !(char.IsLetter(word[^1]) || word[^1] is '\'' or '’')) return false;
    if (word.Length > 1 && !word.Any(char.IsLower)) return false;
    return Normalize(word).All(ch => russian
        ? ch is >= 'а' and <= 'я' or 'ё' or '-'
        : ch is >= 'a' and <= 'z' or '-' or '\'');
}

sealed record Suffix(string Remove, string Add, Regex Condition);

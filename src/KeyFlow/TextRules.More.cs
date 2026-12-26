using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace KeyFlow;

internal sealed class LayoutRun
{
    private readonly List<string> words = new();
    private readonly StringBuilder text = new();
    public int Count => words.Count;
    public string Text => text.ToString();
    public string Joined => string.Join(' ', words);

    public void Clear()
    {
        words.Clear();
        text.Clear();
    }

    public void Add(string word)
    {
        if (word.Length == 0) return;
        if (words.Count == 12)
        {
            int end = text.ToString().IndexOf(' ');
            if (end >= 0) text.Remove(0, end + 1);
            words.RemoveAt(0);
        }
        if (text.Length > 0 && text[^1] != ' ') text.Append(' ');
        text.Append(word);
        text.Append(' ');
        words.Add(word);
    }

    public void AddSpace()
    {
        if (text.Length > 0) text.Append(' ');
    }

    public string With(string current) => text.Length == 0 ? current : text[^1] == ' ' ? Text + current : Text + " " + current;

    public static bool TryPlanHotkey(string tracked, string token, out string removing, out string insertion)
    {
        removing = tracked + token;
        insertion = "";
        string core = removing.TrimEnd(' ');
        if (core.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2) return false;
        Alphabet alphabet = TextRules.DominantAlphabet(core);
        string converted = TextRules.Convert(core, alphabet);
        if (converted == core) return false;
        insertion = converted + removing[core.Length..];
        return true;
    }
}

internal sealed partial class TextRules
{
    private static readonly HashSet<string> NominativePronouns = new(StringComparer.Ordinal)
    {
        "я", "ты", "он", "она", "оно", "мы", "вы", "они"
    };

    private static readonly HashSet<string> FunctionWords = new(StringComparer.Ordinal)
    {
        "и", "а", "но", "или", "ли", "же", "бы", "не", "ни", "что", "как", "то", "это",
        "в", "во", "на", "с", "со", "к", "ко", "о", "об", "у", "за", "по", "из", "от", "до",
        "для", "при", "без", "над", "под", "про"
    };

    private readonly HashSet<string> names = LoadNames();
    private bool quoteOpen;

    public int NameCount => names.Count;
    public bool IsName(string word) => names.Contains(Normalize(word));
    public void ResetQuotes() => quoteOpen = false;

    public static bool SwallowExtraSpace(bool enabled, bool previousEndedWithSpace) =>
        enabled && previousEndedWithSpace;

    public static string ApplyTypography(string text)
    {
        if (text.Length == 0 || text.IndexOfAny(['"', '-']) < 0) return text;
        if (text == "-") return "—";
        var builder = new StringBuilder(text.Length);
        bool open = true;
        for (int index = 0; index < text.Length; index++)
        {
            char ch = text[index];
            if (ch == '"')
            {
                builder.Append(open ? '«' : '»');
                open = !open;
                continue;
            }
            if (ch == '-' && index + 1 < text.Length && text[index + 1] == '-')
            {
                builder.Append('—');
                index++;
                continue;
            }
            builder.Append(ch);
        }
        return builder.Replace(" - ", " — ").ToString();
    }

    public string? TypographyToken(string token)
    {
        if (token == "\"")
        {
            string mark = quoteOpen ? "»" : "«";
            quoteOpen = !quoteOpen;
            return mark;
        }
        string typed = ApplyTypography(token);
        return typed == token ? null : typed;
    }

    public static string PreviewReplacements(string text)
    {
        var lines = new List<string>();
        foreach (string line in Lines(text))
        {
            if (lines.Count == 8)
            {
                lines.Add("Показаны первые 8 правил. При сохранении проверим все строки.");
                break;
            }
            string preview = TryReadRule(line, out string trigger, out string value)
                ? trigger + " → " + value
                : "Проверьте строку: " + line;
            lines.Add(preview.Length <= 100 ? preview : preview[..(char.IsHighSurrogate(preview[99]) ? 99 : 100)] + "…");
        }
        return lines.Count == 0 ? "Нет правил." : string.Join('\n', lines);
    }

    public string? ConvertPhrase(string phrase, Alphabet source, Preferences preferences)
    {
        if (!preferences.AutoLayout || !preferences.PhraseLayout || source == Alphabet.Other) return null;
        string[] parts = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        Alphabet target = source == Alphabet.English ? Alphabet.Russian : Alphabet.English;
        WordLexicon sourceWords = Words(source);
        WordLexicon targetWords = Words(target);
        var output = new string[parts.Length];
        int recognized = 0;
        for (int index = 0; index < parts.Length; index++)
        {
            string token = parts[index];
            string stem = token.TrimEnd('.', ',', '!', '?', ';', ':');
            if (stem.Length == 0 || GetAlphabet(stem) != source) return null;
            string key = Normalize(stem);
            if (personal.Contains(key) || names.Contains(key) || IsVerified(sourceWords, key, source) || sourceWords.IsProtected(key) ||
                sourceWords.Frequency(key) >= 30)
                return null;
            string converted = Convert(stem, source);
            string convertedKey = Normalize(converted);
            if (GetAlphabet(converted) != target) return null;
            bool known = personal.Contains(convertedKey) || names.Contains(convertedKey) ||
                ShouldSwitch(convertedKey, target, targetWords, 0);
            if (known) recognized++;
            output[index] = converted + token[stem.Length..];
        }
        if (recognized == 0 || recognized * 2 < parts.Length) return null;
        return string.Join(' ', output);
    }

    /// <summary>
    /// A real dictionary word can still be the wrong word. «тут нежен поиск» becomes
    /// «тут нужен поиск» when the neighbours make the common edit far more likely.
    /// </summary>
    public string? CorrectInPhrase(string left, string word, string right, Alphabet source, Preferences preferences)
    {
        if (!preferences.AutoTypos || !preferences.ContextualTypos || source == Alphabet.Other) return null;
        if (GetAlphabet(word) != source || GetAlphabet(left) != source) return null;
        string normalized = Normalize(word);
        if (personal.Contains(normalized) || names.Contains(normalized)) return null;
        WordLexicon lexicon = Words(source);
        if (!IsVerified(lexicon, normalized, source)) return null;
        return RealWordReplacement(word, normalized, source, lexicon, Normalize(left), Normalize(right));
    }

    public (string First, string Second)? LowConfidenceChoice(string token, Alphabet source, Preferences preferences, string previousWord = "")
    {
        if (!preferences.OfferChoices || !preferences.AutoTypos || token.Length is < 5 or > 32 || source == Alphabet.Other)
            return null;
        if (token.Any(char.IsDigit) || GetAlphabet(token) != source) return null;
        string normalized = Normalize(token);
        if (personal.Contains(normalized) || names.Contains(normalized)) return null;
        WordLexicon lexicon = Words(source);
        if (IsVerified(lexicon, normalized, source) || lexicon.IsProtected(normalized) || lexicon.Correction(normalized) is not null) return null;
        (string? first, string? second) = CloseEdits(normalized, source, lexicon);
        if (first is null || second is null) return null;
        return (MatchCase(token, first), MatchCase(token, second));
    }

    private string? RealWordReplacement(string word, string normalized, Alphabet source, WordLexicon lexicon,
        string left, string following)
    {
        if (left.Length == 0 || word.Length is < 4 or > 24 || word.Any(ch => !char.IsLetter(ch))) return null;
        bool ordinary = word.All(char.IsLower) || (char.IsUpper(word[0]) && word.Skip(1).All(char.IsLower));
        if (!ordinary) return null;
        ContextModel model = source == Alphabet.English ? enContext : ruContext;
        int ownFrequency = lexicon.Frequency(normalized);
        if (ownFrequency is <= 0 or >= 2000) return null;
        int minimumFrequency = Math.Max(1000, 20 * ownFrequency);
        int ownSupport = model.Support(left, normalized);
        bool contentRight = following.Length >= 3 && GetAlphabet(following) == source && !FunctionWords.Contains(following);
        int ownRight = contentRight ? model.Support(normalized, following) : 0;
        string? best = null;
        int bestSupport = -1;
        int bestFrequency = 0;
        int runnerUp = 0;
        // A substitution changes one position, a nontrivial swap changes two.
        // Each candidate occurs once, so no deduplication set is needed.
        VisitEdits(normalized, source, Consider, sameLengthOnly: true);
        if (best is null || (runnerUp > 0 && bestSupport < 4L * runnerUp)) return null;
        return MatchCase(word, best);

        void Consider(ReadOnlySpan<char> value, int weight)
        {
            int frequency = lexicon.Frequency(value);
            if (frequency < minimumFrequency) return;
            string candidate = value.ToString();
            if (personal.Contains(candidate) || (!IsVerified(lexicon, candidate, source) && !names.Contains(candidate))) return;
            int support = model.Support(left, candidate);
            int rightSupport = contentRight ? model.Support(candidate, following) : 0;
            if (!AcceptRealWord(left, support, ownSupport, rightSupport, ownRight, contentRight))
                return;
            if (support > bestSupport || (support == bestSupport && frequency > bestFrequency))
            {
                runnerUp = best is null ? 0 : bestSupport;
                best = candidate;
                bestSupport = support;
                bestFrequency = frequency;
            }
            else if (support > runnerUp)
                runnerUp = support;
        }
    }

    private static bool AcceptRealWord(string left, int support, int ownSupport, int rightSupport, int ownRight, bool contentRight)
    {
        if (ownRight > rightSupport && ownRight >= 4) return false;
        bool pronoun = NominativePronouns.Contains(left);
        bool supported = ownSupport == 0 || support >= 4 * ownSupport;
        if (!supported) return false;
        if (!pronoun && support >= 8) return true;
        if (!pronoun && support >= 4 && ownSupport == 0 && contentRight) return true;
        return pronoun && support >= 8 && contentRight && rightSupport >= 8 && ownRight == 0;
    }

    private string? FixCapsLock(string word, string normalized, WordLexicon lexicon, Alphabet source)
    {
        if (word.Length < 3 || word.Any(ch => !char.IsLetter(ch))) return null;
        if (personal.Contains(normalized) || names.Contains(normalized)) return null;
        if (!IsVerified(lexicon, normalized, source)) return null;
        bool inverted = char.IsLower(word[0]) && word.Skip(1).All(char.IsUpper);
        if (inverted) return char.ToUpperInvariant(normalized[0]) + normalized[1..];
        if (word.Length >= 5 && word.All(char.IsUpper) && lexicon.Frequency(normalized) >= 100)
            return normalized;
        return null;
    }

    private (string? First, string? Second) CloseEdits(string word, Alphabet language, WordLexicon lexicon)
    {
        var candidates = new Dictionary<string, long>(StringComparer.Ordinal);
        VisitEdits(word, language, Consider);
        var best = candidates.OrderByDescending(pair => pair.Value).Take(2).ToArray();
        if (best.Length < 2 || best[0].Value <= 0 || best[1].Value <= 0) return (null, null);
        if (best[0].Value / 8 >= best[1].Value) return (null, null);
        if (best[0].Value < 2 * best[1].Value) return (null, null);
        return (best[0].Key, best[1].Key);

        void Consider(ReadOnlySpan<char> value, int weight)
        {
            // Choices are ranked solely by positive frequency scores.
            int count = lexicon.Frequency(value);
            if (count < 450) return;
            string candidate = value.ToString();
            if (personal.Contains(candidate) || names.Contains(candidate) || !IsVerified(lexicon, candidate, language)) return;
            long score = (long)weight * count;
            candidates[candidate] = Math.Max(candidates.GetValueOrDefault(candidate), score);
        }
    }

    private static HashSet<string> LoadNames()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFlow.Data.names.txt")
            ?? throw new InvalidDataException("Список имён отсутствует в сборке KeyFlow.");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            foreach (string name in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                string key = name.ToLowerInvariant().Replace('ё', 'е');
                if (key.Length is >= 2 and <= 40) set.Add(key);
                if (name.Contains('ё') || name.Contains('Ё'))
                {
                    string withYo = name.ToLowerInvariant();
                    if (withYo.Length is >= 2 and <= 40) set.Add(withYo);
                }
            }
        }
        return set;
    }
}

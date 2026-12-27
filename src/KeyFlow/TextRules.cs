using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace KeyFlow;

internal enum Alphabet { Other, English, Russian }

internal sealed partial class TextRules
{
    private const string English = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./";
    private const string Russian = "ёйцукенгшщзхъфывапролджэячсмитьбю.";
    private const string EnglishShift = "~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>?";
    private const string RussianShift = "ЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,";
    private readonly WordLexicon en = new("en");
    private readonly WordLexicon ru = new("ru");
    private readonly ContextModel enContext = new("en");
    private readonly ContextModel ruContext = new("ru");
    private readonly HashSet<string> personal = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> expansions = new(StringComparer.Ordinal);
    private string? configuredWords;
    private string? configuredReplacements;

    public int EnglishCount => en.Count;
    public int RussianCount => ru.Count;
    public int EnglishCorrectionCount => en.CorrectionCount;
    public int RussianCorrectionCount => ru.CorrectionCount;
    public int ContextPairCount => enContext.Count + ruContext.Count;
    public int PersonalCount => personal.Count;

    public void Configure(Preferences preferences)
    {
        if (configuredWords != preferences.Words)
        {
            personal.Clear();
            ReadOnlySpan<char> words = preferences.Words;
            foreach (Range range in words.SplitAny(ReadOnlySpan<char>.Empty))
            {
                if (words[range].Length is 0 or > 60) continue;
                string word = words[range].ToString();
                if (GetAlphabet(word) != Alphabet.Other) personal.Add(Normalize(word));
            }
            configuredWords = preferences.Words;
        }
        if (configuredReplacements == preferences.Replacements) return;
        expansions.Clear();
        foreach (var line in Lines(preferences.Replacements))
            if (TryReadRule(line, out string trigger, out string value))
                expansions[trigger] = value;
        configuredReplacements = preferences.Replacements;
    }

    public static IEnumerable<string> Lines(string text)
    {
        using var reader = new System.IO.StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length > 0) yield return line;
        }
    }

    public static (int Number, int Start, int Length)? FirstInvalidRule(string text)
    {
        using var reader = new System.IO.StringReader(text);
        int number = 0;
        int start = 0;
        while (reader.ReadLine() is { } raw)
        {
            number++;
            string line = raw.Trim();
            if (line.Length > 0 && !TryReadRule(line, out _, out _)) return (number, start, raw.Length);
            start += raw.Length;
            if (start < text.Length && text[start] == '\r') start++;
            if (start < text.Length && text[start] == '\n') start++;
        }
        return null;
    }

    public static bool TryReadRule(string line, out string trigger, out string value)
    {
        int divider = line.IndexOf(" = ", StringComparison.Ordinal);
        divider = divider >= 0 ? divider + 1 : line.IndexOf('=');
        trigger = divider >= 0 ? line[..divider].Trim() : "";
        value = divider >= 0 ? line[(divider + 1)..].Trim() : "";
        return trigger.Length is > 0 and <= 64 && !trigger.Any(char.IsWhiteSpace) &&
            value.Length is > 0 and <= 512;
    }

    public string? CorrectPrecedingLetter(string letter, string following, Preferences preferences)
    {
        if (!preferences.AutoLayout || letter.Length != 1 || personal.Contains(Normalize(letter))) return null;
        string next = following.TrimEnd('.', ',', '!', '?', ';', ':');
        var source = GetAlphabet(letter);
        var target = GetAlphabet(next);
        if (source == Alphabet.Other || target == Alphabet.Other || source == target || next.Length < 2) return null;

        string candidate = Convert(letter, source);
        string key = Normalize(candidate);
        string shortWords = target == Alphabet.Russian ? "авикосуя" : "ai";
        if (key.Length != 1 || !shortWords.Contains(key[0])) return null;
        var model = target == Alphabet.Russian ? ruContext : enContext;
        if (model.Support(key, Normalize(next)) < 8) return null;
        return target == Alphabet.English && key == "i" ? "I" : candidate;
    }

    // Pasting a sentence skips the space event after its second word.
    public (int Start, string Letter)? LeadingLayoutFix(string text, int end, Preferences preferences)
    {
        if (!preferences.AutoLayout || end < 5 || end > text.Length) return null;
        var sentence = text.AsSpan(0, end).TrimEnd(" .!?…");
        int start = sentence.Length;
        while (start > 0 && sentence.Length - start < 384 && !".!?…\r\n".Contains(text[start - 1])) start--;
        if (sentence.Length - start >= 384) return null;
        while (start < sentence.Length && " \t«“".Contains(text[start])) start++;
        if (start + 2 >= sentence.Length || text[start + 1] != ' ') return null;
        var tail = sentence[(start + 2)..].TrimStart(' ');
        int split = tail.IndexOf(' ');
        if (split is < 2 or > 32) return null;
        string second = tail[..split].ToString();
        if (CorrectPrecedingLetter(text[start].ToString(), second, preferences) is not { } letter) return null;
        var rest = tail[split..].TrimStart(' ');
        int length = rest.IndexOfAny(" ,;:");
        if (length < 0) length = rest.Length;
        if (length is < 2 or > 32) return null;
        string third = rest[..length].ToString();
        var target = GetAlphabet(second);
        if (target == Alphabet.Other || target != GetAlphabet(third)) return null;
        var model = target == Alphabet.Russian ? ruContext : enContext;
        return model.Support(Normalize(second), Normalize(third)) >= 3 ? (start, letter) : null;
    }

    public (string Text, Alphabet Layout)? Correct(string token, Alphabet source, Preferences preferences, string previousWord = "")
    {
        if (preferences.Expand && expansions.TryGetValue(token, out string? expansion))
            return (expansion, Alphabet.Other);
        if (preferences.RussianTypography && TypographyToken(token) is { } pretty)
            return (pretty, Alphabet.Other);

        if (token.Length < 2 || token.Any(char.IsDigit) || source == Alphabet.Other) return null;
        string context = preferences.ContextualTypos && GetAlphabet(previousWord) == source ? ContextWord(previousWord) : "";
        string word = token;
        string suffix = "";
        var target = source == Alphabet.Russian ? Alphabet.English : Alphabet.Russian;
        var originalWords = Words(source);
        var targetWords = Words(target);
        while (word.Length >= 2)
        {
            string normalized = Normalize(word);
            if (personal.Contains(normalized) || names.Contains(normalized)) return null;
            bool sameAlphabet = GetAlphabet(word) == source;
            bool verified = sameAlphabet && IsVerified(originalWords, normalized, source);
            int frequency = sameAlphabet ? originalWords.Frequency(normalized) : 0;
            if (sameAlphabet && preferences.FixShift && word.Length >= 4 &&
                char.IsUpper(word[0]) && char.IsUpper(word[1]) && word.Skip(2).All(char.IsLower) &&
                (verified || frequency >= 30))
                return (word[0] + word[1..].ToLowerInvariant() + suffix, Alphabet.Other);

            if (verified && preferences.FixCapsLock &&
                FixCapsLock(word, normalized, originalWords) is { } capped)
                return (capped + suffix, Alphabet.Other);

            if (verified)
            {
                if (preferences.AutoTypos &&
                    RealWordReplacement(word, normalized, source, originalWords, context, following: "") is { } meant)
                    return (meant + suffix, Alphabet.Other);
                return null;
            }

            bool canFixTypo = preferences.AutoTypos && sameAlphabet && word.Length is >= 3 and <= 48 &&
                (word.All(char.IsLower) || (char.IsUpper(word[0]) && word.Skip(1).All(char.IsLower)));
            if (canFixTypo && originalWords.Correction(normalized) is { } direct)
                return (MatchCase(word, direct) + suffix, Alphabet.Other);
            if (sameAlphabet && originalWords.IsProtected(normalized)) return null;

            if (preferences.AutoLayout)
            {
                string candidate = Convert(word, source);
                if (candidate != word && GetAlphabet(candidate) == target &&
                    !KnownBeforePunctuation(word, originalWords, source))
                {
                    string normalizedCandidate = Normalize(candidate);
                    if (personal.Contains(normalizedCandidate) || names.Contains(normalizedCandidate) ||
                        ShouldSwitch(normalizedCandidate, target, targetWords, frequency))
                        return (candidate + suffix, target);
                }
            }

            if (canFixTypo && frequency < 30 && word.Length <= 32 &&
                (word.Length >= 5 || (word.Length == 4 && context.Length != 0)) &&
                Suggest(normalized, source, originalWords, context) is { } suggestion)
                return (MatchCase(word, suggestion) + suffix, Alphabet.Other);

            if (!".,!?;:".Contains(word[^1])) break;
            suffix = word[^1] + suffix;
            word = word[..^1];
        }
        return null;
    }

    public static Alphabet GetAlphabet(string text)
    {
        bool enLetter = false, ruLetter = false;
        foreach (char original in text)
        {
            char ch = char.ToLowerInvariant(original);
            if (ch is >= 'a' and <= 'z') enLetter = true;
            else if (ch is >= 'а' and <= 'я' or 'ё') ruLetter = true;
            else if (ch is not ('-' or '\'' or '’')) return Alphabet.Other;
        }
        return (enLetter, ruLetter) switch
        {
            (true, false) => Alphabet.English,
            (false, true) => Alphabet.Russian,
            _ => Alphabet.Other
        };
    }

    public static Alphabet DominantAlphabet(string text)
    {
        int enLetters = 0, ruLetters = 0;
        foreach (char ch in text)
        {
            switch (GetAlphabet(ch.ToString()))
            {
                case Alphabet.English: enLetters++; break;
                case Alphabet.Russian: ruLetters++; break;
            }
        }
        return enLetters == ruLetters ? Alphabet.Other :
            enLetters > ruLetters ? Alphabet.English : Alphabet.Russian;
    }

    public static string Convert(string text, Alphabet source)
    {
        if (source == Alphabet.Other) return text;
        bool isEnglish = source == Alphabet.English;
        string from = isEnglish ? English : Russian;
        string to = isEnglish ? Russian : English;
        string fromShift = isEnglish ? EnglishShift : RussianShift;
        string toShift = isEnglish ? RussianShift : EnglishShift;
        var result = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            int index = from.IndexOf(ch);
            if (index >= 0)
            {
                result.Append(to[index]);
                continue;
            }
            index = fromShift.IndexOf(ch);
            result.Append(index >= 0 ? toShift[index] : ch);
        }
        return result.ToString();
    }

    public static string ToggleCase(string text) =>
        text.Any(char.IsLower) ? text.ToUpperInvariant() : text.ToLowerInvariant();

    private WordLexicon Words(Alphabet language) => language == Alphabet.English ? en : ru;

    private static string Normalize(string word) => word.ToLowerInvariant().Replace('’', '\'');

    public static string ContextWord(string text)
    {
        int space = text.LastIndexOf(' ');
        string word = space >= 0 ? text[(space + 1)..] : text;
        return word.Length <= 32 && GetAlphabet(word) != Alphabet.Other ? Normalize(word) : "";
    }

    private static string MatchCase(string original, string replacement) =>
        char.IsUpper(original[0]) ? char.ToUpperInvariant(replacement[0]) + replacement[1..] : replacement;

    private static bool IsVerified(WordLexicon words, string normalized, Alphabet alphabet) =>
        words.HasForm(normalized) || (alphabet == Alphabet.Russian && normalized.Contains('ё') &&
            words.HasForm(normalized.Replace('ё', 'е')));

    private bool KnownBeforePunctuation(string word, WordLexicon words, Alphabet source)
    {
        string stem = word.TrimEnd('.', ',', '!', '?', ';', ':');
        if (stem.Length == word.Length || GetAlphabet(stem) != source) return false;
        string key = Normalize(stem);
        return personal.Contains(key) || IsVerified(words, key, source) || words.IsProtected(key) || words.Frequency(key) >= 30;
    }

    private static bool ShouldSwitch(string candidate, Alphabet target, WordLexicon words, int sourceFrequency)
    {
        int frequency = words.Frequency(candidate);
        bool verified = IsVerified(words, candidate, target);
        // Occurrence counts admit current jargon but a noisy corpus match must not displace a known word.
        if (sourceFrequency >= 30)
            return verified && frequency >= 1000 && frequency >= 60L * sourceFrequency;
        return frequency >= (candidate.Length <= 3 ? 100 : 30) ||
            (verified && (frequency >= 8 || candidate.Length >= 5));
    }

    private static void VisitEdits(string word, Alphabet language, Action<ReadOnlySpan<char>, int> visit,
        bool sameLengthOnly = false)
    {
        string letters = language == Alphabet.English ? "abcdefghijklmnopqrstuvwxyz" : "абвгдеёжзийклмнопрстуфхцчшщъыьэюя";
        // All callers limit the input to 32 characters. The visitor must consume the span immediately.
        Span<char> buffer = stackalloc char[word.Length + 1];
        for (int i = 0; i <= word.Length; i++)
        {
            word.AsSpan(0, i).CopyTo(buffer);
            if (!sameLengthOnly)
            {
                word.AsSpan(i).CopyTo(buffer[(i + 1)..]);
                foreach (char ch in letters)
                {
                    // Insertions inside a run of equal letters produce the same
                    // spelling. Keep the leftmost edit, likewise for deletions.
                    if (i > 0 && ch == word[i - 1]) continue;
                    buffer[i] = ch;
                    visit(buffer, 2);
                }
                if (i == word.Length) break;
                word.AsSpan(i + 1).CopyTo(buffer[i..]);
                if (i == 0 || word[i] != word[i - 1]) visit(buffer[..(word.Length - 1)], 2);
            }
            else if (i == word.Length) break;
            word.AsSpan(i + 1).CopyTo(buffer[(i + 1)..]);
            foreach (char ch in letters)
            {
                if (ch == word[i]) continue;
                buffer[i] = ch;
                visit(buffer[..word.Length], 1);
            }
            if (i + 1 < word.Length && word[i] != word[i + 1])
            {
                buffer[i] = word[i + 1];
                buffer[i + 1] = word[i];
                visit(buffer[..word.Length], 3);
            }
        }
    }

    private string? Suggest(string word, Alphabet language, WordLexicon words, string previous)
    {
        var model = language == Alphabet.English ? enContext : ruContext;
        ulong leftKey = ContextModel.LeftKey(previous);
        string? best = null, contextual = null;
        long top = 0, second = 0;
        int supportTop = 0, supportSecond = 0;
        VisitEdits(word, language, AddCandidate);
        if (top != long.MaxValue && supportTop >= 8 && supportTop >= 4L * supportSecond) return contextual;
        return word.Length >= 5 && top / 8 >= second ? best : null;

        void Rank(string candidate, long score, int support)
        {
            if (score > top) { second = top; top = score; best = candidate; }
            else second = Math.Max(second, score);
            if (support > supportTop)
            {
                supportSecond = supportTop;
                supportTop = support;
                contextual = candidate;
            }
            else supportSecond = Math.Max(supportSecond, support);
        }

        void AddCandidate(ReadOnlySpan<char> value, int weight)
        {
            if (personal.Count != 0 && personal.GetAlternateLookup<ReadOnlySpan<char>>().Contains(value))
            {
                Rank(value.ToString(), long.MaxValue, 0);
                return;
            }
            int count = words.Frequency(value);
            int support = previous.Length != 0 ? model.Support(leftKey, value) : 0;
            if (count < 450 && support < 3) return;
            string candidate = value.ToString();
            if (!IsVerified(words, candidate, language)) return;
            long score = count >= 450 ? (long)weight * count : 0;
            Rank(candidate, score, support);
        }
    }
}

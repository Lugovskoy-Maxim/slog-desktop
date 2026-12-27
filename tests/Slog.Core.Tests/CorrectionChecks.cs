using System.Diagnostics;
using KeyFlow;

internal static class CorrectionChecks
{
    internal static void Run(List<string> failures)
    {
        CheckIndex("en", failures);
        CheckIndex("ru", failures);
        var clock = Stopwatch.StartNew();
        var rules = new TextRules();
        var layout = new Preferences();
        foreach (var (sentence, expected) in new (string, string?)[]
        {
            ("z не понимаю", "я не понимаю"), ("Z не понимаю!", "Я не понимаю!"),
            ("Да. z  не понимаю почему", "Да. я  не понимаю почему"),
            ("ось z не меняется", null), ("z axis value", null), ("z не. понимаю", null),
            ("z не hello", null), ("z не понимаю. Новая фраза", null)
        })
        {
            var fix = rules.LeadingLayoutFix(sentence, sentence.Length, layout);
            string? actual = fix is { } f ? sentence[..f.Start] + f.Letter + sentence[(f.Start + 1)..] : null;
            if (actual != expected) failures.Add($"sentence layout: {sentence} -> {actual}");
        }
        const string mixed = "z не понимаю";
        rules.Configure(layout with { Words = "Z" });
        if (rules.LeadingLayoutFix(mixed, mixed.Length, layout) != null) failures.Add("protected sentence initial");
        rules.Configure(layout);
        if (rules.LeadingLayoutFix(mixed, mixed.Length, layout with { AutoLayout = false }) != null)
            failures.Add("layout disabled for sentence");
        Console.WriteLine($"Dictionary load: {clock.Elapsed.TotalMilliseconds:F1} ms");
        const string draft = "Слог  hello\r\ncan't";
        string library = string.Join("\r\n", Enumerable.Range(0, 10000).Select(i => $"k{i} = value{i}"));
        if (TextRules.PreviewReplacements(library).Split('\n').Length != 9 ||
            TextRules.FirstInvalidRule(library) != null ||
            TextRules.FirstInvalidRule(library + "\r\n\n bad key = x") != (10002, library.Length + 3, 12))
            failures.Add("rule preview limit or late error location");
        var import = SettingsImport.MergeWords(draft, "HELLO\tслог can’t\nПример пример 123 aя");
        if (import != new SettingsImport.WordImport(draft + Environment.NewLine + "Пример", 1, 4, 2))
            failures.Add("dictionary import counts or draft preservation");
        if (SettingsImport.MergeWords(import.Text, import.Text).Added != 0)
            failures.Add("dictionary reimport duplicates");
        var saved = SettingsImport.MergeWords("", "Can’t can't Слог\tслог");
        if (saved != new SettingsImport.WordImport("Can’t" + Environment.NewLine + "Слог", 2, 2, 0))
            failures.Add("dictionary save must preserve first spelling");
        var large = new Preferences
        {
            Words = string.Join('\n', Enumerable.Range(0, 10000).Select(i =>
                $"custom{(char)('a' + i / 676)}{(char)('a' + i / 26 % 26)}{(char)('a' + i % 26)}")) +
                "\r\nСлог\tслог\u00a0пример",
            Replacements = "test = first"
        };
        var folder = Directory.CreateTempSubdirectory("slog-test-");
        try
        {
            var store = new SettingsStore(folder.FullName);
            store.Save(large with { Replacements = library });
            var loaded = store.Load();
            if (loaded.Words != large.Words || loaded.Replacements != library || store.Warning != null)
                failures.Add("large settings round trip");
            store.Save(large);
            if (store.Load().Replacements != large.Replacements || store.Warning != null)
                failures.Add("replacing large settings file");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
        rules.Configure(large);
        if (rules.PersonalCount != 10002) failures.Add("large dictionary whitespace or duplicates");
        long before = GC.GetAllocatedBytesForCurrentThread();
        rules.Configure(large);
        if (GC.GetAllocatedBytesForCurrentThread() != before) failures.Add("unchanged settings allocated");
        large.Replacements = "test = second";
        rules.Configure(large);
        if (rules.PersonalCount != 10002 || rules.Correct("test", Alphabet.English, large)?.Text != "second")
            failures.Add("independent replacement refresh");
        large.Words = "";
        rules.Configure(large);
        if (rules.PersonalCount != 0) failures.Add("stale personal words");
        var settings = new Preferences { AutoLayout = false, Words = "редкотестарь" };
        rules.Configure(settings);
        foreach (var (word, expected) in new (string, string?)[]
        {
            ("Приложние", "Приложение"), ("расклдака", "раскладка"),
            ("Атвозамена", "Автозамена"),
            ("редкотстарь", "редкотестарь"), ("редкотесттарь", "редкотестарь"),
            ("редкотестирь", "редкотестарь"), ("редкотестраь", "редкотестарь"),
            ("редкотестарь", null), ("клавиатура", null)
        })
        {
            string? actual = rules.Correct(word, Alphabet.Russian, settings)?.Text;
            if (actual != expected) failures.Add($"{word}: expected {expected}, got {actual}");
        }
        foreach (var (left, expected) in new[] { ("black", "tea"), ("football", "team") })
            if (rules.Correct("teaa", Alphabet.English, settings, left)?.Text != expected)
                failures.Add($"context: {left} teaa");
        if (rules.LowConfidenceChoice("Shert", Alphabet.English, settings) != ("Short", "Shirt"))
            failures.Add("ranked choices with capitalization");
        if (rules.LowConfidenceChoice("shert", Alphabet.English, settings with { OfferChoices = false }) != null)
            failures.Add("choices disabled");
        if (rules.Correct("shert", Alphabet.English, settings) != null)
            failures.Add("ambiguous edit must not auto-replace");

        // Warm up both paths. Only managed allocations on the typing thread are measured.
        const string unknown = "qxzqxzqxzqxzqxzqxzqxzqxzqxzqxzqx";
        void Type()
        {
            rules.Correct("hello", Alphabet.English, settings, "say");
            rules.Correct(unknown, Alphabet.English, settings, "say");
            rules.LowConfidenceChoice(unknown, Alphabet.English, settings);
        }
        for (int i = 0; i < 32; i++) Type();
        const int iterations = 256;
        var samples = new double[iterations];
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            long tick = Stopwatch.GetTimestamp();
            Type();
            samples[i] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
        }
        long bytes = (GC.GetAllocatedBytesForCurrentThread() - start) / iterations;
        Array.Sort(samples);
        Console.WriteLine($"Known + unknown + choices: p50={samples[128]:F3} ms p95={samples[243]:F3} ms {bytes} B/iteration");
        if (bytes > 32768) failures.Add($"candidate allocation regression: {bytes} bytes");
    }

    private static void CheckIndex(string language, List<string> failures)
    {
        var lexicon = new WordLexicon(language);
        using var resource = typeof(WordLexicon).Assembly.GetManifestResourceStream($"KeyFlow.Data.{language}.words.gz")!;
        using var gzip = new System.IO.Compression.GZipStream(resource, System.IO.Compression.CompressionMode.Decompress);
        using var header = new BinaryReader(gzip);
        int count = header.ReadInt32();
        header.ReadInt32();
        using var reader = new StreamReader(gzip);
        for (int i = 0; i < count; i++)
        {
            string? word = reader.ReadLine();
            if (word == null || !lexicon.HasForm(word) ||
                (i % 31 == 0 && (lexicon.HasForm(word + "~") || lexicon.HasForm("~" + word))))
            {
                failures.Add($"{language} prefix index at {i}: {word}");
                return;
            }
        }
        Console.WriteLine($"{language}: verified {count:N0} dictionary entries");
        using var extra = typeof(WordLexicon).Assembly.GetManifestResourceStream($"KeyFlow.Data.{language}.extra.gz")!;
        using var decoder = new System.IO.Compression.GZipStream(extra, System.IO.Compression.CompressionMode.Decompress);
        using var data = new BinaryReader(decoder);
        int expected = data.ReadInt32(), root = data.ReadInt32();
        uint[] cells = new uint[data.ReadInt32()];
        for (int i = 0; i < cells.Length; i++) cells[i] = data.ReadUInt32();
        var buffer = new byte[192];
        int visited = 0;
        Walk(root, 0);
        if (visited != expected || lexicon.Count != count + visited)
            failures.Add($"{language} extra dictionary count mismatch");
        Console.WriteLine($"{language}: verified {visited:N0} additional forms");

        void Walk(int node, int depth)
        {
            if ((cells[node] & 1) != 0)
            {
                string word = System.Text.Encoding.UTF8.GetString(buffer, 0, depth);
                if (!lexicon.IsProtected(word) || lexicon.HasForm(word) || lexicon.Correction(word) != null)
                    throw new InvalidDataException($"Invalid supplemental entry: {word}");
                visited++;
            }
            int previous = -1;
            for (int i = 1; i <= cells[node] >> 1; i++)
            {
                uint edge = cells[node + i];
                int label = (int)(edge >> 24), child = (int)(edge & 0xFFFFFF);
                if (child >= node || label <= previous) throw new InvalidDataException("Invalid dictionary edge");
                previous = label;
                buffer[depth] = (byte)label;
                Walk(child, depth + 1);
            }
        }
    }
}

using System.Reflection;
using System.Text;
using OpenUtau.Api;
using OpenUtau.Core.Ustx;

namespace OpenSV.SynthV2;

/// <summary>SynthV 音素字典与转换（SV JA / SV ZH / SV EN 共用）。</summary>
public static class SvPhonemes
{
    private static readonly Lazy<Dictionary<string, string>> Hira2Romaji =
        new(() => LoadPairs("japanese-hira2romaji.txt"));
    private static readonly Lazy<Dictionary<string, string[]>> RomajiDict =
        new(() => LoadPhones("japanese-romaji.txt"));
    private static readonly Lazy<Dictionary<string, string[]>> MandarinDict =
        new(() => LoadPhones("mandarin-xsampa.txt"));
    private static readonly Lazy<Dictionary<string, string[]>> EnglishDict =
        new(LoadCmudict);

    private static readonly Lazy<HashSet<string>> JapaneseSet = new(() => CollectValues(RomajiDict.Value));
    private static readonly Lazy<HashSet<string>> MandarinSet = new(() => CollectValues(MandarinDict.Value));
    private static readonly Lazy<HashSet<string>> EnglishSet = new(LoadEnglishPhones);

    private static readonly string[] SmallKana = { "ゃ", "ゅ", "ょ", "ぁ", "ぃ", "ぅ", "ぇ", "ぉ" };
    private static readonly string[] SmallVowel = { "a", "u", "o", "a", "i", "u", "e", "o" };
    private static readonly HashSet<string> Vowels = new() { "a", "i", "u", "e", "o" };

    public static bool IsAscii(string text)
    {
        foreach (var c in text) if (c > 127) return false;
        return true;
    }

    /// <summary>解析 "ja/a"、"zh/hai"、"en/hello" 这类语言标签；返回引擎用的语言名。</summary>
    public static bool TryParseTag(string text, out string language, out string body)
    {
        language = string.Empty;
        body = text ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return false;
        var slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1) return false;
        var tag = text[..slash].Trim().ToLowerInvariant();
        var rest = text[(slash + 1)..].Trim();
        if (rest.Length == 0) return false;
        var mapped = tag switch
        {
            "ja" or "jp" or "japanese" or "jpn" => "japanese",
            "zh" or "cn" or "chinese" or "mandarin" or "zho" => "mandarin",
            "en" or "eng" or "english" => "english",
            "yue" or "cantonese" or "zh-yue" => "cantonese",
            _ => null,
        };
        if (mapped is null) return false;
        language = mapped;
        body = rest;
        return true;
    }

    /// <summary>按语言转换歌词；支持 "ja/a" 这样的语言标签。</summary>
    public static IReadOnlyList<string> Convert(string text, string defaultLanguage)
    {
        if (TryParseTag(text, out var language, out var body))
        {
            return ConvertByLanguage(body, language);
        }
        return ConvertByLanguage(text, defaultLanguage);
    }

    public static IReadOnlyList<string> ConvertByLanguage(string text, string language)
    {
        return language switch
        {
            "japanese" => Japanese(text),
            "mandarin" => Chinese(text),
            "english" => English(text),
            _ => new[] { "pau" },
        };
    }

    /// <summary>日文歌词（假名/罗马音）→ SynthV 音素序列。</summary>
    public static IReadOnlyList<string> Japanese(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new[] { "pau" };
        var result = new List<string>();
        if (IsAscii(text))
        {
            AppendRomaji(text.Trim().ToLowerInvariant(), result);
            return result.Count == 0 ? new[] { "pau" } : result;
        }

        var kana = ToHiragana(text);
        for (int i = 0; i < kana.Length; i++)
        {
            var c = kana[i];
            if (c == 'っ') { result.Add("cl"); continue; }
            if (c == 'ー')
            {
                var last = result.LastOrDefault(x => Vowels.Contains(x));
                if (last is not null) result.Add(last);
                continue;
            }
            if (c == 'ん') { result.Add("N"); continue; }
            if (i + 1 < kana.Length && SmallKana.Contains(kana[i + 1].ToString()))
            {
                var combined = CombineKana(c, kana[i + 1]);
                if (combined is not null)
                {
                    AppendRomaji(combined, result);
                    i++;
                    continue;
                }
            }
            if (Hira2Romaji.Value.TryGetValue(c.ToString(), out var romaji))
                AppendRomaji(romaji, result);
        }
        return result.Count == 0 ? new[] { "pau" } : result;
    }

    private static string ToHiragana(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c >= 'ァ' && c <= 'ヶ') builder.Append((char)(c - 0x60));
            else builder.Append(c);
        }
        return builder.ToString();
    }

    private static string? CombineKana(char baseKana, char small)
    {
        if (!Hira2Romaji.Value.TryGetValue(baseKana.ToString(), out var baseRomaji)) return null;
        string vowel;
        switch (small)
        {
            case 'ゃ': vowel = "a"; break;
            case 'ゅ': vowel = "u"; break;
            case 'ょ': vowel = "o"; break;
            case 'ぁ': vowel = "a"; break;
            case 'ぃ': vowel = "i"; break;
            case 'ぅ': vowel = "u"; break;
            case 'ぇ': vowel = "e"; break;
            case 'ぉ': vowel = "o"; break;
            default: return null;
        }
        // し・ち・じ + ゃ/ゅ/ょ → sha / cha / ja
        if ((small == 'ゃ' || small == 'ゅ' || small == 'ょ'))
        {
            if (baseRomaji is "shi" or "chi" or "ji")
                return baseRomaji[..^1] == "sh" || baseRomaji[..^1] == "ch"
                    ? baseRomaji[..^1] + vowel
                    : baseRomaji[..^1] + vowel;
            if (baseRomaji == "fu") return "f" + vowel;
            if (baseRomaji == "u") return "w" + vowel;
            // 拗音：きゃ→kya、きゅ→kyu、きょ→kyo
            if (baseRomaji.Length >= 2 && "aiueo".Contains(baseRomaji[^1]))
                return baseRomaji[..^1] + "y" + vowel;
            return baseRomaji + "y" + vowel;
        }
        // 外来语组合：ふぁ→fa、てぃ→ti 等
        var stem = baseRomaji.Length > 0 && "aiueo".Contains(baseRomaji[^1]) ? baseRomaji[..^1] : baseRomaji;
        return stem + vowel;
    }

    private static void AppendRomaji(string romaji, List<string> phones)
    {
        int i = 0;
        while (i < romaji.Length)
        {
            string? matched = null;
            for (int len = Math.Min(4, romaji.Length - i); len > 0; len--)
            {
                var candidate = romaji.Substring(i, len);
                if (RomajiDict.Value.TryGetValue(candidate, out var match) && match.Length > 0)
                {
                    matched = candidate;
                    foreach (var phone in match) phones.Add(phone);
                    i += len;
                    break;
                }
            }
            if (matched is null) i++;
        }
    }

    /// <summary>中文歌词（拼音）→ SynthV x-sampa 音素序列。</summary>
    public static IReadOnlyList<string> Chinese(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new[] { "pau" };
        var result = new List<string>();
        foreach (var raw in text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var syllable = raw.Trim().ToLowerInvariant();
            syllable = new string(syllable.Where(c => c < '0' || c > '9').ToArray())
                .Replace('ü', 'v');
            if (MandarinDict.Value.TryGetValue(syllable, out var phones))
            {
                result.AddRange(phones);
                continue;
            }
            foreach (var alt in new[] { syllable.Replace('v', 'u'), syllable.Replace("yu", "v"), syllable })
            {
                if (MandarinDict.Value.TryGetValue(alt, out var found))
                {
                    result.AddRange(found);
                    break;
                }
            }
        }
        return result.Count == 0 ? new[] { "pau" } : result;
    }

    /// <summary>英文歌词 → SynthV ARPABET 音素序列（CMUdict，取第一个发音）。</summary>
    public static IReadOnlyList<string> English(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new[] { "pau" };
        var result = new List<string>();
        foreach (var raw in text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = new string(raw.Where(char.IsLetter).ToArray()).ToUpperInvariant();
            if (word.Length == 0) continue;
            if (EnglishDict.Value.TryGetValue(word, out var phones))
            {
                result.AddRange(phones);
                continue;
            }
            // 词表没有时退回字母名，避免整句失败
            foreach (var letter in word)
            {
                if (LetterNames.TryGetValue(letter, out var names)) result.AddRange(names.Split(' '));
            }
        }
        return result.Count == 0 ? new[] { "pau" } : result;
    }

    private static readonly Dictionary<char, string> LetterNames = new()
    {
        ['A'] = "ey", ['B'] = "b iy", ['C'] = "s iy", ['D'] = "d iy", ['E'] = "iy",
        ['F'] = "eh f", ['G'] = "jh iy", ['H'] = "ey ch", ['I'] = "ay", ['J'] = "jh ey",
        ['K'] = "k ey", ['L'] = "eh l", ['M'] = "eh m", ['N'] = "eh n", ['O'] = "ow",
        ['P'] = "p iy", ['Q'] = "k y uw", ['R'] = "aa r", ['S'] = "eh s", ['T'] = "t iy",
        ['U'] = "y uw", ['V'] = "v iy", ['W'] = "d ah b l y uw", ['X'] = "eh k s",
        ['Y'] = "w ay", ['Z'] = "z iy",
    };

    private static HashSet<string> CollectValues(Dictionary<string, string[]> map)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var values in map.Values) foreach (var value in values) set.Add(value);
        set.Add("pau"); set.Add("sil"); set.Add("br"); set.Add("cl");
        return set;
    }

    private static HashSet<string> LoadEnglishPhones()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in Lines("english-arpabet-phones.txt"))
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) set.Add(parts[0]);
        }
        foreach (var values in EnglishDict.Value.Values) foreach (var value in values) set.Add(value);
        set.Add("pau"); set.Add("sil"); set.Add("br"); set.Add("cl");
        return set;
    }

    /// <summary>根据音素集合识别这段歌词属于哪种语言（引擎按语言的 phoneset 选音素表）。</summary>
    public static string DetectLanguage(IEnumerable<string> phones, string fallback)
    {
        var tokens = phones.Where(item => !string.IsNullOrWhiteSpace(item)).ToList();
        if (tokens.Count == 0) return fallback;
        var languages = new (string Name, HashSet<string> Set)[]
        {
            ("japanese", JapaneseSet.Value),
            ("english", EnglishSet.Value),
            ("mandarin", MandarinSet.Value),
        };
        var matches = languages.Where(item => tokens.All(token => item.Set.Contains(token)))
            .Select(item => item.Name).ToList();
        if (matches.Count == 1) return matches[0];
        if (matches.Contains(fallback)) return fallback;
        if (matches.Count > 1) return matches[0];
        var best = languages.OrderByDescending(item => tokens.Count(token => item.Set.Contains(token))).First();
        return tokens.Any(token => best.Set.Contains(token)) ? best.Name : fallback;
    }

    private static Stream? OpenResource(string fileName)
    {
        var assembly = typeof(SvPhonemes).Assembly;
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(item => item.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));
        return name is null ? null : assembly.GetManifestResourceStream(name);
    }

    private static IEnumerable<string> Lines(string fileName)
    {
        using var stream = OpenResource(fileName);
        if (stream is null) yield break;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            yield return trimmed;
        }
    }

    private static Dictionary<string, string> LoadPairs(string fileName)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Lines(fileName))
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2) map[parts[0]] = parts[1];
        }
        return map;
    }

    private static Dictionary<string, string[]> LoadPhones(string fileName)
    {
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var line in Lines(fileName))
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2) map[parts[0].ToLowerInvariant()] = parts[1..];
        }
        return map;
    }

    private static Dictionary<string, string[]> LoadCmudict()
    {
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var line in Lines("cmudict.txt"))
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var word = parts[0].ToUpperInvariant();
            var index = word.IndexOf('(');
            if (index >= 0) word = word[..index];
            if (word.Length == 0 || map.ContainsKey(word)) continue;
            var phones = parts[1..].Select(item => item.TrimEnd('0', '1', '2').ToLowerInvariant())
                .Where(item => item.Length > 0).ToArray();
            if (phones.Length > 0) map[word] = phones;
        }
        return map;
    }
}

/// <summary>SynthV 音素器公共基类。</summary>
public abstract class SvPhonemizerBase : Phonemizer
{
    public override void SetSinger(USinger singer) { }

    protected abstract string DefaultLanguage { get; }

    protected virtual IReadOnlyList<string> Convert(string lyric) => SvPhonemes.Convert(lyric, DefaultLanguage);

    public override Result Process(Note[] notes, Note? prev, Note? next, Note? prevNeighbour,
        Note? nextNeighbour, Note[] prevs)
    {
        var note = notes[0];
        string lyric = note.lyric ?? string.Empty;
        IReadOnlyList<string> phones;
        if (!string.IsNullOrWhiteSpace(note.phoneticHint))
        {
            phones = note.phoneticHint.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }
        else if (lyric is "R" or "r" or "" or "+")
        {
            phones = new[] { "pau" };
        }
        else
        {
            phones = Convert(lyric);
        }
        if (phones.Count == 0) phones = new[] { "pau" };

        var result = new Phoneme[phones.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = new Phoneme
            {
                phoneme = phones[i],
                position = result.Length == 1 ? 0 : note.duration * i / result.Length,
            };
        }
        return new Result { phonemes = result };
    }
}

[Phonemizer("SynthV Japanese", "SV JA", "AmuCN", language: "JA")]
public sealed class SvJaPhonemizer : SvPhonemizerBase
{
    protected override string DefaultLanguage => "japanese";
}

[Phonemizer("SynthV Mandarin", "SV ZH", "AmuCN", language: "ZH")]
public sealed class SvZhPhonemizer : SvPhonemizerBase
{
    protected override string DefaultLanguage => "mandarin";
}

[Phonemizer("SynthV English", "SV EN", "AmuCN", language: "EN")]
public sealed class SvEnPhonemizer : SvPhonemizerBase
{
    protected override string DefaultLanguage => "english";
}

// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Chars;
using Meltype.Libraries.Lexicon;

namespace Meltype.Detection;

/// <summary>
/// 変換ボックスの中身のうち、どこを英字のまま見せるかを決める。
///
/// 日本語入力中に google と打って「ごおｇぇ」になるのを防ぐのが目的。英語かどうかは区間ごとに判定するので、
/// 「きょうは google」なら google の部分だけが英字になる。区切り方は <see cref="ReadingLattice"/>。
/// </summary>
internal sealed class CompositionDetector
{
    public CompositionDetector(RomajiDetector romaji, EnglishDetector english, ProperNouns? proper = null, KanaDetector? kana = null,
        IEnumerable<string>? userJapaneseWords = null, LinkWeights? weights = null)
    {
        Words = new WordJudge(romaji, english, proper, kana, userJapaneseWords);
        Lattice = new ReadingLattice(Words, weights ?? LinkWeights.Default);
    }

    /// <summary>語の判定。</summary>
    internal WordJudge Words { get; }

    /// <summary>ユーザー辞書。登録した読みを英語との区切りで日本語の語にする。</summary>
    public Meltype.Dictionary.UserDictionary? UserDictionary
    {
        get => Words.UserDictionary;
        set => Words.UserDictionary = value;
    }

    /// <summary>日英の区切りのラティス。</summary>
    internal ReadingLattice Lattice { get; }

    public static CompositionDetector CreateDefault(string? userDictionaryDirectory = null, Config.RomajiTable romajiTable = Config.RomajiTable.Standard) =>
        CreateDefault(userDictionaryDirectory, LinkWeights.Default, romajiTable);

    /// <summary>辺をつなぐ重みを変えて作る (重みを探す道具 --tune-weights が使う)。</summary>
    internal static CompositionDetector CreateDefault(string? userDictionaryDirectory, LinkWeights weights, Config.RomajiTable romajiTable = Config.RomajiTable.Standard)
    {
        var romaji = RomajiDetector.CreateDefault(userDictionaryDirectory, romajiTable);
        var japaneseWords = DictionarySource.Load("japanese.txt", userDictionaryDirectory).ToList();
        var proper = ProperNouns.Load(userDictionaryDirectory);
        var english = new EnglishDetector(DictionarySource.Load("english.txt", userDictionaryDirectory).Concat(proper.LowercaseWords));
        var detector = new CompositionDetector(romaji, english, proper, new KanaDetector(japaneseWords, romaji),
            DictionarySource.LoadUser("japanese.txt", userDictionaryDirectory), weights);
        foreach (var word in DictionarySource.LoadUser("english.txt", userDictionaryDirectory)) detector.UserEnglish.Add(word);
        return detector;
    }

    /// <summary>ユーザーの辞書フォルダーの english.txt の語 (登録した単独の英単語を優先するのに使う)。</summary>
    private readonly WordList UserEnglish = new();

    public RomajiDetector Romaji => Words.Romaji;

    public ProperNouns ProperNouns => Words.ProperNouns;

    // ローマ字として読めるドメインの終わり (meltype.moe)。固有名詞の表記を当てない
    private static readonly HashSet<string> DomainSuffixes = ["ai", "app", "au", "be", "biz", "ca", "cn", "co", "com", "de", "dev", "edu", "eu", "fr", "gg", "gov", "info", "in", "io", "jp", "kr", "me", "moe", "net", "org", "uk", "us", "xyz"];

    // 固有名詞の後ろに付くファイルの拡張子 (AGENTS.md・Claude.md)。ドメインと区別して、登録表記を当てる。
    private static readonly HashSet<string> FileNameExtensions =
    [
        "md", "markdown", "txt", "rst", "adoc", "html", "htm", "css", "scss", "less", "js", "mjs", "cjs", "ts", "tsx", "jsx", "vue", "svelte",
        "json", "jsonc", "yaml", "yml", "toml", "xml", "csv", "tsv", "ini", "cfg", "conf", "log", "lock",
        "cs", "csproj", "sln", "props", "targets", "fs", "fsproj", "vb", "vbproj", "c", "h", "cpp", "cc", "cxx", "hpp", "java", "kt", "kts", "scala",
        "py", "pyi", "rb", "php", "go", "rs", "swift", "m", "mm", "r", "lua", "pl", "sh", "bash", "zsh", "fish", "bat", "cmd", "ps1", "psm1",
        "sql", "gradle", "plist", "xcconfig", "podspec", "cmake", "mk", "make", "dockerfile", "gitignore", "gitattributes", "editorconfig",
        "png", "jpg", "jpeg", "gif", "webp", "svg", "ico", "pdf", "zip", "tar", "gz", "wasm",
    ];

    /// <summary>英語区間の固有名詞の登録表記。ドメイン・保護区間・長い英単語の一部には適用しない。</summary>
    internal string? CanonicalEnglish(IReadOnlyList<CompositionSegment> segments, int index)
    {
        if (segments[index] is not { IsEnglish: true, IsProtected: false } word) return null;
        if (index > 0 && segments[index - 1] is { Raw.Length: > 0 } previous &&
            (previous.IsEnglish && (char.IsAsciiLetterOrDigit(previous.Raw[^1]) || previous.Raw == ".") ||
             previous.Raw.All(char.IsAsciiDigit))) return null;
        // 数字を含む識別子 (arm64) のように、次の区間が英語でなくても数字なら一部とみなす。
        // 日本語区間の Raw は打ったローマ字 (google|de) なので、Raw だけでは英数字の続きと区別できない。
        if (index + 1 < segments.Count && segments[index + 1] is { Raw.Length: > 0 } next &&
            (next.IsEnglish && char.IsAsciiLetterOrDigit(next.Raw[0]) || next.Raw.All(char.IsAsciiDigit))) return null;
        // ドットで続く語: ドメイン (github.example.com・google.github) は直さない。ファイル名 (AGENTS.md) は拡張子の前だけ直す。
        if (index + 2 < segments.Count && segments[index + 1].Raw == "." && segments[index + 2] is { IsEnglish: true } label)
        {
            var name = label.Raw.ToLowerInvariant();
            var domain = index + 3 < segments.Count && segments[index + 3].Raw == ".";
            if (domain || DomainSuffixes.Contains(name) || !FileNameExtensions.Contains(name)) return null;
        }
        return ProperNouns.Canonical(word.Raw.ToLowerInvariant());
    }

    /// <summary>C- / C-S- / C-A- で始まるショートカット表記。続く英字の大小は維持する。</summary>
    internal static string? FormatShortcutNotation(string raw)
    {
        if (raw.Length < 2 || raw[0] is not ('c' or 'C') || raw[1] != '-') return null;
        var prefixLength = raw.Length >= 4 && raw[2] is 's' or 'S' or 'a' or 'A' && raw[3] == '-' ? 4 : 2;
        var letters = raw[prefixLength..];
        return letters.All(char.IsAsciiLetter) ? raw[..prefixLength].ToUpperInvariant() + letters : null;
    }

    /// <summary>
    /// 単位列 (+ 入力途中の子音) を英語区間と日本語区間に分ける。
    /// </summary>
    /// <param name="precedingEnglish">入力欄のキャレットの前の確定済みの文字が英語なら true、日本語なら false、分からなければ null。</param>
    /// <param name="followingEnglish">キャレットの後ろの文字が英語なら true、日本語なら false、分からなければ null。</param>
    /// <param name="manual">自動判定を使わない (設定 AutoDetection が OFF)。Shift で打った大文字始まりの語だけを英語にする。</param>
    /// <param name="englishSentence">キャレットの前が英文 (空白で区切った英単語が 2 語以上続いて空白で終わる: "I want ")。
    /// 日本語の文の中の英単語 (GitHub の) より強い英語の根拠として扱う。</param>
    /// <param name="punctuateAfterEnglish">英単語のすぐ後ろの , . を句読点にする。false なら、英字だけの入力の , . は半角のまま。</param>
    /// <param name="reasons">渡したら、区切りを選んだ理由を足す (確定のログ用。issue #1644)。文字列にするのはログに書くときだけ。</param>
    /// <param name="englishMentions">@ の後ろの名前を英字のまま守る (設定「@ の後ろを英語にする」)。false なら @ の後ろのローマ字も日本語と比べる。</param>
    internal IReadOnlyList<CompositionSegment> Segment(LanguageLearning learning, IReadOnlyList<CompositionUnit> units, string pending, bool? precedingEnglish, bool? followingEnglish,
        bool manual, bool englishSentence, bool kanaInput, bool punctuateAfterEnglish, bool englishMentions, List<Func<string>>? reasons = null) =>
        SegmentAlternatives(learning, units, pending, precedingEnglish, followingEnglish, manual, englishSentence, kanaInput, punctuateAfterEnglish, englishMentions, 1, reasons)[0];

    /// <summary>
    /// <see cref="Segment"/> の区切りと、その別案 (軽い順に count 案まで)。先頭は <see cref="Segment"/> と同じ。
    /// 別案は、ラティスの上位案と、打った英字をすべてローマ字として読んだ案 (botto → ぼっと)。記号の入った語は別案を出さない。
    /// </summary>
    internal IReadOnlyList<IReadOnlyList<CompositionSegment>> SegmentAlternatives(LanguageLearning learning, IReadOnlyList<CompositionUnit> units, string pending, bool? precedingEnglish,
        bool? followingEnglish, bool manual, bool englishSentence, bool kanaInput, bool punctuateAfterEnglish, bool englishMentions, int count, List<Func<string>>? reasons = null)
    {
        var prepared = Prepared.Of(units);
        var token = prepared.Raw + pending;
        // ショートカットキーの表記は辞書・文脈によらず英字。修飾キーだけ大文字にそろえる。
        if (!kanaInput && FormatShortcutNotation(token) is { } shortcut)
            return [[new CompositionSegment(true, "", shortcut)]];
        // ユーザーが登録した単独の英単語を優先する。小文字の no は Space で英字を選ぶ。
        if (!kanaInput && !manual && token != "no" &&
            UserEnglish.ContainsWord(token.ToLowerInvariant()) && learning.Get(token.ToLowerInvariant()) != false &&
            !Words.UserJapanese.Contains(Words.Romaji.ConvertLenient(token.ToLowerInvariant(), final: true)))
            return [[new CompositionSegment(true, "", token)]];
        if (IsOpaqueToken(token, kanaInput, englishMentions))
        {
            reasons?.Add(() => "記号の入った語 (メールアドレス・URL・_ の入った名前など) なので英字のまま");
            return [[new CompositionSegment(true, "", token)]];
        }
        var alternatives = Lattice.FindSpanAlternatives(prepared, learning, units, pending, precedingEnglish, followingEnglish, manual, englishSentence && precedingEnglish == true, kanaInput, punctuateAfterEnglish, englishMentions, 0, count, reasons);
        // すべてローマ字として読んだ案。入力途中の子音は含めない (日本語の区間と同じく、変換するときに足す)。
        // ローマ字として読めない英字が残る読み (google → ごおgぇ) は、日本語の案にならないので出さない
        if (alternatives.Count < count && !kanaInput && string.Concat(units.Select(u => u.Kana)) is var kana &&
            !(kana + Words.Romaji.ConvertLenient(pending.ToLowerInvariant(), final: true)).Any(char.IsAsciiLetter) &&
            new CompositionSegment(false, kana, token) is var japanese && !alternatives.Any(a => a.SequenceEqual([japanese])))
            alternatives.Add([japanese]);
        return alternatives;
    }

    // Structured Latin tokens are opaque; their components are not Japanese readings.
    // englishMentions が OFF なら、語の頭の @ だけの語 (@tanakasan・(@tanakasan) は日本語と比べる。名前の文字の後ろに @ のある語 (taro@example.com) は英字のまま
    private static bool IsOpaqueToken(string token, bool kanaInput, bool englishMentions) =>
        !kanaInput && token.All(c => c is >= '!' and <= '~') &&
        (token.Contains('@') && token.Any(char.IsAsciiLetter) && (englishMentions || !OnlyMentionAts(token)) || token.Contains('_') || token.Contains("://", StringComparison.Ordinal) || IsStylizedName(token) || IsHexColor(token));

    /// <summary>token の @ がすべて語の頭の @ (<see cref="MentionChars.StartsAfter"/>) か。</summary>
    private static bool OnlyMentionAts(string token)
    {
        for (var i = 0; i < token.Length; i++)
        {
            if (token[i] == '@' && !MentionChars.StartsAfter(i > 0 ? token[i - 1] : null)) return false;
        }
        return true;
    }

    /// <summary>
    /// 16 進の色 (#30b0e8・#fff0)。英字の後ろに数字が続くものだけ: 英字だけ (#cafe) はハッシュタグの日本語 (#かふぇ)、
    /// 数字の後ろに英字だけが続くもの (#2392de) は Issue の番号 + 日本語 (#2392で) と区別できない。
    /// </summary>
    private static bool IsHexColor(string token) => token.Length is 4 or 5 or 7 or 9 && token[0] == '#' && token.Skip(1).All(char.IsAsciiHexDigit) &&
        token.Skip(1).SkipWhile(char.IsAsciiDigit).Any(char.IsAsciiDigit);

    /// <summary>
    /// 英語の候補を軽くして区切り直した結果 (変換の候補に、日本語にした語の英語を含む区切り midika → midiか を出すのに使う)。
    /// </summary>
    internal IReadOnlyList<CompositionSegment> SegmentLeaningEnglish(LanguageLearning learning, IReadOnlyList<CompositionUnit> units, bool punctuateAfterEnglish)
    {
        var prepared = Prepared.Of(units);
        return Lattice.FindSpanAlternatives(prepared, learning, units, "", null, null, false, false, false, punctuateAfterEnglish, true, ReadingLattice.LeaningEnglishBias, 1)[0];
    }

    /// <summary>
    /// 記号を混ぜて書く名前・略語か (#303)。英字 1 文字ずつを . で区切った大文字を含む略語 (B.o.B、U.S.A.) と、
    /// 大文字で始まり、英字のすぐ後ろに $ が入った名前 (Chri$tian、Ke$ha、A$AP)。日本語の打ちかけではない。
    /// </summary>
    private static bool IsStylizedName(string token) =>
        token.Any(char.IsAsciiLetterUpper) && DottedLetters.IsMatch(token) ||
        token.Length > 0 && char.IsAsciiLetterUpper(token[0]) && DollarName.IsMatch(token);

    private static readonly System.Text.RegularExpressions.Regex DottedLetters = new(@"^(?:[A-Za-z]\.)+[A-Za-z]\.?$");
    private static readonly System.Text.RegularExpressions.Regex DollarName = new(@"^[A-Za-z]+(?:\$[A-Za-z]*)+$");
}

// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;
using System.Text;

namespace Meltype.Composition;

/// <summary>打った , . の役割。英語の区間と保護区間の中の , . は、役割によらず打ったままになる。</summary>
internal enum MarkRole
{
    /// <summary>小数点・桁区切り (1.5、1,000)。</summary>
    Number,

    /// <summary>3 つ以上続けて打った (... ,,,,)。打ったまま入り、句読点 (。。。 、、、、) は変換の候補に出す (RepeatedPeriodsConversion)。</summary>
    Ellipsis,

    /// <summary>英数字の名前の中の . (tetr.io)。</summary>
    Name,

    /// <summary>句読点。</summary>
    Punctuation,
}

/// <summary>
/// 打った , . の役割を、打ったもの全体から決める。単位 (<see cref="TextReading.Units"/>) は , . を打った文字のまま持ち、
/// 読みにするときに、ここで役割から文字を決める。かな入力の 、 。 のキーは、単位が読みの 、 。 を持つので役割を持たない。
/// </summary>
internal static class TypedMarks
{
    /// <summary>読みを決めた単位の並び。halfWidth の単位 (語の頭の - /) は、打った半角のままにする。</summary>
    public static IReadOnlyList<CompositionUnit> Read(TextReading state, TextEnv env, IReadOnlySet<int>? halfWidth = null)
    {
        var units = state.Units;
        if (halfWidth is null && !units.Any(IsMark)) return units;
        return [.. units.Select((unit, i) => IsMark(unit) ? unit with { Kana = Text(RoleOf(state, env, i), unit.Raw) }
            : halfWidth?.Contains(i) == true ? unit with { Kana = unit.Raw } : unit)];
    }

    private static bool IsMark(CompositionUnit unit) => unit.Raw is "," or "." && unit.Kana == unit.Raw;

    private static string Text(MarkRole role, string raw) => role switch
    {
        // 続けた , は打ったまま (#2698: ,,,, が .... になっていた)
        MarkRole.Number or MarkRole.Name or MarkRole.Ellipsis => raw,
        // 読みでは設定によらず 、 。 (設定の句読点は文字列にするときに当てる)
        MarkRole.Punctuation => raw == "," ? "、" : "。",
        _ => throw new InvalidOperationException($"不明な MarkRole: {role}"),
    };

    private static MarkRole RoleOf(TextReading state, TextEnv env, int i)
    {
        var units = state.Units;
        // 3 つ以上続けて打った , は打ったまま (#2698)。句読点は RepeatedPeriodsConversion が候補に出す。
        if (units[i].Raw == ",")
        {
            var (start, end) = (i, i + 1);
            while (start > 0 && IsMark(units[start - 1])) start--;
            while (end < units.Count && IsMark(units[end])) end++;
            if (end - start >= 3) return MarkRole.Ellipsis;
        }
        var next = NextChar(state, i);
        if (i > 0 && units[i - 1].Raw is [var previous] && char.IsAsciiDigit(previous))
        {
            // 数字の後の , は、次も数字なら桁区切り (1,000)、ほかの文字が続くか末尾なら読点 (x64、arm64・100、)。英文の続きの末尾は半角のまま (In 2020,)
            var number = units[i].Raw == "." || (next is { } after ? char.IsAsciiDigit(after) : env.Context().EndsWithEnglishAndSpace);
            return number ? MarkRole.Number : MarkRole.Punctuation;
        }
        if (units[i].Raw == ".")
        {
            if (next is { } c && char.IsAsciiLetterOrDigit(c) && JoinsName(units, i, env)) return MarkRole.Name;
            // ピリオドは、直前の表示が日本語の文字で終わるときだけ句点にする (英単語の後の . は半角のまま)。
            return ShowsJapaneseBefore(state, env, i) ? MarkRole.Punctuation : MarkRole.Number;
        }
        return MarkRole.Punctuation;
    }

    /// <summary>i 番目の単位より前の表示が、日本語の文字で終わるか。英語の区間は英字で見せるので、区間で判定する。</summary>
    private static bool ShowsJapaneseBefore(TextReading state, TextEnv env, int i)
    {
        if (i == 0) return env.Context().PrecedingReadable && EndsWithJapaneseLetter(env.Context().PrecedingText ?? "");
        var previous = state.Units[i - 1];
        // 前も記号なら、その記号の表示 (句点か半角か) で決める。
        if (IsMark(previous)) return EndsWithJapaneseLetter(Text(RoleOf(state, env, i - 1), previous.Raw));
        // 英語の区間は英字で見えるので、かなの最後 (ぇ) ではなく英字の最後で判定する。
        if (!EndsWithEnglishSegment(state, env, i)) return EndsWithJapaneseLetter(previous.Kana);
        // 英語の直前の文節が日本語で終わるなら句点にする (これはPython。)。英語の前に空白がある (これは Python.) か、
        // 英語だけの入力なら半角のまま。
        var segments = SegmentsBefore(state, env, i);
        return segments.Count >= 2 && EndsWithJapaneseLetter(segments[^2].Kana);
    }

    /// <summary>i 番目の単位より前が、英語の区間で終わるか。</summary>
    private static bool EndsWithEnglishSegment(TextReading state, TextEnv env, int i)
    {
        var segments = SegmentsBefore(state, env, i);
        return segments.Count > 0 && segments[^1].IsEnglish;
    }

    /// <summary>i 番目の単位より前の区間の並び。</summary>
    private static IReadOnlyList<CompositionSegment> SegmentsBefore(TextReading state, TextEnv env, int i)
    {
        var prefix = state.Clone(state.State);
        prefix.Units.RemoveRange(i, prefix.Units.Count - i);
        prefix.Pending.Clear();
        prefix.SettledUnits = Math.Min(prefix.SettledUnits, prefix.Units.Count);
        prefix.KeptUnits = Math.Min(prefix.KeptUnits, prefix.Units.Count);
        return CompositionText.Segments(prefix, env);
    }

    private static bool EndsWithJapaneseLetter(string text)
    {
        var last = text.EnumerateRunes().LastOrDefault();
        return last.Value is '々' or '〆' or '〇' || Rune.IsLetter(last) && last.Value is
            (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or
            (>= 0xFF66 and <= 0xFF9F) or (>= 0x3400 and <= 0x4DBF) or
            (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or
            (>= 0x20000 and <= 0x2FA1F) or (>= 0x30000 and <= 0x323AF);
    }

    /// <summary>i 番目の単位のすぐ後ろに打った文字。かな入力のかなのキーは、打った文字 (Raw) が入力した文字でないので除く。</summary>
    private static char? NextChar(TextReading state, int i)
    {
        if (i + 1 == state.Units.Count) return state.Pending.Length > 0 ? state.Pending[0] : null;
        var unit = state.Units[i + 1];
        return unit.Raw.Length > 0 && (!state.KanaInput || unit.Kana == unit.Raw) ? unit.Raw[0] : null;
    }

    /// <summary>i 番目の記号 (. -) のすぐ前が、ドメイン名・略語の区切りとして記号を半角のまま続ける語か (tetr.io、J-core)。</summary>
    public static bool JoinsName(IReadOnlyList<CompositionUnit> units, int i, TextEnv env)
    {
        var start = i;
        while (start > 0 && units[start - 1].Raw is { Length: > 0 } raw && raw.All(char.IsAsciiLetterOrDigit)) start--;
        if (start == i) return false;
        var word = string.Concat(units.Skip(start).Take(i - start).Select(u => u.Raw));
        var lower = word.ToLowerInvariant();
        var acronym = word.Any(char.IsAsciiLetterUpper) && word.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));
        var readable = env.Detector.Romaji.AnalyzeFragment(lower).IsValid;
        var knownUnambiguous = word.Length >= 3 && env.Detector.Words.IsKnownEnglishWord(CompositionText.LearnedLanguages(env), word) && !readable;
        var properNoun = env.Detector.ProperNouns.Contains(lower) && (units[i].Raw != "-" || word.Any(char.IsAsciiLetterUpper) || !readable);
        return acronym || knownUnambiguous || properNoun;
    }
}

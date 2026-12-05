// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;
using Meltype.Dictionary;
using Meltype.Engine;
using Meltype.Notation;
using Meltype.Rewriting;
using static Meltype.Libraries.Chars.TextChars;
using System.Text;

namespace Meltype.Composition;

/// <summary>読みの区間を変換エンジンで文節にし、変換エンジンの答えを直す (打った記号を残す・記号の幅)。変換エンジンへの要求はここから出す。</summary>
internal static class EngineClauses
{
    /// <summary>打った対になる記号 1 つだけの文節か。</summary>
    internal static bool IsPairedSymbol(Clause clause) => clause is Clause.Japanese && clause.Reading is [var c] && NotationRules.IsPairedSymbol(c);

    /// <summary>
    /// 区切りの 1 案の文節。英語区間はそのまま、日本語区間は文脈を付けて変換エンジンで文節に区切って変換する。
    /// 英語区間も、ローマ字として読めれば日本語の候補 (go → 語 ご ゴ) を後ろに足す。preferJapanese (Shift+Space) なら前に出す。
    /// zenzai は Zenzai の答えの使い方 (英日の区切りの案の 2 番目以降は頼まない: <see cref="ConversionStart.OtherAlternatives"/>)。
    /// </summary>
    internal static List<Clause> BuildClauses(CompositionInput input, CompositionEnv env, IReadOnlyList<CompositionSegment> segments, bool preferJapanese, ZenzaiUse zenzai)
    {
        var clauses = new List<Clause>();
        var rewritten = CompositionText.Rewritten(segments, env);
        for (var s = 0; s < segments.Count; s++)
        {
            var segment = segments[s];
            if (segment.IsEnglish)
            {
                if (segment.IsProtected && !preferJapanese)
                {
                    clauses.Add(new Clause.English(segment.Raw, [segment.Raw]));
                    continue;
                }
                var english = ClauseCandidates.Distinct([.. env.Services.UserDictionary?.Lookup(segment.Raw.ToLowerInvariant()) ?? [], .. ClauseCandidates.EnglishCandidates(env, rewritten[s])]);
                // 子音の略入力 (ast → 明日): 英字のまま見える語にも、candidates.txt の英字の読みの候補を足す (issue #62)
                if (env.Settings.ConsonantAbbreviations && segment.Raw.Length >= 2 && segment.Raw.All(char.IsAsciiLetter) && env.Services.Candidates is { } abbreviations)
                {
                    foreach (var word in abbreviations.Lookup(segment.Raw.ToLowerInvariant()))
                    {
                        if (!english.Contains(word)) english.Add(word);
                    }
                }
                // 記号だけの英語区間にも、同梱の記号候補 (... → …) を出す。
                if (segment.Raw.All(c => !char.IsLetterOrDigit(c)))
                    english = ClauseCandidates.Distinct([.. english, .. env.Services.Candidates?.Lookup(segment.Raw) ?? []]);
                var reading = ClauseCandidates.RomajiReading(env, segment.Raw);
                List<string> romaji = reading is null ? [] : ClauseCandidates.JapaneseCandidates(env, reading, null, SegmentBefore(env, string.Concat(clauses.Select(c => c.First))), zenzai);
                // カタカナ表記 (export → エクスポート) は候補の最後。英字・ローマ字として読んだ候補の順は変えず、選んだときだけカタカナにする
                var katakana = (env.Services.Candidates?.KatakanaSpellings(segment.Raw.ToLowerInvariant()) ?? []).Where(k => !romaji.Contains(k)).ToList();
                // カタカナ表記を選んでも、英語の綴りは日本語の読みでないので、その語を日本語として覚えない (覚えると次から export が えxぽrt になる)
                clauses.Add(new Clause.English(segment.Raw, preferJapanese && romaji.Count > 0
                    ? ClauseCandidates.Distinct([.. romaji, .. english, .. katakana])
                    : ClauseCandidates.Distinct([.. english, .. romaji, .. katakana]))
                { RomajiKana = CompositionText.KanaForSegment(CompositionText.Read(input.Text, env), env, segments, s), NotLearned = [.. katakana] });
                continue;
            }
            if (segment.Kana.Length == 0) continue;
            var before = SegmentBefore(env, string.Concat(clauses.Select(c => c.First)));
            var japanese = PostProcessJapaneseClauses(ConvertJapaneseSegment(input, env, segment.Kana, s > 0 && segments[s - 1].IsEnglish, before, zenzai), env, before);
            // 候補の最後に、打ったままの英字 (あぴ → api) と全角の英字も出す (Space を連打して英字に戻せる)。
            var offset = 0;
            foreach (var converted in japanese)
            {
                var clause = converted with { Raw = CompositionText.RawForReading(CompositionText.Read(input.Text, env), env, segments, s, offset, converted.Reading.Length) };
                offset += clause.Reading.Length;
                // 書き換えた文節は 1 つのまとまりで、書き換えた形と元の文字のほかの候補を足さない
                clauses.Add(clause.IsUnit ? clause : ClauseCandidates.WithTypedCandidates(input, env, ClauseCandidates.AddCandidates(env, clause)));
            }
        }
        return WithSymbolWidths(input, env, clauses);
    }

    /// <summary>
    /// 変換エンジンが返した文節の並びに、書き換えの規則 (<see cref="RewriteRules.Converted"/>: 敬語) を当てる。
    /// 書き換えた文節は、書き換えた形と元の文字だけを候補にする 1 つのまとまり (<see cref="Clause.Rewritten"/>)。
    /// </summary>
    internal static List<Clause> PostProcessJapaneseClauses(IReadOnlyList<Clause> clauses, CompositionEnv env, string? before) =>
        RewriteConverted(clauses, new ConvertedContext(before ?? "", env.Settings.KeigoMode));

    /// <summary><see cref="PostProcessJapaneseClauses"/> の、文脈 context で書き換えた文節の並び。</summary>
    internal static List<Clause> RewriteConverted(IReadOnlyList<Clause> clauses, ConvertedContext context)
    {
        if (clauses.Count == 0) return [];
        var rewritten = RewriteRules.Converted([.. clauses.Select(c => new RewriteClause(c.IsEnglish ? RewriteClauseKind.English : RewriteClauseKind.Japanese, c.First, c.Reading))], context);
        var result = new List<Clause>(rewritten.Count);
        var index = 0;
        foreach (var r in rewritten)
        {
            var original = clauses.Skip(index).Take(r.Original.Count).ToList();
            index += r.Original.Count;
            if (original is [var source] && r.Text == source.First) result.Add(source);
            else
                result.Add(new Clause.Rewritten(string.Concat(original.Select(o => o.Reading)), r.Candidates, original, r.Kind == RewriteClauseKind.English)
                {
                    Leading = 1,
                    NotLearned = [.. r.Texts],
                });
        }
        return result;
    }

    /// <summary>
    /// 英日の区間分けの日本語の区間を変換エンジンで変換する。英字・記号の部分はそのままの文節にする。Space の変換もライブ変換も、区間ごとにこれを通す。
    /// afterEnglish は、区間が英語の区間のすぐ後ろか (英単語の後ろの付属語の直し)。
    /// </summary>
    internal static List<Clause> ConvertJapaneseSegment(CompositionInput input, CompositionEnv env, string kana, bool afterEnglish, string before, ZenzaiUse zenzai)
    {
        // なん + 英単語 (nanm → 何m) は、聞き返しの「なん」ではなく、何 + 単位の名前として変換する
        if (kana == "なん" && HasQuestionBeforeEnglish(input, env) && env.Services.UserDictionary?.IsUserReading(kana) != true)
        {
            Clause question = new Clause.Japanese(kana, ClauseCandidates.JapaneseCandidates(env, kana, "何", before, zenzai));
            if (env.Services.History?.Get(kana) is { } preferred) question = ClauseCandidates.Prefer(question, preferred);
            return [question];
        }
        return ConvertJapanese(input, env, kana, afterEnglish, before, zenzai);
    }

    /// <summary>日本語の区間を変換エンジンで変換する。英字・記号の部分はそのままの文節にする。</summary>
    private static List<Clause> ConvertJapanese(CompositionInput input, CompositionEnv env, string kana, bool afterEnglish, string before, ZenzaiUse zenzai)
    {
        // ローマ字として読めずに残った英字 (こほぃc の c) と半角の記号 (... @) は、変換エンジンに渡すと別の記号 (© ．．． ＠) にされるので、
        // そのままの文節にする。数字は、記号・英字とつながっていればそのまま (3.0 の 3 を 1 文字だけ渡すと ❸ にされる)、
        // それ以外は変換エンジンに渡す (2026ねん → 2026年)。
        var keep = new bool[kana.Length];
        for (var i = 0; i < kana.Length; i++) keep[i] = kana[i] is >= '!' and <= '~' && !char.IsAsciiDigit(kana[i]);
        for (var i = 0; i < kana.Length; i++)
        {
            if (!char.IsAsciiDigit(kana[i])) continue;
            var end = i;
            while (end < kana.Length && char.IsAsciiDigit(kana[end])) end++;
            var touches = (i > 0 && keep[i - 1]) || (end < kana.Length && keep[end]);
            for (var k = i; k < end; k++) keep[k] = touches;
            i = end - 1;
        }
        if (keep.Any(k => k))
        {
            var result = new List<Clause>();
            var start = 0;
            for (var i = 1; i <= kana.Length; i++)
            {
                // 打った対になる記号は、1 つずつの文節にする (変換で記号の幅を選び直すとき、対の相手を同じ幅にする: Choose)
                if (i < kana.Length && keep[i] == keep[start] && !(keep[i] && (NotationRules.IsPairedSymbol(kana[i]) || NotationRules.IsPairedSymbol(kana[i - 1])))) continue;
                var run = kana[start..i];
                // ユーザー辞書に英字のまま登録した読み (zh → ←) はここでも引く
                if (keep[start]) result.Add(new Clause.Japanese(run, ClauseCandidates.Distinct([.. env.Services.UserDictionary?.Lookup(run) ?? [], run, .. env.Services.Candidates?.Lookup(run) ?? [], CompositionText.ToFullWidth(run, preserveLiteralSymbols: true)])));
                else result.AddRange(ConvertJapanese(input, env, run, afterEnglish && start == 0, before + string.Concat(result.Select(c => c.First)), zenzai));
                start = i;
            }
            return result;
        }
        // 読み全体を選び直した学習は、短い登録語で再分割しない。
        // けい → 径 があっても、けいさん → 計算 の学習を使う。
        if (env.Services.History?.Get(kana) is not null || env.Services.UserDictionary?.Split(kana) is not { } split)
            return ConvertWithEngine(input, env, kana, afterEnglish, before, zenzai);
        var pieces = AlignUserWords(input, env, kana, before, split, zenzai);
        if (pieces.All(p => p.Word is null && p.Engine is null))
        {
            var whole = ConvertWithEngine(input, env, kana, afterEnglish, before, zenzai);
            for (var i = 0; i < whole.Count; i++)
                if (UserWordEnding(env, whole[i]) is { } ending) whole[i] = ClauseCandidates.Prefer(whole[i], ending);
            return whole;
        }
        var clauses = new List<Clause>();
        var registered = new List<Clause>();
        var parts = new List<Clause>();
        var offset = 0;
        foreach (var (reading, word, aligned) in pieces)
        {
            if (word is null)
            {
                clauses.AddRange(ConvertWithEngine(input, env, reading, afterEnglish && offset == 0, before + string.Concat(clauses.Select(c => c.First)), zenzai, aligned));
                offset += reading.Length;
                continue;
            }
            // 同梱の語句に文節の区切りがあれば、その区切りで分ける (いちがっき → 一|学期)
            var divided = env.Services.UserDictionary!.Clauses(reading, word);
            foreach (var (part, text) in divided)
            {
                var clause = new Clause.Japanese(part, [text]) { EngineAnswer = text };
                clauses.Add(clause);
                // 区切りで分けた文節 (一|学期 の 一) は、学習と文脈の手がかりで選び直さない (いち で 市 を選んだことがあっても 一|学期 のまま)
                (divided.Count == 1 ? registered : parts).Add(clause);
            }
            offset += reading.Length;
        }
        // 同梱の語句 (しょせん → 所詮) も、文脈の手がかり (試合 → 初戦) と学習で選び直せるようにする。
        // 変換エンジンの文節も、語句の文節を含めた前後で文脈の手がかりを見直す (甲斐性ない + こうかい → 後悔)。
        for (var i = 0; i < clauses.Count; i++)
        {
            var clause = clauses[i];
            if (parts.Contains(clause)) continue;
            var surrounding = (env.Context().PrecedingText ?? "") + EnglishInComposition(input, env) + string.Concat(clauses.Where(c => c != clause).Select(c => c.First)) + (env.Context().FollowingText ?? "");
            var preferred = env.Services.ContextRules?.Choose(clause.Reading, surrounding, clause.First, text => Standalone(env, text)) ?? (registered.Contains(clause) ? env.Learning.LearnedConversion(clause.Reading) : null);
            if (preferred is not null) clauses[i] = ClauseCandidates.Prefer(clause, preferred);
            else if (!registered.Contains(clause) && UserWordEnding(env, clause) is { } ending) clauses[i] = ClauseCandidates.Prefer(clause, ending);
        }
        return clauses;
    }

    /// <summary>
    /// 文節の読みが登録語の読みで終わるのに、変換エンジンがその語にしなかった文節 (じんべえ → ジンベエ、べえ → 兵衛 を登録) は、
    /// 変換エンジンの候補から登録語の表記で終わるもの (甚兵衛) を選ぶ。無ければ変換エンジンのまま。
    /// </summary>
    private static string? UserWordEnding(CompositionEnv env, Clause clause)
    {
        if (clause.IsEnglish || env.Services.UserDictionary is not { } dictionary || env.Learning.LearnedConversion(clause.Reading) is not null) return null;
        var reading = clause.Reading;
        for (var length = reading.Length - 1; length >= 2; length--)
        {
            var suffix = reading[^length..];
            if (!dictionary.IsUserReading(suffix)) continue;
            var words = dictionary.Lookup(suffix);
            if (words.Any(w => clause.First.EndsWith(w, StringComparison.Ordinal))) return null;
            var found = clause.Built.Concat(env.Services.MoreCandidates?.Invoke(reading, env.Deadline) ?? [])
                .FirstOrDefault(c => words.Any(w => c.Length > w.Length && c.EndsWith(w, StringComparison.Ordinal)));
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>
    /// ユーザーが登録した語の読みが、変換エンジンの文節の途中から始まるなら、その語では区切らない (issue #374)。
    /// しの → 紫乃 を登録すると、わたしのことがすき の途中の しの で区切って ワタ紫乃ことが好き になっていた
    /// (変換エンジンは わたしの|ことが|すき と区切るので、しの は文節の途中から始まる)。文節の頭から始まる語 (しのがきた の しの) は今までどおり。
    /// 同梱の語句 (phrases.txt) は、変換エンジンが区切りを間違える語句を補うものなので、文節の途中から始まっても使う
    /// (読みの頭に ^ を付けた語句は、ほかの語の一部になりやすいので、文節の頭から始まるときだけ使う)。
    ///
    /// 語の始まりが変換エンジンの文節の境目に合い、そこからの文節の文字が語で始まる (変換エンジンが文の中でその語にできている) なら、
    /// その語では区切らず、語から後ろは文全体を変換したときの変換エンジンの文節をそのまま使う (Engine)。
    /// 語で区切ると、残りのかなを単独で変換することになり崩れる (あげあしとら → 揚げ足取ら で区切ると、ないで が 内で になる)。
    /// 語より前は今までどおり別に変換する (文全体の変換エンジンの結果にすると、これほんあか が コレ本垢 になる)。
    /// 始まりが文節の途中の語は、どの文字が語の読みに当たるか分からないので、今までどおり語で区切る。
    ///
    /// ユーザーが登録した語の終わりが変換エンジンの文節の途中になるなら、その語でも区切らない。
    /// かん → 燗 を登録すると、かんきせん (換気|扇 と区切る) の頭の かん で区切って 燗|汽船 になっていた
    /// (残りの きせん を単独で変換するので崩れる。#374 の 始まりが文節の途中 と同じ失敗)。
    /// 語の終わりが文節の境目、または文節末の助詞などの手前に合う語 (しのがきた の しの、ふろのかん の かん) は、今までどおり語で区切る。
    /// 同梱の語句 (phrases.txt) は、変換エンジンの区切りを直すためのものなので、終わりが文節の途中でも使う (甲斐性ない)。
    /// </summary>
    private static List<(string Reading, string? Word, IReadOnlyList<ConversionClause>? Engine)> AlignUserWords(CompositionInput input, CompositionEnv env, string kana, string before, List<(string Reading, string? Word)> pieces, ZenzaiUse zenzai)
    {
        var unchanged = pieces.Select(p => (p.Reading, p.Word, (IReadOnlyList<ConversionClause>?)null)).ToList();
        if (env.Services.UserDictionary is not { } dictionary) return unchanged;
        var engine = Engine(env, kana, before, zenzai);
        if (engine is null || string.Concat(engine.Select(c => c.Reading)) != kana) return unchanged;
        var starts = new HashSet<int>();
        for (int i = 0, offset = 0; i < engine.Count; offset += engine[i].Reading.Length, i++) starts.Add(offset);
        var aligned = new List<(string Reading, string? Word, IReadOnlyList<ConversionClause>? Engine)>();
        var position = 0;
        for (var p = 0; p < pieces.Count; p++)
        {
            var (reading, word) = pieces[p];
            var midStart = word is not null && (dictionary.IsUserReading(reading) || dictionary.IsHeadOnly(reading)) && !starts.Contains(position);
            if (midStart) Diagnostics.Log.Info($"ユーザー辞書の語は、変換エンジンの文節の途中から始まるので使いません: {Diagnostics.Log.Text(reading)}");
            // 終わりが文節の途中の語 (かんきせん の かん) も、変換エンジンの文節を途中で切って崩れるので使わない。
            // 文末までの語 (ふろのかん の かん) は、その終わりが最後の文節の終わりでもあるので使う。
            var cut = word is not null && dictionary.IsUserReading(reading) && starts.Contains(position)
                && !CanEndUserWord(position + reading.Length);
            if (cut) Diagnostics.Log.Info($"ユーザー辞書の語は、変換エンジンの文節を途中で切るので使いません: {Diagnostics.Log.Text(reading)}");
            if (word is not null && !midStart && starts.Contains(position) && EngineStartsWith(position, word))
            {
                // 次に文節の境目から始まる語の手前までを、変換エンジンの文節にする
                var next = p + 1;
                var stop = position + reading.Length;
                for (; next < pieces.Count && !(pieces[next].Word is not null && starts.Contains(stop)); next++) stop += pieces[next].Reading.Length;
                var span = new List<ConversionClause>();
                for (int i = 0, offset = 0; i < engine.Count; offset += engine[i].Reading.Length, i++)
                    if (offset >= position && offset < stop) span.Add(engine[i]);
                // 変換エンジンの文節が次の語にまたがるときは、変換エンジンの結果を使わない
                if (string.Concat(span.Select(c => c.Reading)) == kana[position..stop])
                {
                    aligned.Add((kana[position..stop], null, span));
                    position = stop;
                    p = next - 1;
                    continue;
                }
            }
            // 使わない語の読みは、前後の変換エンジンに渡す部分とつなげる
            if (word is null || midStart || cut)
            {
                if (aligned.Count > 0 && aligned[^1] is { Word: null, Engine: null } last) aligned[^1] = (last.Reading + reading, null, null);
                else aligned.Add((reading, null, null));
            }
            else aligned.Add((reading, word, null));
            position += reading.Length;
        }
        return aligned;

        // Mac の変換器は助詞・助動詞を前の語にまとめる (しのが → 篠が)。
        // 語の後ろが助詞などで始まり、読みのまま残るときだけ切り離す。
        // 任意のかなを許すと「感じ」の「じ」も切り離され、かん → 燗 が割り込んで「燗事」になる。
        bool CanEndUserWord(int end)
        {
            if (end == kana.Length || starts.Contains(end)) return true;
            for (int i = 0, offset = 0; i < engine.Count; offset += engine[i].Reading.Length, i++)
            {
                var stop = offset + engine[i].Reading.Length;
                if (offset < end && end < stop)
                {
                    var suffix = kana[end..stop];
                    if (!engine[i].Text.EndsWith(suffix, StringComparison.Ordinal)) return false;
                    // 終助詞の「さ・ね・よ・な」は後続の語を導かない。
                    // 「さん」などの先頭だけを助詞と見なして語を途中分割しない。
                    // 「をしています」「には」など、ほかの助詞で続く読みは維持する。
                    return CandidateDictionary.Endings.Any(ending => ending.Length > 0
                        && suffix.StartsWith(ending, StringComparison.Ordinal)
                        && (ending is not ("さ" or "ね" or "よ" or "な") || suffix.Length == ending.Length));
                }
            }
            return false;
        }

        // start から始まる変換エンジンの文節の文字が、語で始まるか
        bool EngineStartsWith(int start, string word)
        {
            var text = new StringBuilder();
            for (int i = 0, offset = 0; i < engine.Count && text.Length < word.Length; offset += engine[i].Reading.Length, i++)
                if (offset >= start) text.Append(engine[i].Text);
            return text.ToString().StartsWith(word, StringComparison.Ordinal);
        }
    }

    /// <summary>日本語のかなを変換エンジンで文節に区切って変換し、変換エンジンの答えを直す (<see cref="AnswerFixes.Fix"/>)。</summary>
    private static List<Clause> ConvertWithEngine(CompositionInput input, CompositionEnv env, string kana, bool afterEnglish, string before, ZenzaiUse zenzai, IReadOnlyList<ConversionClause>? engine = null)
    {
        // 同梱の語句に合わせて区切った変換エンジンの文節 (engine) があれば、それをそのまま使う
        var result = engine ?? Engine(env, kana, before, zenzai);
        IReadOnlyList<ConversionClause> parts = result ?? [.. SplitAtMarks(new ConversionClause(kana, kana))];
        parts = AnswerFixes.JoinMachineCount(parts);
        var context = new AnswerContext(EngineClauses.CueBefore(env) + EnglishInComposition(input, env), env.Context().FollowingText ?? "", env.Context().PrecedingText ?? "", afterEnglish, TypedLetterOrDigit(input),
            ContextRule: (reading, surrounding, text) => env.Services.ContextRules?.Choose(reading, surrounding, text, t => Standalone(env, t)),
            Learned: env.Learning.LearnedConversion,
            UserWords: reading => env.Services.UserDictionary?.Lookup(reading) ?? [],
            IsListedReading: reading => env.Services.Candidates?.Contains(reading) == true,
            Convert: (reading, text) => Convert(env, reading, text, zenzai),
            StartsWithSuruForm: reading => WordJudge.SuruForms.Any(reading.StartsWith));
        return [.. AnswerFixes.Fix(parts, kana, before, context).Select(a => (Clause)new Clause.Japanese(a.Reading, [.. a.Candidates])
        {
            EngineAnswer = a.Engine, Zenzai = a.Zenzai,
            EngineCandidates = result is not null ? a.EngineCandidates ?? [] : null,
        })];
    }

    /// <summary>打ったものに英数字があるか (打った記号を戻すか決める <see cref="AnswerFixes"/>・<see cref="KeepTypedSymbols"/> が見る。ライブ変換の控えの key にも入れる)。</summary>
    internal static bool TypedLetterOrDigit(CompositionInput input) => input.Text.TypedRaw.Any(char.IsLetterOrDigit);

    /// <summary>1 つの文節の最初の候補を決める所 (Reconvert・WholeClause) の最後に呼ぶ。打った記号を最初の候補に戻す (<see cref="AnswerFixes.KeepTypedSymbols"/>)。</summary>
    internal static Clause KeepTypedSymbols(CompositionInput input, Clause clause, string reading)
    {
        if (!TypedLetterOrDigit(input)) return clause;
        var answer = new FixedAnswer(reading, clause.Engine ?? clause.First, clause.Built, clause.ZenzaiText);
        if (AnswerFixes.KeepTypedSymbols([answer], reading) is not [var kept] || ReferenceEquals(kept, answer)) return clause;
        return clause is Clause.Japanese japanese ? japanese with { Built = [.. kept.Candidates], Zenzai = kept.Zenzai } : clause with { Built = [.. kept.Candidates] };
    }

    /// <summary>
    /// 確定し直しで英語に戻さない、する活用のローマ字。
    /// sure は make sure で英文に直す必要があるので入れない (すれ と読めても除外)。
    /// </summary>
    private static readonly HashSet<string> SuruRomajiKeepJapanese =
        ["site", "sita", "suru", "shite", "shita", "shimasu", "shinai", "shiyou", "shiro", "sezu"];

    internal static bool IsSuruRomajiKeepJapanese(CompositionEnv env, string raw)
    {
        var lower = raw.ToLowerInvariant();
        if (!SuruRomajiKeepJapanese.Contains(lower)) return false;
        var reading = env.Detector.Romaji.ConvertLenient(lower, final: true);
        return WordJudge.IsSuruForm(reading);
    }

    /// <summary>「なん」+ 英字 (nanm → 何m) か。変換では「何」にし、Space では英語として確定しない。</summary>
    internal static bool HasQuestionBeforeEnglish(CompositionInput input, CompositionEnv env) => HasQuestionBeforeEnglish(input.Text, env);

    internal static bool HasQuestionBeforeEnglish(CompositionTextState text, CompositionEnv env)
    {
        if (text.Mode != DisplayMode.Auto) return false;
        // 打ちかけの子音はカーソルより後ろ (tail) にあることがあるので、打った全体で判定する。
        var full = text.TypedRaw + CompositionText.TailText(text);
        var typedEnv = CompositionText.FragmentEnv(env);
        var segments = CompositionText.ConversionSegments(CompositionText.Typed(CompositionText.OfLetters(full), typedEnv), typedEnv);
        for (var i = 0; i + 1 < segments.Count; i++)
            if (!segments[i].IsEnglish && segments[i].Kana == "なん" &&
                segments[i + 1] is { IsEnglish: true, IsProtected: false, Raw: [var first, ..] } && char.IsAsciiLetter(first)) return true;
        return false;
    }

    /// <summary>
    /// 打った記号の文節 (対になる記号・句読点・全角にした記号) の最初の候補を、打っている間の表示と同じ形にする
    /// (英語を囲む記号の間の句読点と記号は、打った半角のまま: "google."・(Go!))。
    /// 形は文の並び全体で決まる (<see cref="NotationRules.Show"/>。"google" の " は半角、「きょう」の [ は「) ので、文節の並びの文字をつないで決める。
    /// chosen は、ユーザーが選び直した文節の文字 (選び直した記号の形に、対の相手を合わせる)。
    /// </summary>
    internal static List<Clause> WithSymbolWidths(CompositionInput input, CompositionEnv env, IReadOnlyList<Clause> clauses, Func<Clause, string?>? chosen = null)
    {
        bool Decides(Clause c) => chosen?.Invoke(c) is null && c is Clause.Japanese && (IsPairedSymbol(c) || IsTypedSymbols(c));
        if (!clauses.Any(Decides)) return [.. clauses];
        var state = CompositionText.Read(input.Text, env);
        var parts = clauses.Select(c => !Decides(c) ? ClauseText.Candidate(c, chosen?.Invoke(c) ?? c.First)
            : IsPairedSymbol(c) ? ComposedText.Reading(c.Reading) : ComposedText.Converted(c.Reading, c.Reading)).ToList();
        var shown = NotationRules.Show(ComposedText.Concat(parts), CompositionText.TypedForNotation(state), CompositionText.Symbols(state), state.PrecedingCharacter).Text;
        // 文節ごとに切り分けるので、表記の規則は文字の数を変えない
        if (shown.Length != parts.Sum(p => p.Length)) throw new InvalidOperationException($"記号の形を決めたら文字の数が変わった: {string.Concat(parts.Select(p => p.Text))} → {shown}");
        var result = new List<Clause>();
        var offset = 0;
        for (var i = 0; i < clauses.Count; i++)
        {
            var text = shown.Substring(offset, parts[i].Length);
            offset += parts[i].Length;
            result.Add(Decides(clauses[i]) && text != clauses[i].First ? ClauseCandidates.Prefer(clauses[i], text) : clauses[i]);
        }
        return result;
    }

    /// <summary>
    /// 句読点か、日本語の中で全角にした記号 (！ ？) だけの文節で、最初の候補が読みのままか、打っている間の表示と同じ半角に決めたものか。
    /// 変換エンジン・学習で選んだ別の記号は変えない。
    /// </summary>
    private static bool IsTypedSymbols(Clause clause) =>
        clause.Reading.Length > 0 && clause.Reading.All(c => ComposedText.IsMark(c) || c is >= '！' and <= '～' && !char.IsLetterOrDigit(c)) &&
        (clause.First == clause.Reading || clause.First == CompositionText.SymbolsToHalfWidth(clause.Reading).Replace('、', ',').Replace('。', '.'));

    /// <summary>変換エンジンで文節に区切って変換する (待つのは env.Deadline まで)。zenzai は Zenzai の答えの使い方 (<see cref="ConversionRequest.Zenzai"/>)。</summary>
    private static List<ConversionClause>? Engine(CompositionEnv env, string kana, string? before, ZenzaiUse zenzai)
    {
        var request = new ConversionRequest(kana, string.IsNullOrEmpty(before) ? null : before) { Zenzai = zenzai, Deadline = env.Deadline };
        var result = env.Converter.Convert(request);
        return result?.SelectMany(SplitAtMarks).ToList();
    }

    /// <summary>
    /// 変換エンジンの文節を、打った句読点 (読みの 、。) だけの文節とほかの文節に分ける。Mozc は自分で分けるので、分けるのは読み全体で 1 つの文節の Zenzai の答えなど。
    /// 読みと文字の句読点が合わない文節・ユーザー辞書の語 (読みに 、。 を入れて登録した語) は分けない。
    /// </summary>
    internal static IEnumerable<ConversionClause> SplitAtMarks(ConversionClause clause)
    {
        if (clause.UserWord || !clause.Reading.Any(ComposedText.IsMark)) return [clause];
        var (readings, texts) = (Runs(clause.Reading), Runs(clause.Text));
        return readings.Count > 1 && readings.Where(Marks).SequenceEqual(texts.Where(Marks)) && readings.Select(Marks).SequenceEqual(texts.Select(Marks))
            ? readings.Zip(texts, (reading, text) => clause with { Reading = reading, Text = text, Candidates = null })
            : [clause];

        static List<string> Runs(string text) => [.. System.Text.RegularExpressions.Regex.Matches(text, "[、。]+|[^、。]+").Select(m => m.Value)];
        static bool Marks(string run) => ComposedText.IsMark(run[0]);
    }

    /// <summary>読み全体を変換した文字列と、Zenzai の答え (すべての文節が Zenzai の答えのとき。そうでなければ null)。変換できなければかなのまま。</summary>
    internal static (string Text, string? Zenzai) ConvertWithAttribution(CompositionEnv env, string kana, string? before, ZenzaiUse zenzai)
    {
        var clauses = Engine(env, kana, before, zenzai);
        var text = NormalizeHalfWidth(clauses is { Count: > 0 } ? string.Concat(clauses.Select(c => c.Text)) : kana, kana);
        return (text, clauses is { Count: > 0 } && clauses.All(c => c.Zenzai) ? text : null);
    }

    /// <summary>読み全体を変換した文字列。変換できなければかなのまま。</summary>
    internal static string Convert(CompositionEnv env, string kana, string? before, ZenzaiUse zenzai) => ConvertWithAttribution(env, kana, before, zenzai).Text;

    /// <summary>
    /// 文の中での変換結果がある文節の候補に足す「その読みだけの変換」(前の文脈なし)。Zenzai には頼まない (<see cref="ConversionRequest.Zenzai"/>)。
    /// 最初の候補は文の中での変換結果なので変わらない。
    /// </summary>
    internal static string Standalone(CompositionEnv env, string kana) => Convert(env, kana, null, ZenzaiUse.MozcOnly);

    /// <summary>
    /// 同じ変換ボックスの英字の区間 (ph|しけんし の ph)。日本語の区間は区間ごとに変換するので、文脈の手がかりに足す (issue #1276)。
    /// 続いた英字の区間 (gra|ph) は 1 語のままにし、日本語の区間を空白にする (英字の手がかりは英単語の境界で当てるため)。
    /// </summary>
    internal static string EnglishInComposition(CompositionInput input, CompositionEnv env) =>
        string.Concat(CompositionText.ConversionSegments(CompositionText.Read(input.Text, env), env).Select(s => s.IsEnglish ? s.Raw : " "));

    /// <summary>
    /// 変換ボックスの日本語の区間を変換するときの、キャレットの前の文字列: 入力欄のキャレットの前に、変換ボックスの中でその区間より前に出ている文字
    /// (英語の区間は英字のまま) を足したもの (github + にpushした の に は、github の後ろとして変換する)。
    /// </summary>
    internal static string SegmentBefore(CompositionEnv env, string inComposition) => (env.Context().PrecedingText ?? "") + inComposition;

    /// <summary>
    /// 文脈の手がかり (ContextRules) を探すキャレットの前: 近くの 20 文字だけ。手がかりは同じ話題の近くの語 (気温 → 暑い) で、
    /// 入力欄の前のほうにある語まで見ると、別の話題の語でも当たる。
    /// </summary>
    internal static string CueBefore(CompositionEnv env) => env.Context().PrecedingText is { } before ? before[^Math.Min(20, before.Length)..] : "";
}

# 要望・修正の作業の流れ

作業ブランチは要望なら `request/<作業名>`、upstream の取り込みなら `verify/<作業名>`。origin に `request/` がある間、sys の定期実行は新しい取り込みを始めず、進行中の取り込みも `fork_by_hkrhd` への push の前で待つ。要望の作業は始めたらすぐ push し、取り込みの完了を待たない。

```sh
git push origin HEAD:refs/heads/request/<作業名>
```

1. `tests/fork/local-check.sh` の `--inputs`・`--core` で再現させてから直す。
2. push 前に `jj git fetch`。`fork_by_hkrhd@origin` が進んでいれば（先に取り込みが入ったなど）その上へ rebase して検証し直す。
3. `tests/fork/local-check.sh` の一式に合格したら `fork_by_hkrhd` を進めて push。
4. 要望の変更なら push 後に[配布](release.md)を手動実行し、Release に Windows 3個・Mac 1個がそろったことを確かめる。
5. `verify/` は `fork_by_hkrhd` を進めたら、`request/` は配布の後か要望をやめたときに削除。

## 検証

使い方は `tests/fork/local-check.sh` の冒頭。ほかに:

```sh
dotnet run --project src/Meltype.Core.DevTools -- --repro kyouhagoogle enter  # 1つの入力を追う
node tools/check-dictionaries.ts        # 辞書を変更したとき
```

- 初回は Mozc の変換ヘルパーのビルドに1時間ほどかかる。`native/mozc/` と `native/zenzai/zenzai.env` が同じなら、別の作業コピーの `native/mozc/bin/linux/`・`native/zenzai/bin/`・`native/zenzai/cache/*.gguf` をコピーして使える。
- Windows・Swift 固有の検証は配布の実行で行う。WSL の作業コピーなら、Windows 側のフォルダ（例 `C:\ws\meltype`）へミラーして Windows の `dotnet` でビルド・テストもできる（`\\wsl.localhost` 越しのビルドは遅いのでしない）。編集は WSL 側だけで行う。

# 配布

配布するのは、upstream の新しいリリースを取り込んだときと、ユーザーの要望による変更を `fork_by_hkrhd` に入れたときだけ。前者は取り込んだ範囲に前回の配布にない upstream のリリースタグ（`v*`）があれば sys の定期実行が、後者は作業した会話が手動実行する。

```sh
gh workflow run fork-windows.yml --repo hkrhd/Meltype --ref fork_by_hkrhd  # 配布（Windows・Mac の全検証も行う）
```

- GitHub Actions は無料枠が小さく（Mac は課金係数10倍）、超えると止められる。予算 `$0` と `Stop usage when budget limit is reached` を維持する。
- 配布の実行が Windows・Mac 固有の検証（Swift のテスト、辞書の再読込、NativeAOT 境界、CPU の差で Zenzai の答えが変わる箇所など）を兼ね、落ちたら公開せず下書きに残す。配布だけが落ちたらホスト起因かを確かめ、手元で再現できる差なら `tests/fork/local-check.sh` を CI に合わせる。
- Actions のキャッシュは10 GBの9割まで使ってよい。
- 配布物は Releases に保存し、Actions artifact は使わない。過去の公開リリース・タグは削除しない。
- 版番号は `mac/fork-version.sh` が作る。upstream のバージョンファイルは変えない。
- upstream の Actions は `.github/disabled-workflows/` へ移し、GitHub 側でも無効化する。
- Mac ジョブの cancelled（注釈に capacity constraints）は GitHub 側の容量不足で、Windows が緑ならコードの問題ではない。`fork-mac-capacity-retry.yml` が自動で再実行し、打ち止め後や急ぐときは手で Mac だけ再実行する。

## 利用者の更新

- Releases から自動更新し、版の数字（`<upstream版>-hkrhd.<ビルド番号>.g…`）のビルド番号で新旧を比べる。
- Mac 版は新しい版を準備して通知するだけで、勝手には入れ替えない。通知のクリックか入力メニューで入れ替え、失敗した版は再試行しない。
- Windows 版は upstream と同じく次のサインイン時に入れ替える。フォークの配布はすべてプレリリースなので、「プレリリース版も自動で更新する」を OFF にすると止まる。
- Homebrew Cask・apt は upstream 版向け。

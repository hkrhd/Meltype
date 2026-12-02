// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 hkrhd

using Meltype.Config;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>個人フォークで追加した入力モード切り替えキーの回帰テスト。</summary>
internal static class ForkToggleShortcutTests
{
    /// <summary>v15 で既定にした Ctrl+Space を、保存済みの一覧 (プロファイルを含む) に一度だけ足す。空にした一覧は足さない。</summary>
    [Test]
    public static void Fork_ControlSpaceIsAddedToSavedToggleShortcutsOnce()
    {
        var path = Path.Combine(Path.GetTempPath(), "meltype-fork-control-space-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """
                {"SettingsVersion":14,"ActiveProfile":"仕事",
                 "ToggleShortcuts":[{"Key":25},{"Key":192,"Modifiers":"Alt"}],
                 "Profiles":[
                   {"Name":"仕事","Values":{"ToggleShortcuts":[{"Key":25},{"Key":192,"Modifiers":"Alt"}]}},
                   {"Name":"空","Values":{"ToggleShortcuts":[]}}
                 ]}
                """);

            var settings = Settings.Load(path);
            Assert.True(settings.EffectiveToggleShortcuts.Any(b => IsControlSpace(b)), "保存済みの一覧に Ctrl+Space を足す");
            Assert.Equal(3, settings.EffectiveToggleShortcuts.Count, "半角/全角・Alt+` に Ctrl+Space を足す");

            var work = settings.SwitchProfile("仕事");
            Assert.Equal(3, work.EffectiveToggleShortcuts.Count, "プロファイルの一覧にも足す");
            Assert.Equal(1, work.EffectiveToggleShortcuts.Count(b => IsControlSpace(b)), "重複して足さない");

            var empty = work.SwitchProfile("空");
            Assert.Equal(0, empty.EffectiveToggleShortcuts.Count, "空にした一覧は足さない");

            // 保存して読み直しても、移行は一度だけ
            work.Save(path);
            var reloaded = Settings.Load(path);
            Assert.Equal(1, reloaded.EffectiveToggleShortcuts.Count(b => IsControlSpace(b)), "再読み込みでも Ctrl+Space は 1 件");
            Assert.Equal(3, reloaded.EffectiveToggleShortcuts.Count, "ほかの既定キーを増やさない");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".broken");
        }
    }

    private static bool IsControlSpace(ToggleShortcut shortcut) =>
        shortcut.Key == VirtualKeys.Space && shortcut.Modifiers == ShortcutModifiers.Control;
}

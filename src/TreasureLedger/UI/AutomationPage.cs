using System;
using Dalamud.Bindings.ImGui;

namespace TreasureLedger.UI;

/// <summary>
/// 「自动化」页：左侧目录 + 右侧内容（两栏 table 布局）。
///
/// ══════════════════════════════════════════════════════════════
/// 为什么改成这样
///
/// 之前把「自动投掷」和「自动退出」硬塞进同一页上下平铺。
/// 两套东西各有一堆开关，一路往下翻找不到重点 —— 用户说「很乱」。
///
/// 参考 DR 和 BMR：左边一列目录，右边只显示当前那一节。
/// 屏幕上永远只有一块内容，层次清楚。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed class AutomationPage
{
    private readonly AutoRollWindow roll;
    private readonly AutoExitWindow exit;
    private readonly TreasureMapPanel mapPanel;

    private int current = 0;

    private static readonly string[] Sections = { "自动投掷", "自动退出", "宝图定位" };
    private static readonly string[] Hints =
    {
        "宝库里自动点需求 / 贪婪 / 放弃",
        "宝库清空后自动离开副本",
        "解读宝图后自动把地图定位到挖掘点",
    };

    public AutomationPage(AutoRollWindow roll, AutoExitWindow exit, TreasureMapPanel mapPanel)
    {
        this.roll = roll;
        this.exit = exit;
        this.mapPanel = mapPanel;
    }

    public void Draw()
    {
        UiKit.BeginTwoPane("##auto-pane", 150f);

        UiKit.PaneNav(() =>
        {
            UiKit.BeginNavList("##auto-nav", Sections.Length);

            for (var i = 0; i < Sections.Length; i++)
            {
                if (UiKit.SidebarItem(Sections[i], current == i))
                    current = i;
            }

            UiKit.EndNavList();
        });

        UiKit.PaneBody(() =>
        {
            // 当前节的说明放在最上面，一眼知道在看什么
            ImGui.TextColored(UiKit.TextMuted, Hints[current]);
            ImGui.Spacing();

            switch (current)
            {
                case 0: roll.Draw(); break;
                case 1: exit.Draw(); break;
                case 2: mapPanel.Draw(); break;
            }
        });

        UiKit.EndTwoPane();
    }
}

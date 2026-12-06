using System;
using Dalamud.Bindings.ImGui;

namespace TreasureLedger.UI;

/// <summary>
/// 「标记与传送」页：左侧目录 + 右侧内容（两栏 table 布局）。
///
/// 小怪标记和传送确认本来不是同一件事，之前硬拼在一页里一路往下翻。
/// 现在分开，左侧目录一眼看出这页有哪几块。
/// </summary>
public sealed class MarkTeleportPage
{
    private readonly MobWindow mob;
    private readonly TeleportWindow teleport;

    private int current = 0;

    private static readonly string[] Sections = { "小怪标记", "传送确认" };
    private static readonly string[] Hints =
    {
        "顺序怪、金币怪出现时自动打本地标记",
        "队友发传送邀请时自动点「是」",
    };

    public MarkTeleportPage(MobWindow mob, TeleportWindow teleport)
    {
        this.mob = mob;
        this.teleport = teleport;
    }

    public void Draw()
    {
        UiKit.BeginTwoPane("##mt-pane", 150f);

        UiKit.PaneNav(() =>
        {
            UiKit.BeginNavList("##mt-nav", Sections.Length);

            for (var i = 0; i < Sections.Length; i++)
            {
                if (UiKit.SidebarItem(Sections[i], current == i))
                    current = i;
            }

            UiKit.EndNavList();
        });

        UiKit.PaneBody(() =>
        {
            ImGui.TextColored(UiKit.TextMuted, Hints[current]);
            ImGui.Spacing();

            switch (current)
            {
                case 0: mob.Draw(); break;
                case 1: teleport.Draw(); break;
            }
        });

        UiKit.EndTwoPane();
    }
}

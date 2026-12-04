using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace TreasureLedger.UI;

/// <summary>
/// 标签页容器：一个窗口 = 一排标签，**只此一层**。
///
/// ══════════════════════════════════════════════════════════════
/// 为什么不支持「页里再套标签」
///
/// 之前设置窗口是「配置 / 自动投掷 / …」一排标签，
/// 点进「配置」之后里面又开了一排「播报 / 物品 / 行为 / 维护」。
/// 结果屏幕上同时出现上下两排选择，下面那排长得像附属品，
/// 用户根本不会注意到 —— 这是明确的 UI 反模式。
///
/// 现在只接受 Action：谁想加一页，就把画这一页的方法交上来，
/// 全部平铺在同一排。页内的层级用 SectionHeader 表达，
/// 不再用第二排标签。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed class TabbedWindow : Window
{
    private readonly List<(string Title, Action Draw)> pages = new();

    /// <summary>当前选中的标签序号，供外部跳转用。</summary>
    private int selected = 0;

    /// <summary>下一帧要强制选中的标签，-1 表示不跳。</summary>
    private int jumpTo = -1;

    /// <summary>
    /// 每个标签页共用的一行工具区（右上角按钮等）。
    /// 在标签栏下方画出，**所有页都能看到**。
    ///
    /// 之前「设置」按钮是画在统计总览页内部的（StatsWindow.DrawTopBar），
    /// 切到「长期统计」页就没了 —— 而那一页恰恰是最需要跳去改设置的地方
    /// （清理历史、调整物品清单都在设置里）。
    /// 挪到窗口级别，三个页面都有。
    /// </summary>
    public Action? Toolbar { get; set; }

    public TabbedWindow(string windowName, Vector2 defaultSize, Vector2 minSize)
        : base(windowName)
    {
        // 明确允许缩放：不设置 NoResize，且给一个合理的下限。
        // 之前不能缩放的根因是没有设置 SizeConstraints 导致的默认行为异常，
        // 这里显式给出，并把下限放小，保证小窗也能用。
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = minSize,
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        Size = defaultSize;
        SizeCondition = ImGuiCond.FirstUseEver;

        // 允许调整大小、允许移动、允许折叠
        Flags = ImGuiWindowFlags.None;
    }

    /// <summary>加一页。</summary>
    public void Add(string title, Action draw) => pages.Add((title, draw));

    /// <summary>按标题跳到某一页（找不到就忽略）。</summary>
    public void JumpTo(string title)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            if (!string.Equals(pages[i].Title, title, StringComparison.Ordinal)) continue;
            jumpTo = i;
            return;
        }
    }

    public override void Draw()
    {
        if (pages.Count == 0) return;

        // ⚠️ 样式必须一直压到 EndTabItem 之后才能弹。
        //
        // 之前我把 PopStyleVar 放在 BeginTabBar 之后、BeginTabItem 之前 ——
        // 那时候 ImGui 计算标签宽度用的是**默认 FramePadding**，
        // 我设的 (20, 8) 根本没参与计算，所以标签算得比实际需要的窄，
        // 中文就又被截成「统计…」。
        //
        // 现在整个循环都在样式内，宽度计算才用的是我给的 padding。
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(16f, 8f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 6f));
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 4f);

        // FittingPolicyScroll：标签按内容宽度显示，放不下才出滚动条。
        // 默认的 ResizeDown 会「按可用宽度缩放标签」，空间富裕也会缩，是截断的另一半原因。
        const ImGuiTabBarFlags barFlags =
            ImGuiTabBarFlags.FittingPolicyScroll | ImGuiTabBarFlags.NoTooltip;

        var barOpen = ImGui.BeginTabBar("tabs-" + WindowName, barFlags);

        if (barOpen)
        {
            for (var i = 0; i < pages.Count; i++)
            {
                // 需要跳转的那一页，本帧强制选中
                var flags = i == jumpTo ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

                var open = ImGui.BeginTabItem(pages[i].Title, flags);

                if (i == jumpTo) jumpTo = -1;

                if (!open) continue;

                selected = i;
                ImGui.Spacing();
                pages[i].Draw();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        ImGui.PopStyleVar(3);

        // 工具区在标签栏下方，所有页面共用
        if (Toolbar is not null)
        {
            ImGui.Spacing();
            Toolbar();
            ImGui.Separator();
        }
    }
}

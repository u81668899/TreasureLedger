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

        // 标签栏样式：
        // FramePadding 给足，中文才有空间。
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(20f, 8f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 6f));

        // ⚠️ FittingPolicyScroll 是关键，不能省。
        //
        // ImGui 默认是 FittingPolicyResizeDown —— 标签栏会「按可用宽度缩放标签」，
        // 哪怕空间明明富裕，只要内部算出来的总宽超过一点点，
        // 它就统一把每个标签收窄，于是中文全变成「统计…」「播报与…」。
        // 之前两个版本都被这个坑到，还以为是标签太多。
        //
        // FittingPolicyScroll 的行为是：标签按内容宽度显示，放不下才出现滚动条。
        // 名字永远完整，代价只是极窄窗口时需要滚动。
        const ImGuiTabBarFlags barFlags =
            ImGuiTabBarFlags.FittingPolicyScroll | ImGuiTabBarFlags.NoTooltip;

        var barOpen = ImGui.BeginTabBar("tabs-" + WindowName, barFlags);
        ImGui.PopStyleVar(2);

        if (!barOpen) return;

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
}

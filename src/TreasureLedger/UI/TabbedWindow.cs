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
/// 全部平铺在同一排。页内的层级用 UiKit.BlockHeader 表达。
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
    /// 标题栏左侧文字（如「挖宝会计 · 设置」）。
    /// 画在窗口最顶端第一行。
    /// </summary>
    public string HeaderTitle { get; set; } = string.Empty;

    /// <summary>
    /// 顶栏右侧按钮的绘制回调。左对齐绘制即可 ——
    /// 定位由 <see cref="HeaderButtonWidth"/> 反推，保证永远贴右。
    /// </summary>
    public Action? HeaderButton { get; set; }

    /// <summary>右侧按钮组的总宽度（含间距），用于右对齐。</summary>
    public float HeaderButtonWidth { get; set; } = 0f;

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

        DrawHeaderRow();

        // ⚠️ 样式必须一直压到 EndTabItem 之后才能弹。
        //
        // 之前把 PopStyleVar 放在 BeginTabBar 之后、BeginTabItem 之前 ——
        // 那时 ImGui 算标签宽度用的是**默认 FramePadding**，
        // 我设的值根本没参与计算，标签算得比实际需要的窄，中文就又被截断。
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
    }

    /// <summary>
    /// 顶栏：左标题 + 右按钮，固定在窗口最上方。
    ///
    /// 关键点：位置只由**窗口宽度**决定，与当前标签、内容高度无关。
    /// 之前把按钮画在标签栏下方，切标签时按钮会跟着内容高度上下浮动。
    ///
    /// 右对齐的实现：光标先跳到一个由「右边缘 − 按钮宽度」算出的 X，
    /// 而不是用 SameLine 累加 —— 后者会被左侧文字长度影响。
    /// </summary>
    private void DrawHeaderRow()
    {
        if (HeaderTitle.Length == 0 && HeaderButton is null) return;

        // 整行只画一次，右侧按钮的 X 由「内容区右边缘 − 按钮宽度」直接算出。
        // 不用 SameLine + GetContentRegionAvail 的累加方式 ——
        // 那个值受左侧文字长度影响，标题长短一变按钮就会左右移动。
        var startX = ImGui.GetCursorPosX();
        var rightEdge = startX + ImGui.GetContentRegionAvail().X;

        // 左侧标题
        if (HeaderTitle.Length > 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.TextMuted, HeaderTitle);
        }

        // 右侧按钮
        if (HeaderButton is not null && HeaderButtonWidth > 0f)
        {
            var x = rightEdge - HeaderButtonWidth;
            // 只有空间够才右对齐，否则原地跟随，避免重叠
            if (x > ImGui.GetCursorPosX() + 8f)
            {
                ImGui.SameLine();
                ImGui.SetCursorPosX(x);
            }
            else
            {
                ImGui.SameLine();
            }

            HeaderButton();
        }

        // 固定高度的收尾，保证不同标签下这一行不抖
        ImGui.Dummy(new Vector2(0, 4f));
        ImGui.Separator();
        ImGui.Spacing();
    }
}

using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace TreasureLedger.UI;

/// <summary>
/// 统一的排版组件。
///
/// 为什么需要：之前每个设置页各写各的 Spacing/Separator/TextDisabled，
/// 结果有的地方空一行有的空三行，有的分组有标题有的没有，
/// 一整页看下来找不到重点 —— 视觉上就是「乱」。
///
/// 这里把「分组标题 + 说明 + 内容」定成一种固定的样子，全插件统一调用：
///
///   ▎发送频道
///     收到查询时，按这个频道回复
///     [内容…]
///
/// 左侧竖条 + 加粗标题给出视觉锚点，说明文字统一用暗色小字，
/// 组与组之间固定留白，不用再各自拍脑袋加 Spacing。
/// </summary>
public static class UiKit
{
    // 配色统一从这里取，别处不要再自己写 Vector4
    public static readonly Vector4 TextNormal = new(0.92f, 0.92f, 0.92f, 1f);
    public static readonly Vector4 TextMuted = new(0.62f, 0.62f, 0.65f, 1f);
    public static readonly Vector4 Accent = new(0.45f, 0.72f, 1f, 1f);
    public static readonly Vector4 Ok = new(0.45f, 0.85f, 0.5f, 1f);
    public static readonly Vector4 Warn = new(1f, 0.68f, 0.32f, 1f);
    public static readonly Vector4 Danger = new(0.9f, 0.4f, 0.4f, 1f);

    /// <summary>分组之间的垂直留白。</summary>
    public static void GroupGap() => ImGui.Dummy(new Vector2(0, 10));

    /// <summary>
    /// 开始一个分组：左侧竖条 + 加粗标题。
    /// 返回值不用管，配对调用 <see cref="EndSection"/> 即可。
    /// </summary>
    public static void SectionHeader(string title, string? hint = null)
    {
        var drawList = ImGui.GetWindowDrawList();
        var cursor = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();

        // 左侧 3px 竖条，给标题一个视觉锚点
        drawList.AddRectFilled(
            cursor,
            new Vector2(cursor.X + 3f, cursor.Y + lineH),
            ImGui.GetColorU32(Accent),
            1.5f);

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 10f);
        ImGui.TextColored(TextNormal, title);

        if (!string.IsNullOrEmpty(hint))
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 10f);
            ImGui.TextColored(TextMuted, hint);
        }

        ImGui.Spacing();
    }

    /// <summary>
    /// 一个标签内的大分区标题。
    ///
    /// 和 SectionHeader 的区别：这是「一页里第几块」的分界，
    /// 比 SectionHeader 更重 —— 有整行底色，一眼能看出这里换了个主题。
    /// 合并标签之后（把自动投掷和自动退出并成一页），靠它分段。
    /// </summary>
    public static void BlockHeader(string title, string? hint = null)
    {
        ImGui.Spacing();

        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var lineH = ImGui.GetTextLineHeightWithSpacing();
        var boxH = lineH + 12f;

        // 整行淡底色，让分区一眼可辨
        drawList.AddRectFilled(
            start,
            new Vector2(start.X + width, start.Y + boxH),
            ImGui.GetColorU32(new Vector4(Accent.X, Accent.Y, Accent.Z, 0.10f)),
            4f);
        drawList.AddRectFilled(
            start,
            new Vector2(start.X + 3f, start.Y + boxH),
            ImGui.GetColorU32(Accent),
            2f);

        ImGui.SetCursorScreenPos(new Vector2(start.X + 12f, start.Y + 6f));
        ImGui.TextColored(Accent, title);

        if (!string.IsNullOrEmpty(hint))
        {
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 10f);
            ImGui.TextColored(TextMuted, hint);
        }

        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + boxH));
        ImGui.Dummy(new Vector2(0, 6));
    }

    /// <summary>分组结束：留白 + 细分隔线。</summary>
    public static void EndSection(bool divider = true)
    {
        ImGui.Spacing();
        if (divider)
        {
            var p = ImGui.GetCursorScreenPos();
            var w = ImGui.GetContentRegionAvail().X;
            ImGui.GetWindowDrawList().AddLine(
                p, new Vector2(p.X + w, p.Y),
                ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.08f)), 1f);
            ImGui.Dummy(new Vector2(0, 6));
        }
    }

    /// <summary>暗色说明文字，自动换行。</summary>
    public static void Hint(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>和控件同行的暗色提示（用于解释当前开关的含义）。</summary>
    public static void InlineHint(string text)
    {
        ImGui.SameLine();
        ImGui.TextColored(TextMuted, text);
    }

    /// <summary>警示块：底色淡、文字醒目，用于「开了会有点危险」的开关。</summary>
    public static void Warning(string text)
    {
        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var pad = 8f;
        var width = ImGui.GetContentRegionAvail().X;

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - pad * 2);
        var textSize = ImGui.CalcTextSize(text, false, width - pad * 2);
        ImGui.PopTextWrapPos();

        var boxH = textSize.Y + pad * 2;

        drawList.AddRectFilled(
            start,
            new Vector2(start.X + width, start.Y + boxH),
            ImGui.GetColorU32(new Vector4(Warn.X, Warn.Y, Warn.Z, 0.12f)),
            4f);
        drawList.AddRectFilled(
            start,
            new Vector2(start.X + 3f, start.Y + boxH),
            ImGui.GetColorU32(Warn),
            2f);

        ImGui.SetCursorScreenPos(new Vector2(start.X + pad + 4f, start.Y + pad));
        ImGui.PushStyleColor(ImGuiCol.Text, Warn);
        ImGui.PushTextWrapPos(start.X + width - pad);
        ImGui.TextWrapped(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();

        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + boxH));
        ImGui.Dummy(new Vector2(0, 4));
    }

    /// <summary>状态行：左边标签，右边彩色状态值。</summary>
    public static void StatusRow(string label, string value, Vector4? color = null)
    {
        ImGui.TextColored(TextMuted, label);
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f);
        ImGui.TextColored(color ?? TextNormal, value);
    }

    /// <summary>主按钮：稍宽、强调色。</summary>
    public static bool PrimaryButton(string label, float width = 0f)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(Accent.X, Accent.Y, Accent.Z, 0.28f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(Accent.X, Accent.Y, Accent.Z, 0.45f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(Accent.X, Accent.Y, Accent.Z, 0.6f));

        var clicked = ImGui.Button(label, new Vector2(width, 0));

        ImGui.PopStyleColor(3);
        return clicked;
    }

    /// <summary>危险按钮：红底，用于删除/清空。</summary>
    public static bool DangerButton(string label, float width = 0f)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(Danger.X, Danger.Y, Danger.Z, 0.22f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(Danger.X, Danger.Y, Danger.Z, 0.38f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(Danger.X, Danger.Y, Danger.Z, 0.5f));

        var clicked = ImGui.Button(label, new Vector2(width, 0));

        ImGui.PopStyleColor(3);
        return clicked;
    }

    /// <summary>统一的二次确认弹窗。返回 true 表示点了确认。</summary>
    public static bool Confirm(string popupId, string title, string message, string? detail = null,
        string confirmLabel = "确认", string cancelLabel = "取消")
    {
        var confirmed = false;

        if (!ImGui.BeginPopupModal(popupId, ImGuiWindowFlags.AlwaysAutoResize)) return false;

        ImGui.TextColored(TextNormal, title);
        if (!string.IsNullOrEmpty(message)) Hint(message);
        if (!string.IsNullOrEmpty(detail)) Hint(detail);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (DangerButton(confirmLabel, 130))
        {
            confirmed = true;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button(cancelLabel, new Vector2(130, 0)))
            ImGui.CloseCurrentPopup();

        ImGui.EndPopup();
        return confirmed;
    }

    /// <summary>
    /// 带悬停说明的勾选框 —— 一行搞定，说明放进 tooltip。
    ///
    /// ══════════════════════════════════════════════════════════
    /// 为什么这样改
    ///
    /// 之前「自动重置」这一块占了三行：
    ///   ▎自动重置  开始新一趟时自动清零     ← 标题栏内联了一个说明
    ///   ☑ 加入小队 / 开招募时自动重置
    ///     省得每次都手动输入重置指令。      ← 又一行解释
    ///
    /// 同一个意思说了两遍，还为了一个勾选框吃掉三行高度，
    /// 界面看着很散。现在：
    ///   ☑ 自动重置    ← 一行
    /// 鼠标停留 1 秒弹出说明，需要时看得到，不需要时不占地方。
    /// ══════════════════════════════════════════════════════════
    /// </summary>
    /// <param name="label">勾选框文字，写短一点</param>
    /// <param name="value">当前值</param>
    /// <param name="tooltip">悬停 1 秒后显示的说明</param>
    /// <param name="hintBefore">勾选框右侧的极短补充（可选，尽量少用）</param>
    /// <returns>true 表示值被改了</returns>
    public static bool CheckboxWithTip(string label, ref bool value, string tooltip, string? hintBefore = null)
    {
        var changed = ImGui.Checkbox(label, ref value);

        // 勾选框本身的悬停
        var hoveredCheckbox = ImGui.IsItemHovered();

        var hoveredHint = false;

        if (!string.IsNullOrEmpty(hintBefore))
        {
            ImGui.SameLine();
            ImGui.TextColored(TextMuted, hintBefore);
            hoveredHint = ImGui.IsItemHovered();
        }

        // 悬停满 1 秒才弹，避免鼠标划过时到处闪
        if (hoveredCheckbox || hoveredHint)
            DelayedTooltip(label, tooltip);

        return changed;
    }

    // ── 悬停延迟 ──────────────────────────────────
    private static string lastTipKey = string.Empty;
    private static DateTime tipHoverStart = DateTime.MinValue;

    /// <summary>悬停满 1 秒才显示说明。</summary>
    private static void DelayedTooltip(string key, string text)
    {
        if (!string.Equals(lastTipKey, key, StringComparison.Ordinal))
        {
            lastTipKey = key;
            tipHoverStart = DateTime.Now;
        }

        if ((DateTime.Now - tipHoverStart).TotalMilliseconds < 1000) return;

        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(360f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    /// <summary>
    /// 选项行：勾选框 + 说明进 tooltip，一行结束。
    ///
    /// 这是设置页最常用的形态。label 只写动作本身
    /// （「自动重置」「仅在挖宝场景」），细节全塞 tooltip。
    /// </summary>
    public static bool Option(string label, ref bool value, string tooltip)
    {
        var changed = ImGui.Checkbox(label, ref value);
        if (ImGui.IsItemHovered())
            DelayedTooltip(label, tooltip);
        return changed;
    }

    /// <summary>
    /// 带说明的只读状态行，说明走 tooltip。
    /// </summary>
    public static void StatusRowTip(string label, string value, string tooltip, Vector4? color = null)
    {
        ImGui.TextColored(TextMuted, label);
        ImGui.SameLine();
        ImGui.TextColored(color ?? TextNormal, value);

        if (ImGui.IsItemHovered())
            DelayedTooltip(label + value, tooltip);
    }

    /// <summary>带悬停说明的按钮。</summary>
    public static bool ButtonWithTip(string label, string tooltip, float width = 0f,
        bool danger = false, Vector2? size = null)
    {
        var clicked = danger
            ? DangerButton(label, width)
            : ImGui.Button(label, size ?? new Vector2(width, 0));

        if (ImGui.IsItemHovered())
            DelayedTooltip(label, tooltip);

        return clicked;
    }

    /// <summary>
    /// 一行说明，悬停才展开完整版。
    /// 用于「短摘要必须常驻、详细解释可以藏」的场景。
    /// </summary>
    public static void HintTip(string shortText, string fullText)
    {
        ImGui.TextColored(TextMuted, shortText);

        if (ImGui.IsItemHovered())
            DelayedTooltip(shortText, fullText);
    }

    /// <summary>
    /// 「标签 + 输入框 + 可选按钮」一行。
    ///
    /// ⚠️ 对齐要点：标签必须 `AlignTextToFramePadding()`，
    /// 否则文字基线贴着行顶、输入框却是居中的，看着就是「字和框没对齐」。
    /// 这是 ImGui 里最常见的对齐坑。
    /// </summary>
    public static void DrawLabeledInput(string label, string id, ref string value, int maxLen,
        float width, string tooltip, Action onChanged,
        string? buttonLabel = null, Action? onButton = null)
    {
        const float labelWidth = 78f;   // 固定标签宽度，多行之间输入框左边缘对齐

        // 文字垂直居中到输入框基线
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextMuted, label);

        ImGui.SameLine();
        // 把输入框推到固定列位，标签长短不影响对齐
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, labelWidth - ImGui.CalcTextSize(label).X));

        ImGui.SetNextItemWidth(width);
        if (ImGui.InputText(id, ref value, maxLen))
            onChanged();

        if (ImGui.IsItemHovered())
            DelayedTooltip(label + id, tooltip);

        if (buttonLabel is not null && onButton is not null)
        {
            ImGui.SameLine();
            if (ImGui.Button($"{buttonLabel}##{id}", new Vector2(70, 0)))
                onButton();
        }
    }

    /// <summary>
    /// 「开关 + 可见性」组合行。
    ///
    /// 左边是功能开关，右边紧跟一个可见性小框：
    ///   勾选 → 仅自己
    ///   不勾 → 小队播报
    ///
    /// 这种「一个功能 + 一个紧随其后的范围框」在 BMR 里很常见
    /// （比如某个功能 + 「仅自己/全队」），比单独再开一节说明清楚得多。
    ///
    /// @param enabled 功能总开关
    /// @param localOnly 可见性：true = 仅自己，false = 小队播报
    /// @return 是否有任一项被改动
    /// </summary>
    public static bool OptionWithVisibility(string label, ref bool enabled, ref bool localOnly,
        string tooltip, string localLabel = "仅自己", string publicLabel = "小队播报",
        bool visibilitySupported = true)
    {
        var changed = ImGui.Checkbox(label, ref enabled);

        if (ImGui.IsItemHovered())
            DelayedTooltip(label, tooltip);

        ImGui.SameLine();

        // ── 不支持共享的项：不画勾选框，只留一句说明 ──
        //
        // 之前这里是「置灰的勾选框 + 仅自己（固定）」。
        // 但置灰的框看起来像坏了，用户会以为功能有问题。
        // 现在干脆不画框 —— 不给用户一个「能点但点不动」的控件。
        // 说明文字保持灰色，悬停能看到完整原因。
        if (!visibilitySupported)
        {
            ImGui.TextColored(TextMuted, "（始终仅自己）");

            if (ImGui.IsItemHovered())
                DelayedTooltip(label + "novis",
                    "头顶标记（攻击 1-8）没法共享给队友。\n\n"
                    + "游戏只为这类标记暴露了本地内存数组，\n"
                    + "没有发包给队友的接口 —— 这是游戏本身的限制，\n"
                    + "不是插件没做。\n\n"
                    + "地面标点（A/B/C/D）不受此限，可以选小队可见。");

            return changed;
        }

        // 功能关掉时，可见性选择没有意义，置灰但仍占位（避免布局跳动）
        ImGui.BeginDisabled(!enabled);

        // 用一个勾选框表达二选一：勾 = 仅自己
        var local = localOnly;
        if (ImGui.Checkbox($"##{label}visibility", ref local))
        {
            localOnly = local;
            changed = true;
        }

        if (ImGui.IsItemHovered())
        {
            DelayedTooltip(label + "vis",
                localOnly
                    ? "当前：仅自己可见。\n只在你的屏幕上显示，不给队友发包。"
                    : "当前：小队播报。\n队友也能看到这个标记。");
        }

        ImGui.SameLine();
        ImGui.TextColored(localOnly ? TextMuted : Warn,
            localOnly ? localLabel : publicLabel);

        ImGui.EndDisabled();

        return changed;
    }

    /// <summary>
    /// 物品列表容器。
    ///
    /// ⚠️ 不套 BeginChild —— 嵌套滚动是「内外两个滚动条」的根源。
    /// 内容直接排在页面里，滚动统一由外层窗口负责，
    /// 滚轮在哪都只滚一个东西，不会滚错层。
    /// </summary>
    public static void BeginItemList(string id) => ImGui.Spacing();

    public static void EndItemList() => ImGui.Spacing();

    /// <summary>空状态提示：居中一行暗字。</summary>
    public static void Empty(string text)
    {
        ImGui.Spacing();
        var avail = ImGui.GetContentRegionAvail().X;
        var w = ImGui.CalcTextSize(text).X;
        if (avail > w)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (avail - w) * 0.5f);
        ImGui.TextColored(TextMuted, text);
        ImGui.Spacing();
    }

    // ══════════════════════════════════════════════
    // 分栏导航（学 DR / BMR 的做法）
    // ══════════════════════════════════════════════

    /// <summary>
    /// 左侧目录 + 右侧内容的两栏布局。
    ///
    /// 为什么需要它：
    /// 内容一多，一路往下平铺就是「乱」—— 用户找不到东西，也看不出层次。
    /// DR 和 BMR 的做法都是「左边一列目录，右边只显示当前那一节」，
    /// 屏幕上永远只有一块内容，这是最省心的组织方式。
    ///
    /// 用法：
    /// <code>
    /// UiKit.BeginTwoPane("mypage", 150f);
    /// UiKit.PaneNav(() => {
    ///     if (UiKit.SidebarItem("第一项", cur == 0)) cur = 0;
    ///     if (UiKit.SidebarItem("第二项", cur == 1)) cur = 1;
    /// });
    /// UiKit.PaneBody(() => {
    ///     // 只画 cur 对应的内容
    /// });
    /// UiKit.EndTwoPane();
    /// </code>
    /// </summary>
    /// <summary>
    /// 左侧目录栏（分栏布局的起点）。
    ///
    /// 用 ImGui 的 table 做两栏，而不是两个 BeginChild 拼 ——
    /// 两个子窗口会互相抢「剩余高度」，导致同一窗口里的标签栏被顶出去
    /// （这个坑踩过两次）。table 的列高度由内容自己决定，不会抢空间。
    ///
    /// 用法：
    /// <code>
    /// UiKit.BeginTwoPane("mypage", 132f);
    /// UiKit.PaneNav(() => {
    ///     if (UiKit.SidebarItem("第一项", cur == 0)) cur = 0;
    /// });
    /// UiKit.PaneBody(() => {
    ///     // 画内容
    /// });
    /// UiKit.EndTwoPane();
    /// </code>
    /// </summary>
    public static void BeginTwoPane(string id, float navWidth = 132f)
    {
        ImGui.BeginTable(id, 2,
            ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoBordersInBody);

        ImGui.TableSetupColumn("nav", ImGuiTableColumnFlags.WidthFixed, navWidth);
        ImGui.TableSetupColumn("body", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableNextRow();
    }

    /// <summary>第一列：目录。</summary>
    public static void PaneNav(Action draw)
    {
        ImGui.TableNextColumn();
        draw();
    }

    /// <summary>第二列：内容。</summary>
    public static void PaneBody(Action draw)
    {
        ImGui.TableNextColumn();
        draw();
    }

    public static void EndTwoPane() => ImGui.EndTable();

    /// <summary>
    /// 目录项列表容器。
    ///
    /// ⚠️ 高度必须**算准**，少了就会出现滚动条。
    /// 之前调用方传 `项数 * 26 + 12` 这种拍脑袋的值，
    /// 而 SidebarItem 的真实高度是 `GetTextLineHeight() + 12`，
    /// 再加上每项之间的 ItemSpacing，两项就撑爆了 → 冒出滚动条。
    ///
    /// 现在统一用 <see cref="NavListHeight"/> 算，调用方不要再手估。
    /// </summary>
    public static void BeginNavList(string id, int itemCount)
    {
        // ⚠️ 必须显式禁用纵向滚动条。
        //
        // 即便算准了高度，浮点误差 / 不同字号下仍可能差一两像素，
        // ImGui 就会给一个滚动条，视觉上很脏（一个只有两项的列表还带滚动条）。
        // 目录项本来就是固定的几项，不需要滚动。
        ImGui.BeginChild(id, new Vector2(0, NavListHeight(itemCount)), true,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
    }

    /// <summary>
    /// 目录容器的准确高度：项数 × (行高 + 12) + 项间距 + 内边距。
    /// 多留 4px 余量，避免浮点误差导致最后一像素触发滚动条。
    /// </summary>
    public static float NavListHeight(int itemCount)
    {
        var lineH = ImGui.GetTextLineHeight() + 12f;
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        var padding = ImGui.GetStyle().WindowPadding.Y * 2f;

        return itemCount * (lineH + spacing) + padding + 4f;
    }

    public static void EndNavList() => ImGui.EndChild();

    /// <summary>
    /// 目录项。选中时左侧有强调色竖条 + 背景高亮。
    /// 返回 true 表示这一项被点了。
    /// </summary>
    public static bool SidebarItem(string label, bool selected)
    {
        var drawList = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var height = ImGui.GetTextLineHeight() + 12f;
        var width = ImGui.GetContentRegionAvail().X;
        var id = ImGui.GetID(label);

        // 整行可点区域
        ImGui.InvisibleButton($"##nav{label}", new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked();

        // 背景
        if (selected)
        {
            drawList.AddRectFilled(start, new Vector2(start.X + width, start.Y + height),
                ImGui.GetColorU32(new Vector4(Accent.X, Accent.Y, Accent.Z, 0.20f)), 4f);
            drawList.AddRectFilled(start, new Vector2(start.X + 3f, start.Y + height),
                ImGui.GetColorU32(Accent), 2f);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(start, new Vector2(start.X + width, start.Y + height),
                ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)), 4f);
        }

        // 文字
        var textPos = new Vector2(start.X + 12f, start.Y + (height - ImGui.GetTextLineHeight()) * 0.5f);
        drawList.AddText(textPos, ImGui.GetColorU32(selected ? Accent : TextNormal), label);

        return clicked;
    }


    /// <summary>
    /// 顶部搜索框（学 BMR 的 _searchText）。
    /// 返回当前输入，调用方自己过滤。
    /// </summary>
    public static string SearchBox(ref string text, string hint = "搜索…", float width = 200f)
    {
        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("##search", hint, ref text, 64);

        if (text.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("清除##clearsearch"))
                text = string.Empty;
        }

        return text;
    }
}

using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using TreasureLedger.Commands;
using TreasureLedger.Items;
using TreasureLedger.Ledger;
using TreasureLedger.Maps;
using TreasureLedger.Report;

namespace TreasureLedger.UI;

public sealed class ConfigWindow
{
    private readonly Configuration config;
    private readonly SessionLedger ledger;
    private readonly DungeonTracker tracker;
    private readonly ItemCatalog catalog;
    private readonly Action saveConfig;
    private readonly Action resetLedger;
    private readonly Action<string> sendToChat;
    /// <summary>旧「仅本地预览」开关的回调，界面上已不再暴露，仅保留签名兼容。</summary>
    private readonly Action<bool> setPreview;
    private readonly Action onDataChanged;
    private readonly Func<string> recruitTextProvider;
    private readonly Action<string> setRecruit;

    // 添加自定义物品的输入缓冲
    private string newItemId = string.Empty;
    private string newItemName = string.Empty;

    // 解析后的物品（名字或 ID 输入都会归一到这两个字段）
    private uint resolvedItemId;
    private string resolvedItemName = string.Empty;

    public ConfigWindow(
        Configuration config,
        SessionLedger ledger,
        DungeonTracker tracker,
        ItemCatalog catalog,
        Action saveConfig,
        Action resetLedger,
        Action<string> sendToChat,
        Action<bool> setPreview,
        Action onDataChanged,
        Func<string> recruitTextProvider,
        Action<string> setRecruit)

    {
        this.config = config;
        this.ledger = ledger;
        this.tracker = tracker;
        this.catalog = catalog;
        this.saveConfig = saveConfig;
        this.resetLedger = resetLedger;
        this.sendToChat = sendToChat;
        this.setPreview = setPreview;
        this.onDataChanged = onDataChanged;
        this.recruitTextProvider = recruitTextProvider;
        this.setRecruit = setRecruit;

    }

    /// <summary>
    /// 旧的单页入口，保留兼容。
    /// 现在设置页由外层 TabbedWindow 拆成四个标签，这里只画状态行。
    /// </summary>
    public void DrawBody()
    {
        DrawStatusLine();
        DrawBroadcast();
    }

    /// <summary>打开统计面板的回调（由插件注入，可为空）。</summary>
    public Action? OpenStats { get; set; }

    /// <summary>
    /// 只画顶部状态摘要。
    ///
    /// 注意：这里**不开标签栏**。设置页的四个标签由外层 TabbedWindow 平铺，
    /// 之前在这里再开一层「播报/物品/行为/维护」，屏幕上就出现上下两排选择，
    /// 下面那排看起来像附属品，非常容易漏看。现在只保留一排。
    /// </summary>
    public void DrawStatusLine()
    {
        // 当前状态摘要，一行说完，不占垂直空间
        var dg = tracker.CurrentDungeon;
        var zone = dg?.Name ?? "不在宝库";
        ImGui.TextColored(UiKit.TextMuted,
            $"{zone}　金币 {ledger.Gil:n0}　洞 {ledger.VaultCount}　图 {ledger.MapCount}　底 {ledger.BottomCount}");
    }

    /// <summary>顶栏「统计面板」按钮的固定宽度（供右对齐计算）。</summary>
    public const float StatsButtonWidth = 88f;

    /// <summary>
    /// 设置页顶栏右侧「统计面板」按钮。
    /// 由 TabbedWindow.HeaderButton 调用，画在窗口最顶部，位置固定。
    /// </summary>
    public void DrawHeaderStatsButton()
    {
        if (OpenStats is null) return;

        if (UiKit.PrimaryButton($"统计面板##open-stats", StatsButtonWidth))
            OpenStats();

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("回到统计面板（也可输入 /tl）");
    }

    // ══════════════════════════════════════════════
    // 播报：指令 + 频道 + 招募前缀
    // ══════════════════════════════════════════════

    /// <summary>
    /// 播报页：指令 + 频道 + 招募 + 重置时机。
    /// 重置时机併进来是因为它属于「什么时候播报」的一部分，
    /// 单独占一个标签太浪费。
    /// </summary>
    public void DrawBroadcast()
    {
        // 指令区：标题不再带内联说明，说明进各行的标签
        UiKit.BlockHeader("查询与重置");

        DrawCommandRow("查询指令", "##q",
            config.QueryCommand, v => config.QueryCommand = v,
            config.QueryCommandIsRegex, v => config.QueryCommandIsRegex = v);

        DrawCommandRow("重置指令", "##r",
            config.ResetCommand, v => config.ResetCommand = v,
            config.ResetCommandIsRegex, v => config.ResetCommandIsRegex = v);

        UiKit.BlockHeader("发送频道");
        ImGui.Spacing();
        DrawChannelsInline();

        // 招募内容：标题不再带说明，标签直接叫「招募内容」
        UiKit.BlockHeader("招募内容");

        var rc = recruitTextProvider();
        UiKit.DrawLabeledInput("招募内容", "##recruit", ref rc, 128, 320f,
            "打宝图前把招募贴进来，播报时一起带上。\n"
            + "队伍信息一眼能看到，不用来回翻聊天记录。",
            () => setRecruit(rc),
            "清空", () => setRecruit(string.Empty));

        // 自动重置：一行搞定，说明塞 tooltip
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var joinNotify = config.NotifyOnPartyJoin;
        if (UiKit.Option("进队时播报招募信息", ref joinNotify,
                "加入队伍时在聊天栏说一句：\n"
                + "· 加入了哪个招募\n"
                + "· 招募写的是什么\n"
                + "· 这队算不算挖宝队\n\n"
                + "挖宝队换人频繁，这一句能省掉回头翻招募板确认。"))
        {
            config.NotifyOnPartyJoin = joinNotify;
            saveConfig();
        }

        var join = config.ResetOnPartyJoin;
        if (UiKit.Option("自动重置", ref join,
                "加入小队 / 开招募时自动清零本次统计。\n省得每次都手动输入重置指令。"))
        {
            config.ResetOnPartyJoin = join;
            saveConfig();
        }
    }

    /// <summary>
    /// 频道选择（原「频道」页的全部内容）。
    /// 并入播报页 —— 频道本来就是「往哪发」，跟播报是一件事。
    /// </summary>
    private void DrawChannelsInline()
    {
        foreach (var c in Enum.GetValues<ReportChannel>())
        {
            var on = config.IsListenChannel(c);
            if (ImGui.Checkbox($"##ch{(int)c}", ref on))
            {
                config.SetListenChannel(c, on);
                saveConfig();
                onDataChanged();
            }
            ImGui.SameLine();
            ImGui.Text(Configuration.ChannelName(c));

            // 通讯贝要选序号
            if (c == ReportChannel.LinkshellLocal && config.IsListenChannel(c))
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(60);
                var idx = config.LocalLinkshellIndices.FirstOrDefault(1);
                if (ImGui.InputInt($"##ls{(int)c}", ref idx))
                {
                    config.LocalLinkshellIndices = new List<int> { Math.Clamp(idx, 1, 8) };
                    saveConfig();
                }
            }
            else if (c == ReportChannel.CrossWorldLinkshell && config.IsListenChannel(c))
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(60);
                var idx = config.CrossLinkshellIndices.FirstOrDefault(1);
                if (ImGui.InputInt($"##cwl{(int)c}", ref idx))
                {
                    config.CrossLinkshellIndices = new List<int> { Math.Clamp(idx, 1, 8) };
                    saveConfig();
                }
            }
            else
            {
                ImGui.SameLine();
            }
        }

        ImGui.Spacing();
        UiKit.HintTip("悄悄话只回给发消息的人",
            "悄悄话只回给发消息的那个人，不会群发。\n"
            + "自己发出去的消息会被忽略，避免自问自答或无限循环。");
    }

    /// <summary>请求外层标签栏跳到某一页（由插件注入）。</summary>
    public Action<string>? OnRequestPage { get; set; }

    // ══════════════════════════════════════════════
    // 维护：清历史 + 调试
    // ══════════════════════════════════════════════

    /// <summary>
    /// 维护页（开发者向）：历史数据 / 日志 / 特征码 / 调试。
    ///
    /// 「维护」和「调试」本来就是同一类东西（都是排查问题用的），
    /// 之前拆成两个标签，用户还要记住哪个功能在哪边。
    /// 现在合并成一页，用左侧目录分开。
    /// </summary>
    public void DrawMaintenance()
    {
        UiKit.BeginTwoPane("##maint-pane", 150f);

        UiKit.PaneNav(() =>
        {
            UiKit.BeginNavList("##maint-nav", NavItems.Length);

            for (var i = 0; i < NavItems.Length; i++)
            {
                if (UiKit.SidebarItem(NavItems[i], maintSection == i)) maintSection = i;
            }

            UiKit.EndNavList();
        });

        UiKit.PaneBody(() =>
        {
            switch (maintSection)
            {
                case 0: DrawHistorySection(); break;
                case 1: DrawLogSection(); break;
                case 2: DrawSignatureSection(); break;
                case 3: DrawDebugSection(); break;
            }
        });

        UiKit.EndTwoPane();
    }

    private static readonly string[] NavItems = { "历史数据", "日志与打印", "特征码", "调试工具" };

    private int maintSection = 0;

    /// <summary>
    /// 特征码区：从自动投掷页搬过来的。
    ///
    /// 这是「游戏更新后自救」用的开发者功能，普通用户永远不该碰，
    /// 放在自动投掷页里会把那页搅乱。搬到维护页正合适。
    /// </summary>
    private void DrawSignatureSection()
    {
        UiKit.BlockHeader("投掷函数特征码", "游戏大版本更新后自救用");

        UiKit.HintTip("内置特征码失效时可在这里填新的",
            "自动投掷靠特征码定位游戏的投掷函数。\n\n"
            + "游戏大版本更新后，若内置特征码对不上，\n"
            + "可以在这里填入社区提供的新特征码，不必等插件更新。\n\n"
            + "填错不会崩游戏 —— 预检失败只会禁用自动投掷。");

        if (SignatureHost is null)
        {
            UiKit.Hint("（未接入）");
            return;
        }

        SignatureHost();
    }

    /// <summary>特征码编辑区的绘制回调（由插件注入 AutoRollWindow 的实现）。</summary>
    public Action? SignatureHost { get; set; }

    /// <summary>调试工具区（原「调试」标签的内容）。</summary>
    private void DrawDebugSection()
    {
        if (DebugHost is null)
        {
            UiKit.Hint("（未接入）");
            return;
        }

        DebugHost();
    }

    /// <summary>调试页的绘制回调（由插件注入 DebugWindow.Draw）。</summary>
    public Action? DebugHost { get; set; }

    private void DrawHistorySection()
    {
        UiKit.BlockHeader("历史数据", "长期统计按月分卷存储");

        // 一行摘要常驻，路径和细节放 tooltip
        UiKit.HintTip("改了统计清单后，旧记录可能需要清理一次",
            "长期统计存在 pluginConfigs/TreasureLedger/history/ 下，一个月一个文件。\n\n"
            + "改了统计清单之后，旧记录里可能还留着现在不该统计的东西，\n"
            + "清理一次就对齐了。判定标准就是「统计清单」页的勾选状态。");

        ImGui.Spacing();
        if (UiKit.ButtonWithTip("清理历史里不符合当前口径的", (
                "从所有历史分卷里删除不符合当前勾选的物品条目，不可撤销。\n"
                + "只删不符合的，符合的一条不动。"), width: 250f, danger: true))
        {
            ImGui.OpenPopup("##confirm-purge");
        }

        DrawHistoryPurgePopup();

        if (purgeResult.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(UiKit.Ok, purgeResult);
        }
    }

    private void DrawLogSection()
    {
        UiKit.BlockHeader("日志与打印", "平时不用管，排查问题才用得上");

        var print = config.PrintLootLocally;
        if (UiKit.Option("掉落时在聊天栏打印", ref print,
                "每收到一条掉落就在聊天栏打一行，用于确认日志有没有正确抓到。"))
        {
            config.PrintLootLocally = print;
            saveConfig();
        }

        var probe = config.EnableLogProbe;
        if (UiKit.Option("记录 LogMessage 探针", ref probe,
                "把收到的每条系统消息写进 logprobe.tsv，\n用于校准日志 ID（比如下底 boss 用的是哪个）。"))
        {
            config.EnableLogProbe = probe;
            saveConfig();
        }
    }

    /// <summary>
    /// 指令输入行：输入框 + 正则开关 + 校验底色。
    /// 正则合法时输入框底色绿色，非法时红色。
    /// </summary>
    private void DrawCommandRow(
        string label,
        string idSuffix,
        string value,
        Action<string> setValue,
        bool isRegex,
        Action<bool> setRegex)
    {
        // 正则开关放在左侧
        var regex = isRegex;
        if (ImGui.Checkbox("正则" + idSuffix, ref regex))
        {
            setRegex(regex);
            saveConfig();
        }
        ImGui.SameLine();

        var state = ChatCommandListener.CheckPattern(value, isRegex);

        // 根据校验结果选底色
        var hasColor = false;
        if (state == CommandMatchState.Invalid)
        {
            ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.55f, 0.15f, 0.15f, 1f));
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.65f, 0.20f, 0.20f, 1f));
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(0.75f, 0.25f, 0.25f, 1f));
            hasColor = true;
        }
        else if (state == CommandMatchState.Valid && isRegex)
        {
            ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.15f, 0.45f, 0.20f, 1f));
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.20f, 0.55f, 0.25f, 1f));
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(0.25f, 0.65f, 0.30f, 1f));
            hasColor = true;
        }

        ImGui.SetNextItemWidth(240);
        var buf = value;
        if (ImGui.InputText(label + idSuffix, ref buf, 128))
        {
            setValue(buf);
            saveConfig();
        }

        if (hasColor) ImGui.PopStyleColor(3);

        // 非法时补一句说明
        if (state == CommandMatchState.Invalid)
        {
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "正则语法错误");
        }
    }

    /// <summary>
    /// 统计范围：白名单（只统计勾选的）/ 全部。
    /// 另提供一次性清理存量历史里不符合当前口径的记录。
    /// </summary>

    private string purgeResult = string.Empty;

    /// <summary>清理历史杂物的回调（由插件注入，返回统计）。</summary>
    public Func<(int Partitions, int Removed)?>? OnPurgeHistory { get; set; }

    /// <summary>清理历史的二次确认弹窗。</summary>
    private void DrawHistoryPurgePopup()
    {
        if (OnPurgeHistory is null) return;

        var ok = UiKit.Confirm(
            "##confirm-purge",
            "确认清理历史？",
            "会从所有历史分卷里删除不符合当前物品勾选的记录，不可撤销。",
            "判定标准就是「物品」页的勾选状态；符合的一条不动。",
            "确认清理");

        if (!ok) return;

        var stats = OnPurgeHistory();
        if (stats is not null)
            purgeResult = $"已清理 {stats.Value.Partitions} 个分卷，移除 {stats.Value.Removed} 条物品记录";
    }

    public void DrawItems()
    {
        UiKit.BlockHeader("统计清单", "勾选的才统计，没勾的不进账本");

        // 统计当前状态（说明放 tooltip，不占行）
        var total = TrackedItems.Builtin.Count + config.CustomItems.Count;
        var enabled = ReportFormatter.EffectiveItems(config, catalog)
            .Count(x => config.IsItemEnabled(x.ItemId));

        ImGui.Spacing();
        UiKit.StatusRowTip("已勾选", $"{enabled} / {total} 件",
            "宝图里掉的材料、宠物、家具都不在清单里，本来就不会被统计。\n"
            + "想加新的物品，用下面的表单自己补一条。",
            enabled > 0 ? UiKit.Ok : UiKit.Warn);

        ImGui.SameLine();
        if (ImGui.SmallButton("全选##selall"))
        {
            config.DisabledItemIds.Clear();
            saveConfig();
            onDataChanged();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("全不选##selnone"))
        {
            config.DisabledItemIds.Clear();
            config.DisabledItemIds.AddRange(TrackedItems.AllIds());
            saveConfig();
            onDataChanged();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // ⚠️ 不给固定高度、不套带边框的子窗口滚动区。
        // 之前是 BeginChild(0, -150) + 边框，结果是内层子窗口一个滚动条、
        // 外层窗口一个滚动条，滚轮经常滚错地方。
        // 现在列表直接排在页面里，滚动交给外层窗口统一处理。
        UI.UiKit.BeginItemList("tl-items");

        // 内置物品，按分类
        // 注意：折叠面板的 ID 必须固定，所以用 ### 而不是 ##。
        // ## 只是把后半段从显示里隐藏，整串仍然参与 ID 哈希；
        // ### 之后的字符串才完全决定 ID。
        foreach (var (tier, items) in TrackedItems.ByTier())
        {
            if (!ImGui.CollapsingHeader($"{Configuration.TierName(tier)}  ({items.Count})###tier{(int)tier}"))
                continue;

            DrawItemTable($"tier{(int)tier}", items, allowDelete: false);
        }

        // 用户自定义
        if (config.CustomItems.Count > 0)
        {
            if (ImGui.CollapsingHeader($"自己添加 ({config.CustomItems.Count})###custom"))
            {
                var customs = config.CustomItems
                    .Select(c => new TrackedItem(
                        c.ItemId,
                        catalog.GetName(c.ItemId) is { Length: > 0 } n ? n : $"#{c.ItemId}",
                        c.Display,
                        c.Tier,
                        UserAdded: true))
                    .ToList();

                DrawItemTable("custom", customs, allowDelete: true);
            }
        }

        UI.UiKit.EndItemList();

        // 添加表单
        ImGui.Separator();
        ImGui.TextDisabled("添加物品：输入物品名或物品 ID 都可以，会自动匹配另一个");

        ImGui.SetNextItemWidth(220);
        ImGui.InputText("物品名或ID", ref newItemId, 96);

        ImGui.SameLine();
        if (ImGui.SmallButton("查找"))
        {
            ResolveItemInput();
        }

        // 解析结果提示
        if (resolvedItemId != 0)
        {
            ImGui.TextDisabled($"→ #{resolvedItemId}  {resolvedItemName}");
        }
        else if (newItemId.Trim().Length > 0)
        {
            ImGui.TextDisabled("→ 未找到匹配物品");
        }

        ImGui.SetNextItemWidth(220);
        ImGui.InputText("统计显示名（留空=用游戏原名）", ref newItemName, 64);

        if (ImGui.Button("添加"))
        {
            AddResolvedItem();
        }

        ImGui.SameLine();
        if (ImGui.Button("清空"))
        {
            newItemId = string.Empty;
            newItemName = string.Empty;
            resolvedItemId = 0;
            resolvedItemName = string.Empty;
        }
    }

    /// <summary>
    /// 绘制物品表格：勾选 / 自定义名 / 游戏原名 / ID / 删除。
    /// </summary>
    private void DrawItemTable(string tableId, List<TrackedItem> items, bool allowDelete)
    {
        var cols = allowDelete ? 5 : 4;
        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.SizingStretchProp;

        if (!ImGui.BeginTable($"tl-itemtbl-{tableId}", cols, flags)) return;

        ImGui.TableSetupColumn("统计", ImGuiTableColumnFlags.WidthFixed, 40);
        ImGui.TableSetupColumn("自定义名", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("游戏原名", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("ID", ImGuiTableColumnFlags.WidthFixed, 70);
        if (allowDelete) ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 50);

        ImGui.TableHeadersRow();

        // 删除要延迟到表格画完后再执行，
        // 否则中途改集合会让 ImGui 的折叠状态错乱。
        uint toDelete = 0;

        foreach (var it in items)
        {
            ImGui.TableNextRow();
            ImGui.PushID((int)it.ItemId);

            // 1) 勾选
            ImGui.TableNextColumn();
            var enabled = config.IsItemEnabled(it.ItemId);
            if (ImGui.Checkbox("##chk", ref enabled))
            {
                config.ToggleItem(it.ItemId);
                saveConfig();
            }

            // 2) 自定义名（可编辑）
            ImGui.TableNextColumn();
            var display = GetDisplay(it.ItemId, it.UserAdded);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##disp", ref display, 64))
                SetDisplay(it.ItemId, display, it.UserAdded);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("留空则播报时用游戏原名");

            // 3) 游戏原名
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(it.FullName);

            // 4) ID
            ImGui.TableNextColumn();
            ImGui.TextDisabled(it.ItemId.ToString());

            // 5) 删除（仅自己添加的）
            if (allowDelete)
            {
                ImGui.TableNextColumn();
                if (ImGui.SmallButton("删除##del"))
                    toDelete = it.ItemId;
            }

            ImGui.PopID();
        }

        ImGui.EndTable();

        // 表格画完再删，下一帧自然显示新数据
        if (toDelete != 0)
        {
            config.CustomItems.RemoveAll(x => x.ItemId == toDelete);
            config.DisabledItemIds.Remove(toDelete);
            saveConfig();
            onDataChanged();
        }
    }

    /// <summary>取某物品当前的自定义显示名。</summary>
    private string GetDisplay(uint itemId, bool userAdded)
    {
        if (userAdded)
        {
            var c = config.CustomItems.FirstOrDefault(x => x.ItemId == itemId);
            return c?.Display ?? string.Empty;
        }

        var builtin = TrackedItems.FindBuiltin(itemId);
        return builtin?.Display ?? string.Empty;
    }

    /// <summary>设置自定义显示名。空的就当作「用游戏原名」。</summary>
    private void SetDisplay(uint itemId, string display, bool userAdded)
    {
        var t = (display ?? string.Empty).Trim();

        if (userAdded)
        {
            var c = config.CustomItems.FirstOrDefault(x => x.ItemId == itemId);
            if (c is null) return;
            c.Display = t;
            saveConfig();
            return;
        }

        // 内置物品：把自定义名存进 CustomDisplay 覆盖表
        config.BuiltinDisplayOverrides.TryGetValue(itemId, out var old);
        if (t.Length == 0)
        {
            if (config.BuiltinDisplayOverrides.ContainsKey(itemId))
            {
                config.BuiltinDisplayOverrides.Remove(itemId);
                saveConfig();
            }
        }
        else if (old != t)
        {
            config.BuiltinDisplayOverrides[itemId] = t;
            saveConfig();
        }
    }

    /// <summary>把输入框内容解析成物品 ID（支持名字或 ID 两种输入）。</summary>
    private void ResolveItemInput()
    {
        resolvedItemId = 0;
        resolvedItemName = string.Empty;

        var input = newItemId.Trim();
        if (input.Length == 0) return;

        // 输入是纯数字 → 当 ID 查名字
        if (uint.TryParse(input, out var id) && id > 0)
        {
            var name = catalog.GetName(id);
            if (name.Length > 0)
            {
                resolvedItemId = id;
                resolvedItemName = name;
                return;
            }
        }

        // 否则当名字查 ID
        var found = catalog.FindByName(input);
        if (found is not null)
        {
            resolvedItemId = found.Value.ItemId;
            resolvedItemName = found.Value.Name;
        }
    }

    private void AddResolvedItem()
    {
        if (resolvedItemId == 0)
            ResolveItemInput();

        if (resolvedItemId == 0) return;
        if (config.CustomItems.Any(x => x.ItemId == resolvedItemId)) return;
        if (TrackedItems.FindBuiltin(resolvedItemId) is not null) return;

        config.CustomItems.Add(new CustomItem
        {
            ItemId = resolvedItemId,
            Display = newItemName.Trim(),   // 留空则播报时回退到游戏原名
            Tier = MapTier.G17G18,          // 自己添加的统一归「自己添加」组，不用分类
            UserAdded = true,
        });

        saveConfig();

        newItemId = string.Empty;
        newItemName = string.Empty;
        resolvedItemId = 0;
        resolvedItemName = string.Empty;
    }

}

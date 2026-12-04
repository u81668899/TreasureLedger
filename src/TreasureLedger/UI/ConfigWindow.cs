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

    public void DrawBody()
    {
        DrawHeader();

        if (!ImGui.BeginTabBar("tl-tabs")) return;

        // 四个标签，按「用户实际会问的问题」分组，
        // 而不是按代码模块分组。每页内部的区块顺序 =
        // 常用在上、危险/调试在下。
        // SetSelected 让「去物品页调整」按钮能真的跳过去。
        var flags = goItemTabRequested ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

        if (ImGui.BeginTabItem("播报")) { DrawBroadcast(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("物品", flags))
        {
            goItemTabRequested = false;
            DrawItems();
            ImGui.EndTabItem();
        }
        // 切到物品页后立刻复位，不然每次重绘都会强制选中这一页
        if (goItemTabRequested) goItemTabRequested = false;

        if (ImGui.BeginTabItem("行为")) { DrawBehavior(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("维护")) { DrawMaintenance(); ImGui.EndTabItem(); }

        ImGui.EndTabBar();
    }

    /// <summary>打开统计面板的回调（由插件注入，可为空）。</summary>
    public Action? OpenStats { get; set; }

    private void DrawHeader()
    {
        // 右上角「统计面板」按钮：设置页也要能一键回统计
        if (OpenStats is not null)
        {
            const string label = "统计面板";
            var w = MathF.Max(ImGui.CalcTextSize(label).X + 20f, 84f);
            var avail = ImGui.GetContentRegionAvail().X;
            if (avail > w + 60f)
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - w);

            if (UiKit.PrimaryButton($"{label}##open-stats", w))
                OpenStats();

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("回到统计面板（也可输入 /tl）");
        }

        // 当前状态摘要，一行之内说完，不占垂直空间
        var dg = tracker.CurrentDungeon;
        var zone = dg?.Name ?? "不在宝库";
        ImGui.TextColored(UiKit.TextMuted,
            $"{zone}　金币 {ledger.Gil:n0}　洞 {ledger.VaultCount}　图 {ledger.MapCount}　底 {ledger.BottomCount}");
    }

    // ══════════════════════════════════════════════
    // 播报：指令 + 频道 + 招募前缀
    // ══════════════════════════════════════════════

    private void DrawBroadcast()
    {
        UiKit.SectionHeader("查询与重置指令", "在聊天栏输入，哪个频道发的就回哪个频道");
        UiKit.Hint("担心别人记不住，可以用正则一次性覆盖多种写法。");

        DrawCommandRow("查询", "##q",
            config.QueryCommand, v => config.QueryCommand = v,
            config.QueryCommandIsRegex, v => config.QueryCommandIsRegex = v);

        DrawCommandRow("重置", "##r",
            config.ResetCommand, v => config.ResetCommand = v,
            config.ResetCommandIsRegex, v => config.ResetCommandIsRegex = v);

        UiKit.EndSection();

        UiKit.SectionHeader("发送频道");

        var preview = config.ChannelPreviewOnly;
        if (ImGui.Checkbox("仅本地预览，不真的发到频道", ref preview))
        {
            config.ChannelPreviewOnly = preview;
            setPreview(preview);
            saveConfig();
        }

        if (config.ChannelPreviewOnly)
            UiKit.Hint("输出只显示在你自己的聊天栏，前面会标明本该发到哪个频道。");
        else
            UiKit.Warning("已启用真实频道发送。先用小队频道试一次，确认正常再用于挖宝队。");

        ImGui.Spacing();

        // 频道多选 + 通讯贝序号，放一起，不再另开一页
        DrawChannelsInline();

        UiKit.EndSection();

        UiKit.SectionHeader("招募内容", "会跟着统计一起播报");
        UiKit.Hint("打宝图前把招募贴进来，队伍信息一眼能看到，不用来回翻聊天记录。");

        var rc = recruitTextProvider();
        ImGui.SetNextItemWidth(-90);
        if (ImGui.InputText("##recruit", ref rc, 128))
            setRecruit(rc);

        ImGui.SameLine();
        if (ImGui.Button("清空##rc", new Vector2(80, 0)))
            setRecruit(string.Empty);

        UiKit.EndSection(false);
    }

    /// <summary>
    /// 频道选择（原「频道」页的全部内容）。
    /// 并入播报页 —— 频道本来就是「往哪发」，跟播报是一件事。
    /// </summary>
    private void DrawChannelsInline()
    {
        ImGui.TextColored(UiKit.TextMuted, "响应哪些频道：");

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
        UiKit.Hint("悄悄话只回给发消息的人，不会群发；自己发的消息会被忽略，避免自问自答。");
    }

    // ══════════════════════════════════════════════
    // 行为：重置时机 + 掉落范围
    // ══════════════════════════════════════════════

    private void DrawBehavior()
    {
        UiKit.SectionHeader("自动重置");
        UiKit.Hint("开始新一趟时自动清零，省得每次都手动输入重置指令。");

        var join = config.ResetOnPartyJoin;
        if (ImGui.Checkbox("加入小队 / 开招募时自动重置", ref join))
        {
            config.ResetOnPartyJoin = join;
            saveConfig();
        }

        UiKit.EndSection();

        UiKit.SectionHeader("统计范围", "只统计「物品」页勾选的物品");
        UiKit.Hint("勾选状态决定一切：没勾的不进账本、不出现在播报里、"
                   + "也不出现在长期统计里。清单外的掉落（宝图材料、宠物、家具）一概不记。");
        UiKit.Hint("HQ 物品在任何情况下都不统计 —— 挖宝掉的 HQ 材料半成品没有记账意义。");

        var enabled = ReportFormatter.EffectiveItems(config, catalog)
            .Count(x => config.IsItemEnabled(x.ItemId));
        var total = ReportFormatter.EffectiveItems(config, catalog).Count;

        ImGui.Spacing();
        UiKit.StatusRow("当前勾选：", $"{enabled} / {total} 件",
            enabled > 0 ? UiKit.Ok : UiKit.Warn);

        ImGui.SameLine();
        if (ImGui.SmallButton("去物品页调整##golist"))
        {
            // 只是提示位置，不强行切标签
            goItemTabRequested = true;
        }

        UiKit.EndSection(false);
    }

    /// <summary>点了「去物品页」——由 DrawBody 在下一帧切过去。</summary>
    private bool goItemTabRequested;

    // ══════════════════════════════════════════════
    // 维护：清历史 + 调试
    // ══════════════════════════════════════════════

    private void DrawMaintenance()
    {
        UiKit.SectionHeader("历史数据");
        UiKit.Hint("长期统计是按月分卷存的。改了物品清单之后，旧记录里可能还留着"
                   + "现在不该统计的东西，点下面清理一次就对齐了。");

        ImGui.Spacing();
        if (UiKit.DangerButton("清理历史里不符合当前口径的", 240))
            ImGui.OpenPopup("##confirm-purge");

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("按「物品」页的勾选状态判定，符合的一条不动");

        DrawHistoryPurgePopup();

        if (purgeResult.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(UiKit.Ok, purgeResult);
        }

        UiKit.EndSection();

        UiKit.SectionHeader("调试");
        UiKit.Hint("平时不用管，排查问题才用得上。");

        var print = config.PrintLootLocally;
        if (ImGui.Checkbox("掉落时在聊天栏打印", ref print))
        {
            config.PrintLootLocally = print;
            saveConfig();
        }

        var probe = config.EnableLogProbe;
        if (ImGui.Checkbox("记录 LogMessage 探针", ref probe))
        {
            config.EnableLogProbe = probe;
            saveConfig();
        }

        UiKit.EndSection(false);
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

    private void DrawItems()
    {
        UiKit.SectionHeader("统计清单", "勾选的才统计，没勾的不进账本");
        UiKit.Hint("宝图里掉的材料、宠物、家具都不在清单里，本来就不会被统计。"
                   + "想加新的物品，用下面的表单自己补一条。");

        // 统计当前状态
        var total = TrackedItems.Builtin.Count + config.CustomItems.Count;
        var enabled = ReportFormatter.EffectiveItems(config, catalog)
            .Count(x => config.IsItemEnabled(x.ItemId));

        ImGui.Spacing();
        UiKit.StatusRow("已勾选", $"{enabled} / {total} 件", enabled > 0 ? UiKit.Ok : UiKit.Warn);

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

        if (!ImGui.BeginChild("tl-items", new Vector2(0, -150), true)) return;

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

        ImGui.EndChild();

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

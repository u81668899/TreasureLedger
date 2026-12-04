using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TreasureLedger.Items;
using TreasureLedger.Ledger;
using TreasureLedger.Maps;
using TreasureLedger.Report;

namespace TreasureLedger.UI;

/// <summary>
/// 统计总览页（/tl）。
///
/// 定位：**只读的看板**。打开就能看到本次挖宝的战果，
/// 不放任何设置项 —— 设置全在 /tlcfg 那边。
///
/// 为什么拆开：
/// 原来 /xlplugins 或者图标点开直接就是「指令/频道/物品」这些设置，
/// 想看一眼今天挖了多少东西，得先在设置里翻半天，观感也不像个体面的插件。
/// </summary>
public sealed class StatsWindow
{
    private readonly Configuration config;
    private readonly SessionLedger ledger;
    private readonly DungeonTracker tracker;
    private readonly ItemCatalog catalog;
    private readonly Action resetLedger;
    private readonly Action<string> sendToChat;
    private readonly Func<HistoryWindow> historyProvider;
    private readonly TreasureContext? treasureContext;
    private readonly Func<string>? mobSummaryProvider;

    /// <summary>打开设置面板的回调（由插件注入）。</summary>
    private readonly Action? openSettings;

    public StatsWindow(
        Configuration config,
        SessionLedger ledger,
        DungeonTracker tracker,
        ItemCatalog catalog,
        Action resetLedger,
        Action<string> sendToChat,
        Func<HistoryWindow> historyProvider,
        TreasureContext? treasureContext = null,
        Func<string>? mobSummaryProvider = null,
        Action? openSettings = null)
    {
        this.config = config;
        this.ledger = ledger;
        this.tracker = tracker;
        this.catalog = catalog;
        this.resetLedger = resetLedger;
        this.sendToChat = sendToChat;
        this.historyProvider = historyProvider;
        this.treasureContext = treasureContext;
        this.mobSummaryProvider = mobSummaryProvider;
        this.openSettings = openSettings;
    }

    public void Draw()
    {
        DrawTopBar();
        ImGui.Separator();

        if (!ImGui.BeginTabBar("tl-stats-tabs")) return;

        if (ImGui.BeginTabItem("本次统计")) { DrawSession(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("掉落明细")) { DrawLoot(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("长期统计")) { historyProvider().Draw(); ImGui.EndTabItem(); }

        ImGui.EndTabBar();
    }

    /// <summary>
    /// 顶部工具条：常驻的「设置」入口。
    ///
    /// 为什么要有：/tlcfg 不是谁都记得住（尤其是隔几周才用一次的人），
    /// 让人为了改个频道去查文档、或者去翻 /xlplugins 列表，都很不体面。
    /// 所以把设置按钮固定摆在统计页右上角，按钮上直接写着指令，看两次就记住了。
    /// </summary>
    private void DrawTopBar()
    {
        var label = "⚙ 设置";
        var cmdHint = "/tlcfg";

        // 右对齐
        var textWidth = ImGui.CalcTextSize(label).X;
        var avail = ImGui.GetContentRegionAvail().X;
        var buttonWidth = MathF.Max(textWidth + 16f, 72f);

        if (avail > buttonWidth + 40f)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - buttonWidth);

        if (openSettings is not null)
        {
            if (ImGui.Button($"{label}##open-cfg", new Vector2(buttonWidth, 0)))
                openSettings();

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"打开设置面板（也可输入 {cmdHint}）");
        }

        // 按钮旁边常驻指令提示，避免「必须记住」这件事
        ImGui.SameLine();
        ImGui.TextDisabled(cmdHint);
    }

    // ── 本次统计 ────────────────────────────────────

    private void DrawSession()
    {
        DrawWhereAmI();
        ImGui.Separator();

        // 计数卡片
        DrawCounters();
        ImGui.Separator();

        DrawActions();
        ImGui.Separator();

        DrawShrineTiers();
        DrawMobs();
    }

    /// <summary>我在哪 / 是不是挖宝场景。</summary>
    private void DrawWhereAmI()
    {
        var dg = tracker.CurrentDungeon;

        if (dg is not null)
        {
            ImGui.TextColored(UiKit.Ok, $"📍 {dg.Name}");
            ImGui.SameLine();
            ImGui.TextColored(UiKit.TextMuted, $"第 {ledger.CurrentRun?.MaxFloor ?? 0} 层");
        }
        else
        {
            ImGui.TextColored(UiKit.TextMuted, "📍 不在宝库");
        }

        // 野外判定说明 —— 让用户知道自动投掷到底会不会生效
        if (treasureContext is not null && config.AutoRoll.OnlyInTreasureContext)
        {
            var inDungeon = dg is not null;
            var ok = treasureContext.IsTreasureContext(inDungeon, config.AutoRoll.TreasureContextMinutes);

            if (ok)
            {
                ImGui.TextColored(UiKit.Ok, $"　 自动投掷：{treasureContext.LastVerdict}");
            }
            else
            {
                ImGui.TextColored(UiKit.TextMuted, $"　 自动投掷：{treasureContext.LastVerdict}");
            }

            if (treasureContext.WildZonesReady)
            {
                ImGui.SameLine();
                ImGui.TextColored(UiKit.TextMuted, $"　野外宝图 {treasureContext.WildZoneCount} 张");

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("当前地图：" + (treasureContext.CurrentZoneName.Length > 0
                        ? treasureContext.CurrentZoneName
                        : $"TT={tracker.CurrentTerritory}"));
            }
        }
    }

    /// <summary>四个核心计数。</summary>
    private void DrawCounters()
    {
        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame;
        if (!ImGui.BeginTable("tl-counters", 4, flags)) return;

        void Cell(string label, string value, Vector4 color)
        {
            ImGui.TableNextColumn();
            ImGui.TextColored(UiKit.TextMuted, label);
            ImGui.TextColored(color, value);
        }

        Cell("金币", $"{ledger.Gil:n0}", new Vector4(1f, 0.84f, 0.3f, 1f));
        Cell("洞数", ledger.VaultCount.ToString(), UiKit.TextNormal);
        Cell("地图数", ledger.MapCount.ToString(), UiKit.TextNormal);
        Cell("底数", ledger.BottomCount.ToString(), UiKit.TextNormal);

        ImGui.EndTable();

        if (!ImGui.BeginTable("tl-counters2", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame))
            return;

        Cell("掉落件数", ledger.TotalItems.ToString(), UiKit.TextNormal);
        Cell("最深楼层", (ledger.CurrentRun?.MaxFloor ?? 0).ToString(), UiKit.TextNormal);
        Cell("开箱数", (ledger.CurrentRun?.TotalChests ?? 0).ToString(), UiKit.TextNormal);

        ImGui.EndTable();
    }

    private void DrawActions()
    {
        if (UiKit.PrimaryButton("播报到聊天栏##stats", 130))
        {
            foreach (var line in ReportFormatter.BuildFullReport(
                         ledger, config, string.Empty, catalog, mobSummaryProvider?.Invoke()))
            {
                sendToChat(line);
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("复制##copy", new Vector2(70, 0)))
        {
            var text = string.Join(Environment.NewLine,
                ReportFormatter.BuildFullReport(ledger, config, string.Empty, catalog, mobSummaryProvider?.Invoke()));
            ImGui.SetClipboardText(text);
        }

        ImGui.SameLine();
        if (UiKit.DangerButton("重置本次", 90))
            ImGui.OpenPopup("##confirm-reset");

        // 危险操作要确认，避免手滑清掉一趟的战果
        if (UiKit.Confirm("##confirm-reset", "确认清空本次统计？",
                "清空后不可恢复。", null, "确认重置"))
        {
            resetLedger();
        }

        ImGui.SameLine();
        ImGui.TextColored(UiKit.TextMuted, $"聊天查询：/{config.QueryCommand}");
    }

    private void DrawShrineTiers()
    {
        if (ledger.ShrineTiers.Count == 0) return;

        ImGui.TextDisabled("神殿分级");
        var dream = ledger.UsesDreamNaming;

        foreach (var (tier, count) in ledger.ShrineTiers.OrderBy(x => x.Key))
        {
            var name = tier switch
            {
                ShrineTier.High => dream ? "大梦" : "上级",
                ShrineTier.Middle => dream ? "中梦" : "中级",
                ShrineTier.Low => dream ? "终梦" : "下级",
                _ => tier.ToString(),
            };
            ImGui.Text($"　{name}：{count}");
        }

        ImGui.Separator();
    }

    private void DrawMobs()
    {
        var summary = mobSummaryProvider?.Invoke();
        if (string.IsNullOrEmpty(summary)) return;

        ImGui.TextDisabled("小怪");
        ImGui.TextWrapped("　" + summary);
    }

    // ── 掉落明细 ────────────────────────────────────

    private void DrawLoot()
    {
        if (ledger.ItemCounts.Count == 0)
        {
            UiKit.Empty("本次还没有掉落记录 —— 进宝库或打宝图怪后会自动累计");
            return;
        }

        ImGui.TextColored(UiKit.TextMuted,
            $"共 {ledger.ItemCounts.Count} 种物品，{ledger.TotalItems} 件");

        ImGui.SetNextItemWidth(160);
        ImGui.InputTextWithHint("##lootfilter", "过滤名字/ID", ref lootFilter, 64);

        ImGui.Spacing();

        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp
                    | ImGuiTableFlags.Sortable;

        if (!ImGui.BeginTable("tl-loot", 5, flags, new Vector2(0, 0))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch, 3f);
        ImGui.TableSetupColumn("数量", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.PreferSortDescending, 60);
        ImGui.TableSetupColumn("小怪", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableSetupColumn("宝箱", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableSetupColumn("投掷", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableHeadersRow();

        var rows = new List<(uint Id, string Name, int Total, int Monster, int Chest, int Roll)>();

        foreach (var kv in ledger.ItemCounts)
        {
            var id = kv.Key;
            var name = catalog.GetName(id);
            if (name.Length == 0) name = $"#{id}";

            // 统一走 ShouldTrack：物品页取消勾选的东西这里也不出现
            if (!config.ShouldTrack(id, name)) continue;

            if (lootFilter.Length > 0
                && !name.Contains(lootFilter, StringComparison.OrdinalIgnoreCase)
                && !id.ToString().Contains(lootFilter, StringComparison.Ordinal))
                continue;

            var bySrc = ledger.ItemBySource.GetValueOrDefault(id);
            var monster = bySrc?.GetValueOrDefault(Loot.LootSource.Monster) ?? 0;
            var chest = bySrc?.GetValueOrDefault(Loot.LootSource.Chest) ?? 0;
            var roll = bySrc?.GetValueOrDefault(Loot.LootSource.Roll) ?? 0;

            rows.Add((id, name, kv.Value, monster, chest, roll));
        }

        // 排序
        var sort = ImGui.TableGetSortSpecs();
        if (sort.SpecsCount > 0)
        {
            var spec = sort.Specs[0];
            var desc = spec.SortDirection == ImGuiSortDirection.Descending;
            rows = spec.ColumnIndex switch
            {
                1 => desc ? rows.OrderByDescending(r => r.Total).ToList()
                          : rows.OrderBy(r => r.Total).ToList(),
                _ => desc ? rows.OrderByDescending(r => r.Name, StringComparer.Ordinal).ToList()
                          : rows.OrderBy(r => r.Name, StringComparer.Ordinal).ToList(),
            };
        }
        else
        {
            rows = rows.OrderByDescending(r => r.Total).ToList();
        }

        foreach (var r in rows)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.Name);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(r.Total.ToString());

            ImGui.TableNextColumn();
            if (r.Monster > 0) ImGui.TextDisabled(r.Monster.ToString()); else ImGui.TextDisabled("—");

            ImGui.TableNextColumn();
            if (r.Chest > 0) ImGui.TextDisabled(r.Chest.ToString()); else ImGui.TextDisabled("—");

            ImGui.TableNextColumn();
            if (r.Roll > 0) ImGui.TextDisabled(r.Roll.ToString()); else ImGui.TextDisabled("—");
        }

        ImGui.EndTable();
    }

    private string lootFilter = string.Empty;
}

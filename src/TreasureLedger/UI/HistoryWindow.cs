using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TreasureLedger.Items;
using TreasureLedger.Storage;

namespace TreasureLedger.UI;

/// <summary>长期统计表格。</summary>
public sealed class HistoryWindow
{
    private readonly HistoryStore store;
    private readonly Configuration config;
    private readonly ItemCatalog catalog;

    private TimeRange currentRange = TimeRange.ThisMonth;
    private bool showAggregate = false;
    private bool byWeek = false;

    private List<RunRecord>? cachedRecords;
    private TimeRange cachedRange = (TimeRange)(-1);
    private DateTime cachedAt = DateTime.MinValue;

    // 物品明细显示开关
    private bool showItemDetail = true;

    public HistoryWindow(HistoryStore store, Configuration config, ItemCatalog catalog)
    {
        this.store = store;
        this.config = config;
        this.catalog = catalog;
    }

    /// <summary>数据变更后让缓存失效。</summary>
    public void Invalidate()
    {
        cachedRecords = null;
        cachedRange = (TimeRange)(-1);
    }

    public void Draw()
    {
        DrawRangeBar();
        ImGui.Separator();

        var records = GetRecords();

        DrawViewToggle();

        if (records.Count == 0)
        {
            ImGui.TextDisabled("这个时间段还没有记录。");
            return;
        }

        if (showAggregate) DrawAggregateTable(records);
        else DrawRunTable(records);
    }

    private void DrawRangeBar()
    {
        ImGui.TextDisabled("时间范围");

        var ranges = new (TimeRange Range, string Label)[]
        {
            (TimeRange.Last24Hours, "24小时"),
            (TimeRange.Today, "今天"),
            (TimeRange.Last3Days, "3天"),
            (TimeRange.ThisWeek, "本周"),
            (TimeRange.ThisMonth, "本月"),
            (TimeRange.ThisQuarter, "本季度"),
            (TimeRange.Last6Months, "半年"),
            (TimeRange.ThisYear, "今年"),
            (TimeRange.All, "全部"),
        };

        for (var i = 0; i < ranges.Length; i++)
        {
            var (range, label) = ranges[i];
            var selected = currentRange == range;

            if (selected) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.3f, 0.5f, 0.8f, 1f));
            if (ImGui.Button(label)) currentRange = range;
            if (selected) ImGui.PopStyleColor();

            if (i < ranges.Length - 1) ImGui.SameLine();
        }
    }

    private void DrawViewToggle()
    {
        ImGui.Spacing();

        if (ImGui.RadioButton("按行程", !showAggregate)) showAggregate = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("按时间段", showAggregate)) showAggregate = true;

        if (showAggregate)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            if (ImGui.BeginCombo("##agg", byWeek ? "按周" : "按天"))
            {
                if (ImGui.Selectable("按天", !byWeek)) byWeek = false;
                if (ImGui.Selectable("按周", byWeek)) byWeek = true;
                ImGui.EndCombo();
            }
        }

        ImGui.SameLine();
        ImGui.Checkbox("显示物品明细", ref showItemDetail);

        ImGui.Spacing();
    }

    private List<RunRecord> GetRecords()
    {
        // 5 秒内同范围不重复读盘
        if (cachedRecords is not null
            && cachedRange == currentRange
            && (DateTime.Now - cachedAt).TotalSeconds < 5)
        {
            return cachedRecords;
        }

        cachedRecords = store.Query(currentRange);
        cachedRange = currentRange;
        cachedAt = DateTime.Now;
        return cachedRecords;
    }

    // ── 物品名解析 ──────────────────────────────────

    /// <summary>
    /// 物品 ID → 显示名。三级回退，保证「不出现一堆数字」。
    ///
    /// 1. 用户在「物品」页设的自定义显示名（最贴合个人习惯）
    /// 2. 游戏 Item 表的原名（覆盖全部 5 万件，绝大多数走这条）
    /// 3. 内置清单里的名字（Item 表读不到时的兜底）
    ///
    /// 以前这里只有第 3 条 —— 只认那 68 件记账清单，
    /// 宝库里实际掉的材料、宠物、家具全被渲染成 `#24804` 这种数字，
    /// 一张明细表看下来几乎全是编号，根本没法用。
    ///
    /// HQ 物品（ID = 基础 + 1,000,000）会显示成「名字（HQ）」，
    /// 因为它们比普通品质值钱，混在一起看不出区别。
    /// </summary>
    private string ResolveName(uint itemId)
    {
        // ① 自定义显示名
        if (config.BuiltinDisplayOverrides.TryGetValue(itemId, out var custom)
            && !string.IsNullOrWhiteSpace(custom))
            return custom;

        foreach (var c in config.CustomItems)
        {
            if (c.ItemId == itemId && !string.IsNullOrWhiteSpace(c.Display))
                return c.Display;
        }

        var hq = ItemCatalog.IsHq(itemId);

        // ② 游戏原名（GetName 内部已处理 HQ 偏移）
        var gameName = catalog.GetName(itemId);
        if (gameName.Length > 0) return hq ? gameName + "（HQ）" : gameName;

        // ③ 内置清单兜底
        var builtin = TrackedItems.FindBuiltin(ItemCatalog.ToBaseId(itemId));
        if (builtin is not null) return hq ? builtin.ReportName + "（HQ）" : builtin.ReportName;

        // 都没读到 —— 至少标成「未知物品」，比裸 ID 好认
        return $"未知物品#{itemId}";
    }

    /// <summary>拼「名字×数量　名字×数量」，按数量降序。</summary>
    private string JoinItemParts(IEnumerable<KeyValuePair<uint, int>> items)
    {
        var parts = items
            // 统一走 ShouldTrack —— 面板上取消勾选的物品这里也不显示，
            // 否则会出现「物品页取消了勾选，长期统计里还挂着」。
            .Where(kv => config.ShouldTrack(kv.Key, catalog.GetName(kv.Key)))
            .OrderByDescending(kv => kv.Value)
            .Select(kv => $"{ResolveName(kv.Key)}×{kv.Value}");

        return string.Join("　", parts);
    }

    // ── 按行程 ──────────────────────────────────────

    private void DrawRunTable(List<RunRecord> records)
    {
        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;

        var cols = showItemDetail ? 6 : 5;
        if (!ImGui.BeginTable("tl-runs", cols, flags, new Vector2(0, 400))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("时间", ImGuiTableColumnFlags.WidthFixed, 110);
        ImGui.TableSetupColumn("副本", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("层/底/箱", ImGuiTableColumnFlags.WidthFixed, 90);
        ImGui.TableSetupColumn("金币", ImGuiTableColumnFlags.WidthFixed, 80);
        ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        if (showItemDetail) ImGui.TableSetupColumn("明细", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableHeadersRow();

        foreach (var r in records.OrderByDescending(x => x.StartedAt))
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.Text(r.StartedAt.ToString("MM-dd HH:mm"));

            ImGui.TableNextColumn();
            ImGui.Text(r.DungeonName);

            ImGui.TableNextColumn();
            ImGui.Text($"{r.MaxFloor}/{r.BottomCount}/{r.ChestsOpened}");

            ImGui.TableNextColumn();
            ImGui.Text($"{r.Gil:n0}");

            ImGui.TableNextColumn();
            // 计数也要按同一套规则 —— 否则会出现「50种/2000件」但明细只列 3 种
            var tracked = r.Items
                .Where(kv => config.ShouldTrack(kv.Key, catalog.GetName(kv.Key)))
                .ToList();
            var kinds = tracked.Count;
            var total = tracked.Sum(kv => kv.Value);
            ImGui.Text($"{kinds}种/{total}件");

            if (showItemDetail)
            {
                ImGui.TableNextColumn();
                ImGui.TextWrapped(JoinItemParts(tracked));
            }
        }

        ImGui.EndTable();
    }

    // ── 按时间段 ────────────────────────────────────

    private void DrawAggregateTable(List<RunRecord> records)
    {
        var rows = byWeek ? store.AggregateByWeek(records) : store.AggregateByDay(records);

        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;

        if (!ImGui.BeginTable("tl-agg", 6, flags, new Vector2(0, 400))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("时间", ImGuiTableColumnFlags.WidthFixed, 100);
        ImGui.TableSetupColumn("次数", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableSetupColumn("最深层", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableSetupColumn("底数", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableSetupColumn("金币", ImGuiTableColumnFlags.WidthFixed, 90);
        ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableHeadersRow();

        foreach (var row in rows)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.Text(row.Key);

            ImGui.TableNextColumn();
            ImGui.Text(row.RunCount.ToString());

            ImGui.TableNextColumn();
            ImGui.Text(row.MaxFloor.ToString());

            ImGui.TableNextColumn();
            ImGui.Text(row.BottomCount.ToString());

            ImGui.TableNextColumn();
            ImGui.Text($"{row.Gil:n0}");

            ImGui.TableNextColumn();
            ImGui.TextWrapped(JoinItemParts(row.Items));
        }

        ImGui.EndTable();    }
}

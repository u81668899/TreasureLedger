using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TreasureLedger.Marks;
using TreasureLedger.Mobs;

namespace TreasureLedger.UI;

/// <summary>小怪记录与标记设置页。</summary>
public sealed class MobWindow
{
    private readonly Configuration config;
    private readonly MobTracker tracker;
    private readonly MarkerService marker;
    private readonly Action saveConfig;

    public MobWindow(Configuration config, MobTracker tracker, MarkerService marker, Action saveConfig)
    {
        this.config = config;
        this.tracker = tracker;
        this.marker = marker;
        this.saveConfig = saveConfig;
    }

    public void Draw()
    {
        UiKit.BlockHeader("小怪统计");
        DrawStats();

        UiKit.BlockHeader("标记策略");
        DrawMarkSettings();

        UiKit.BlockHeader("小怪名单");
        DrawCatalog();
    }

    private void DrawStats()
    {
        ImGui.Spacing();

        var r = tracker.Record;
        ImGui.Text($"顺序怪：{r.OrderSuccess} 击杀 / {r.OrderFail} 逃走");
        ImGui.Text($"金币怪：{r.TreasureSuccess} 击杀 / {r.TreasureFail} 逃走");
        ImGui.Text($"战斗怪：{r.BattleSuccess} 击杀 / {r.BattleFail} 逃走");
        ImGui.TextDisabled($"正在追踪 {tracker.ActiveCount} 只");

        ImGui.Spacing();
        UiKit.HintTip("判定：消失时已死 = 击杀",
            "对象从场上消失时，如果当时处于死亡状态就记「击杀」，\n"
            + "否则记「逃走」。\n\n"
            + "已知缺陷：尸体消失过快时可能把击杀误判成逃走。");
    }

    private void DrawMarkSettings()
    {
        ImGui.Spacing();

        var cfg = config.Marks;

        // 每个开关后面跟一个可见性框：勾 = 仅自己，不勾 = 小队播报。
        // 头顶标记（前两个）只能本地 —— CS 没暴露发包入口，所以置灰固定。
        // 地面标点（第三个）两种都能做，默认仅自己。

        var order = cfg.EnableOrderMarks;
        var orderLocal = cfg.OrderMarksLocalOnly;
        if (UiKit.OptionWithVisibility("顺序怪自动标记", ref order, ref orderLocal,
                "按怪物种类打固定的头顶标记：\n洋葱→1　茄子→2　蒜头→3　番茄→4　王后→5",
                visibilitySupported: false))
        {
            cfg.EnableOrderMarks = order;
            cfg.OrderMarksLocalOnly = true;   // 头顶标记只能本地
            saveConfig();
        }

        var treasure = cfg.EnableTreasureMarks;
        var treasureLocal = cfg.TreasureMarksLocalOnly;
        if (UiKit.OptionWithVisibility("金币怪自动标记", ref treasure, ref treasureLocal,
                "按出现顺序轮转打攻击标记 1-5，方便集火。",
                visibilitySupported: false))
        {
            cfg.EnableTreasureMarks = treasure;
            cfg.TreasureMarksLocalOnly = true;
            saveConfig();
        }

        var waymark = cfg.EnableShrineWaymarks;
        var waymarkLocal = cfg.ShrineWaymarksLocalOnly;
        if (UiKit.OptionWithVisibility("进神殿自动放标点", ref waymark, ref waymarkLocal,
                "进入神殿类宝库时自动放十字四点 A/B/C/D，\n坐标取自 Trigernometry XML。\n\n"
                + "仅自己：只写本地内存，队友看不到。\n"
                + "小队播报：走游戏原生放标点，队友能看到，\n会占用队伍共享的标点位置。"))
        {
            cfg.EnableShrineWaymarks = waymark;
            cfg.ShrineWaymarksLocalOnly = waymarkLocal;
            saveConfig();
        }

        ImGui.Spacing();
        if (UiKit.ButtonWithTip("清除所有地面标点", "清掉自己放的场地标点。\n按当前的可见性设置清除。"))
            marker.ClearFieldMarkers(cfg.ShrineWaymarksLocalOnly);

        ImGui.SameLine();
        if (UiKit.ButtonWithTip("清除头顶标记", "清掉给怪物打的攻击 1-5 标记，只有自己可见。"))
        {
            for (var i = 0; i < 5; i++)
                marker.ClearObjectMark((ObjectMark)i);
        }

        if (marker.LastResult.Length > 0)
            ImGui.TextDisabled("最近：" + marker.LastResult);
    }

    private void DrawCatalog()
    {
        ImGui.TextColored(UiKit.TextMuted, "小怪名单（来自 Triggernometry XML）");

        // ⚠️ 必须给固定高度，不能用 (0,0)。
        //
        // BeginChild(..., new Vector2(0,0)) 的语义是「占满剩余空间」，
        // 它会把当前窗口的剩余高度整个吃掉 ——
        // 而标签栏也在同一个窗口里，于是被顶出可视区，
        // 用户看到的现象就是「点了标记与传送，其他标签不见了」。
        // 给个固定高度，标签栏永远留着自己的位置。
        if (!ImGui.BeginChild("##moblist", new Vector2(0, 180), true)) return;

        foreach (MobCategory cat in Enum.GetValues<MobCategory>())
        {
            if (!ImGui.CollapsingHeader($"{CatName(cat)}###cat{(int)cat}")) continue;

            foreach (var d in MobCatalog.All)
            {
                if (d.Category != cat) continue;

                if (cat == MobCategory.Order)
                    ImGui.Text($"  {d.Name}　→ 攻击{d.MarkSlot}");
                else
                    ImGui.Text($"  {d.Name}");
            }
        }

        ImGui.EndChild();
    }

    private static string CatName(MobCategory c) => c switch
    {
        MobCategory.Order => "顺序怪",
        MobCategory.Treasure => "金币怪（盗宝团）",
        MobCategory.Battle => "战斗怪",
        _ => c.ToString(),
    };
}

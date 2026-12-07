using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TreasureLedger.Maps;

namespace TreasureLedger.UI;

/// <summary>
/// 宝图定位面板。
///
/// 实现在 <see cref="TreasureMapMarker"/>：解读宝图后
/// 用游戏数据算出挖掘点坐标，再调 IGameGui 把地图打开并标在点上。
///
/// 不占队伍标点、不发包 —— 纯本地 UI 行为。
/// </summary>
public sealed class TreasureMapPanel
{
    private readonly Configuration config;
    private readonly TreasureMapMarker marker;
    private readonly Action saveConfig;

    public TreasureMapPanel(Configuration config, TreasureMapMarker marker, Action saveConfig)
    {
        this.config = config;
        this.marker = marker;
        this.saveConfig = saveConfig;
    }

    public void Draw()
    {
        var cfg = config.TreasureMap;

        var enabled = cfg.Enabled;
        if (UiKit.Option("解读宝图后自动定位", ref enabled,
                "解读宝图后，自动打开地图并定位到挖掘点。\n\n"
                + "只在你自己的屏幕上弹地图，不占队伍标点、不发包。\n"
                + "刚解读时只能定位到「这张图在哪片区域」，\n"
                + "挖过之后能定位到具体那个坑。"))
        {
            cfg.Enabled = enabled;
            saveConfig();
        }

        ImGui.Spacing();

        // 状态
        if (!marker.Ready)
        {
            ImGui.TextColored(UiKit.Warn, "不可用");
            if (marker.UnavailableReason.Length > 0)
                UiKit.Hint(marker.UnavailableReason);
            UiKit.Hint("游戏大版本更新后特征码可能失效，等插件跟进。");
            return;
        }

        ImGui.Separator();
        ImGui.Spacing();

        UiKit.StatusRowTip("钩子状态", "已就绪",
            "已挂上游戏的 HandleActorControlSelf，\n能从封包里读到宝图信息。",
            UiKit.Ok);

        var last = marker.LastMap;
        if (last.EventItemId != 0)
        {
            UiKit.StatusRowTip("最近解析到",
                $"图 {last.EventItemId}　坑 {(last.SubRowId == 0 ? "未挖" : last.SubRowId.ToString())}",
                "EventItemId 是「哪张图」，SubRowId 是「第几个坑」。\n"
                + "SubRowId 为 0 说明还没挖下去，此时只能定位到大区域。");
        }

        if (marker.LocateCount > 0)
        {
            UiKit.StatusRow("累计定位", $"{marker.LocateCount} 次", UiKit.Ok);
        }

        if (marker.LastAction.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(UiKit.TextMuted, "最近：" + marker.LastAction);
        }

        // 手动测试
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (UiKit.ButtonWithTip("用最近一次解析结果定位",
                "不解读新图，直接用上一次读到的那张图再定位一次。\n用于验证功能是否正常。"))
        {
            var m = marker.LastMap;
            if (m.EventItemId == 0)
                marker.TryLocate(0, 0);
            else
                marker.TryLocate(m.EventItemId, m.SubRowId);
        }
    }
}

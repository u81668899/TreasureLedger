using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;

namespace TreasureLedger.Maps;

/// <summary>
/// 挖宝上下文判定。
///
/// 为什么需要它：
/// 挖宝的投掷不只在宝库副本里出现。
/// 在野外找宝图、打宝库看门怪的时候，同样会掉道具要 roll。
/// 只看「是否在宝库副本」会漏掉野外这一段。
///
/// ══════════════════════════════════════════════════════════════
/// 判定优先级（越靠前越硬）
///
/// 1. 在宝库副本里                    —— TerritoryType 命中宝库表，最硬
/// 2. 在野外宝图地图上                —— TerritoryType 命中 TreasureSpot 表，同样是一手事实
/// 3. 最近有过挖宝行为（关键词兜底）   —— 给「刚打完怪还没换图」之类的过渡期兜底
///
/// 第 2 条是这一版新增的。原来只有第 3 条，
/// 而关键词是靠「聊天里出现宝物库/宝图」猜的：
/// 喊话、闲聊里提一句就误判成挖宝场景，
/// 反过来真正站在宝图地图上还没出关键词时又漏判。
/// 现在直接用游戏里的 TreasureSpot 表反查地图，不用猜。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed class TreasureContext
{
    private readonly IPluginLog log;

    /// <summary>野外宝图地图清单（由插件装配时注入）。</summary>
    private WildTreasureZones? wildZones;

    /// <summary>最近一次检测到挖宝活动的时间（关键词兜底用）。</summary>
    public DateTime LastTreasureActivity { get; private set; } = DateTime.MinValue;

    /// <summary>最近一次挖宝活动的描述（调试用）。</summary>
    public string LastReason { get; private set; } = string.Empty;

    /// <summary>在野外识别到挖宝活动的次数。</summary>
    public int FieldActivityCount { get; private set; }

    /// <summary>最近一次判定的依据说明（UI 直接显示）。</summary>
    public string LastVerdict { get; private set; } = "未判定";

    /// <summary>绑定野外地图清单。</summary>
    public void BindWildZones(WildTreasureZones zones) => wildZones = zones;

    /// <summary>野外地图清单是否可用。</summary>
    public bool WildZonesReady => wildZones?.Ready == true;

    public int WildZoneCount => wildZones?.ZoneCount ?? 0;

    public TreasureContext(IPluginLog log)
    {
        this.log = log;
    }

    /// <summary>
    /// 判定窗口内是否处于挖宝场景。
    /// </summary>
    /// <param name="inDungeon">当前是否在宝库副本里。</param>
    /// <param name="windowMinutes">关键词兜底的判定窗口。</param>
    public bool IsTreasureContext(bool inDungeon, int windowMinutes)
    {
        if (inDungeon)
        {
            LastVerdict = "在宝库副本内";
            return true;
        }

        // 野外宝图地图：一手事实
        if (IsOnWildTreasureZone())
        {
            LastVerdict = "在野外宝图地图上";
            return true;
        }

        // 关键词兜底
        if (LastTreasureActivity != DateTime.MinValue
            && (DateTime.Now - LastTreasureActivity).TotalMinutes <= windowMinutes)
        {
            LastVerdict = $"最近挖宝活动（{LastReason}）";
            return true;
        }

        LastVerdict = inDungeon ? "在宝库副本内" : "不在挖宝场景";
        return false;
    }

    /// <summary>当前站的地图是不是宝图能挖的野外地图。</summary>
    public bool IsOnWildTreasureZone()
    {
        if (wildZones is null || !wildZones.Ready) return false;

        try
        {
            return wildZones.Contains(CurrentTerritory);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>当前 TerritoryType，由插件每次判定时喂进来。</summary>
    public uint CurrentTerritory { get; set; }

    /// <summary>当前地图名（UI 显示用）。</summary>
    public string CurrentZoneName => wildZones?.NameOf(CurrentTerritory) ?? string.Empty;

    /// <summary>野外地图清单（UI 展示用）。</summary>
    public IReadOnlyList<(uint Id, string Name)> WildZoneList
        => wildZones?.AllNamed ?? (IReadOnlyList<(uint, string)>)Array.Empty<(uint, string)>();

    /// <summary>标记一次挖宝活动（关键词兜底）。</summary>
    public void Mark(string reason)
    {
        LastTreasureActivity = DateTime.Now;
        LastReason = reason;
        FieldActivityCount++;
        log.Debug("[TreasureLedger] 挖宝上下文更新：{Reason}", reason);
    }

    /// <summary>尝试从聊天文本里识别野外挖宝活动（兜底，不再作为主判据）。</summary>
    public bool TryMarkFromLog(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        // 宝图相关关键词
        if (text.Contains("宝物库", StringComparison.Ordinal)
            || text.Contains("宝图", StringComparison.Ordinal)
            || text.Contains("传送魔纹", StringComparison.Ordinal)
            || text.Contains("隐藏地图", StringComparison.Ordinal))
        {
            Mark("日志关键词");
            return true;
        }

        return false;
    }

    /// <summary>重置（新会话时）。</summary>
    public void Reset()
    {
        LastTreasureActivity = DateTime.MinValue;
        LastReason = string.Empty;
        FieldActivityCount = 0;
        LastVerdict = "未判定";
    }
}

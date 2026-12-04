using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace TreasureLedger.Maps;

/// <summary>
/// 野外宝图地图清单。
///
/// ══════════════════════════════════════════════════════════════
/// 为什么要有这个
///
/// 自动投掷的野外判定原来是「聊天里出现『宝物库』『宝图』等关键词」，
/// 这是纯猜测：喊话、闲聊、招募里随便提一句就会误判成挖宝场景，
/// 反过来真正在挖宝但还没出关键词时又会漏判。
///
/// 更准的判据是**你脚下这块地是不是宝图能开的地方**。
///
/// 数据来源（游戏本体，不是猜的）：
///   TreasureSpot 表 —— 每行 = 一个野外宝图挖掘点（子行表）
///     └ Location → Level 表（坐标点）
///          └ Territory → TerritoryType（这张图属于哪个地图）
///
/// 于是「当前 TerritoryType ∈ 宝图挖掘地图集合」就是一手事实，
/// 和「在宝库里」一样硬。不需要任何事件、任何文本。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed class WildTreasureZones
{
    private readonly IPluginLog log;
    private readonly IDataManager data;

    /// <summary>宝图挖掘点所在的地图 TerritoryType 集合。</summary>
    private readonly HashSet<uint> territories = new();

    /// <summary>地图 ID → 玩家看到的地名（TerritoryType.PlaceName，不是内部代号）。</summary>
    private readonly Dictionary<uint, string> zoneNames = new();

    /// <summary>建表是否成功。失败时一律返回 false，避免误判。</summary>
    public bool Ready { get; private set; }

    /// <summary>收录的地图数量。</summary>
    public int ZoneCount => territories.Count;

    /// <summary>收录的挖掘点数量。</summary>
    public int SpotCount { get; private set; }

    /// <summary>建表失败原因。</summary>
    public string Error { get; private set; } = string.Empty;

    public WildTreasureZones(IPluginLog log, IDataManager data)
    {
        this.log = log;
        this.data = data;

        Build();
    }

    /// <summary>把所有宝图挖掘点归类到地图。</summary>
    private void Build()
    {
        try
        {
            // TreasureSpot 是**子行表**（一行地图下挂多个挖掘点），
            // 所以必须用 GetSubrowExcelSheet，用 GetExcelSheet 会直接编译不过。
            var spotSheet = data.GetSubrowExcelSheet<TreasureSpot>();
            if (spotSheet is null)
            {
                Error = "TreasureSpot 表不可用";
                log.Warning("[TreasureLedger] 野外宝图地图清单构建失败：{E}", Error);
                return;
            }

            var spots = 0;

            foreach (var row in spotSheet)
            {
                foreach (var spot in row)
                {
                    spots++;

                    try
                    {
                        var level = spot.Location;
                        if (!level.IsValid) continue;

                        var terr = level.Value.Territory;
                        if (!terr.IsValid) continue;

                        if (territories.Add(terr.RowId))
                        {
                            // TerritoryType.Name 是内部代号（m5f1 这种），
                            // 玩家看得懂的是 PlaceName。
                            var tv = terr.Value;
                            var place = tv.PlaceName;
                            var readable = place.IsValid
                                ? place.Value.Name.ExtractText()
                                : tv.Name.ExtractText();

                            zoneNames[terr.RowId] = readable;
                            log.Debug("[TreasureLedger] 野外宝图地图：{Id} {Name}",
                                terr.RowId, readable);
                        }
                    }
                    catch
                    {
                        // 单行解析失败不影响整体
                    }
                }
            }

            SpotCount = spots;
            Ready = territories.Count > 0;

            if (!Ready)
                Error = "TreasureSpot 表里没读到任何挖掘点";

            log.Information("[TreasureLedger] 野外宝图地图清单：{Spots} 个挖掘点，{Zones} 张地图",
                SpotCount, ZoneCount);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Ready = false;
            log.Warning(ex, "[TreasureLedger] 野外宝图地图清单构建异常");
        }
    }

    /// <summary>当前地图是不是宝图能挖的野外地图。</summary>
    public bool Contains(uint territoryType)
        => Ready && territories.Contains(territoryType);

    /// <summary>给 UI 看的清单（按 ID 排序）。</summary>
    public IReadOnlyList<uint> All => territories.OrderBy(x => x).ToList();

    /// <summary>取地图的可读地名。</summary>
    public string NameOf(uint territoryType)
        => zoneNames.TryGetValue(territoryType, out var n) ? n : $"TT={territoryType}";

    /// <summary>全部地图：ID + 地名，按地名排序。</summary>
    public IReadOnlyList<(uint Id, string Name)> AllNamed
        => territories.OrderBy(x => NameOf(x), StringComparer.Ordinal)
            .Select(x => (x, NameOf(x)))
            .ToList();
}

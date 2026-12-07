using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace TreasureLedger.Maps;

/// <summary>
/// 宝图挖掘点定位。
///
/// ══════════════════════════════════════════════════════════════
/// 数据链路（对照 Globetrotter 1.2.17 反编译结果）
///
///   宝图物品（Item）
///     └ TreasureHuntRank.ItemName  → 这块图属于哪一档
///          └ TreasureHuntRank.RowId → 作为 TreasureSpot 的行号
///               └ TreasureSpot.GetSubrowOrDefault(row, subRow)
///                    └ .Location → Level（世界坐标 X/Z）
///                         └ .Map → Map（SizeFactor、TerritoryType）
///
/// 两个 ID 的来源不同：
///   · EventItemId（= EventItem 表的 RowId）—— 封包里直接给
///     运行时通过 TreasureHuntRank.KeyItemName → EventItem.RowId 反查
///   · TreasureHuntRank.RowId —— 挖下去之后才知道，即封包里的 SubRowId
///
/// 所以：
///   刚解读完图、还没挖 → 只有 EventItemId，能定位到「这张图在哪」
///   挖了之后           → 有 SubRowId，能定位到「这个坑在哪」
///
/// 世界坐标 → 地图坐标（Globetrotter 的 ToMapCoordinate）：
///   scale = sizeFactor / 100
///   coord = (world * scale / 41) / ((sizeFactor + 1024) / 2048) + 1
/// 反向（ConvertMapCoordinateToRawPosition）：
///   scale = sizeFactor / 100
///   raw   = ((coord - 1) * scale / 41 * 2048 - 1024) / scale * 1000
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed class TreasureMapLocator
{
    /// <summary>一个可定位的目标。</summary>
    public readonly record struct Location(
        uint TerritoryType,
        uint MapId,
        int RawX,
        int RawY,
        string PlaceName);

    private readonly Dalamud.Plugin.Services.IDataManager data;
    private readonly Dalamud.Plugin.Services.IPluginLog log;

    /// <summary>EventItemId → TreasureHuntRank.RowId（延迟构建，只建一次）。</summary>
    private Dictionary<uint, uint>? eventItemToRank;

    public TreasureMapLocator(Dalamud.Plugin.Services.IDataManager data,
        Dalamud.Plugin.Services.IPluginLog log)
    {
        this.data = data;
        this.log = log;
    }

    /// <summary>构建 EventItem → TreasureHuntRank 的映射。</summary>
    private Dictionary<uint, uint> EventItemToRank()
    {
        if (eventItemToRank is not null) return eventItemToRank;

        var map = new Dictionary<uint, uint>();

        try
        {
            var sheet = data.GetExcelSheet<TreasureHuntRank>();
            if (sheet is not null)
            {
                foreach (var row in sheet)
                {
                    try
                    {
                        // 必须有对应的宝图物品，否则是空行
                        if (!row.ItemName.IsValid) continue;
                        if (row.ItemName.Value.RowId == 0) continue;

                        // KeyItemName 是 EventItem 引用
                        if (!row.KeyItemName.IsValid) continue;

                        var eventItemId = row.KeyItemName.Value.RowId;
                        if (eventItemId == 0) continue;

                        map[eventItemId] = row.RowId;
                    }
                    catch
                    {
                        // 单行失败不影响整体
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[TreasureLedger] 宝图档位表构建失败");
        }

        eventItemToRank = map;
        log.Information("[TreasureLedger] 宝图档位表：{N} 项", map.Count);
        return map;
    }

    /// <summary>
    /// 按 EventItemId 定位（刚解读完、还没挖时用）。
    /// </summary>
    public Location? LocateByEventItem(uint eventItemId, uint subRowId)
    {
        var map = EventItemToRank();
        if (!map.TryGetValue(eventItemId, out var rankRow))
        {
            log.Debug("[TreasureLedger] 未知宝图 EventItemId={Id}", eventItemId);
            return null;
        }

        return Locate(rankRow, subRowId);
    }

    /// <summary>
    /// 按 TreasureSpot 的行号 / 子行号取坐标。
    /// </summary>
    public Location? Locate(uint spotRow, uint subRowId)
    {
        try
        {
            var sheet = data.GetSubrowExcelSheet<TreasureSpot>();
            if (sheet is null) return null;

            var spot = sheet.GetSubrowOrDefault(spotRow, (ushort)subRowId);
            if (spot is null) return null;

            var value = spot.Value;

            if (!value.Location.IsValid) return null;
            var level = value.Location.Value;

            if (!level.Map.IsValid) return null;
            var mapRow = level.Map.Value;

            if (!mapRow.TerritoryType.IsValid) return null;
            var territory = mapRow.TerritoryType.Value;

            var sizeFactor = (float)mapRow.SizeFactor;

            // 世界坐标 → 地图原始坐标（千分位整数）
            var rawX = ConvertToRawPosition(level.X, sizeFactor);
            var rawY = ConvertToRawPosition(level.Z, sizeFactor);

            var place = mapRow.PlaceName.IsValid
                ? mapRow.PlaceName.Value.Name.ExtractText()
                : string.Empty;

            return new Location(territory.RowId, mapRow.RowId, rawX, rawY, place);
        }
        catch (Exception ex)
        {
            log.Debug("[TreasureLedger] 定位失败 row={Row} sub={Sub}：{Msg}",
                spotRow, subRowId, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 世界坐标 → 地图坐标（1~42 那种）。
    /// 严格照 Globetrotter 的 ToMapCoordinate 逐条还原：
    ///
    ///   scale = sizeFactor / 100
    ///   v     = world * scale
    ///   result = (41 / scale) * ((v + 1024) / 2048) + 1
    /// </summary>
    public static float ToMapCoordinate(float world, float sizeFactor)
    {
        var scale = sizeFactor / 100f;
        var v = world * scale;
        return 41f / scale * ((v + 1024f) / 2048f) + 1f;
    }

    /// <summary>
    /// 世界坐标 → MapLinkPayload 需要的原始坐标（千分位整数）。
    /// 照 ConvertMapCoordinateToRawPosition 还原：
    ///
    ///   scale = sizeFactor / 100
    ///   raw   = ((coord - 1) * scale / 41 * 2048 - 1024) / scale * 1000
    /// </summary>
    public static int ConvertToRawPosition(float world, float sizeFactor)
    {
        var scale = sizeFactor / 100f;
        var coord = ToMapCoordinate(world, sizeFactor);

        var raw = (coord - 1f) * scale / 41f * 2048f - 1024f;
        raw /= scale;
        return (int)(raw * 1000f);
    }
}

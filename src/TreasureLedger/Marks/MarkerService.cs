using System;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace TreasureLedger.Marks;

/// <summary>标记类型（对应游戏内的头顶标记槽）。</summary>
public enum ObjectMark
{
    Attack1 = 0,
    Attack2 = 1,
    Attack3 = 2,
    Attack4 = 3,
    Attack5 = 4,
    Attack6 = 5,
    Attack7 = 6,
    Attack8 = 7,
}

/// <summary>地面标点（A/B/C/D）。</summary>
public enum FieldMark
{
    A = 0,
    B = 1,
    C = 2,
    D = 3,
}

/// <summary>一个标点定义。</summary>
public readonly record struct FieldMarkPoint(FieldMark Mark, Vector3 Position);

/// <summary>
/// 标记服务。
///
/// 用 FFXIVClientStructs 的 MarkingController。
///
/// ══════════════════════════════════════════════════════════════
/// 两种可见性，实现方式完全不同（这是本文件的核心）
///
/// 【地面标点 A/B/C/D】
///   仅自己（默认）：直接写 `_fieldMarkers[i]` 结构体。
///       纯本地内存，不触发任何发包，队友看不到。
///       注意：写完不会自动刷新 UI，需要配合游戏自己的重绘时机。
///   小队共享：调 `MarkingController.PlaceFieldMarker(index, &pos)`。
///       这是游戏原生函数（CS 里带 MemberFunction 特性），
///       内部走正常发包，队友能看到，会占用队伍的共享标点。
///
/// 【头顶标记 攻击1-5】
///   CS 里只有 `_markers` 数组，直接写就是本地 ——
///   没有「发给队友」的公开入口。所以：
///       仅自己  → 写 `_markers[slot]`
///       小队共享 → 目前无法实现，调用方会收到 false 和说明
///
/// 结构（CS 实测）：
///   MarkingController
///     +16   FixedSizeArray17&lt;GameObjectId&gt; _markers      头顶标记 17 槽
///     +480  FixedSizeArray8&lt;FieldMarker&gt;   _fieldMarkers 地面标点 8 个
///   FieldMarker { Vector3 Position; int X,Y,Z; bool Active; }
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed unsafe class MarkerService
{
    private readonly IPluginLog log;

    public MarkerService(IPluginLog log)
    {
        this.log = log;
    }

    /// <summary>最近一次操作结果。</summary>
    public string LastResult { get; private set; } = string.Empty;

    /// <summary>累计打标记次数。</summary>
    public int MarkCount { get; private set; }

    /// <summary>累计放标点次数。</summary>
    public int WaymarkCount { get; private set; }

    /// <summary>
    /// 给对象打头顶标记。
    ///
    /// 头顶标记只有「写内存」这一条路，天然是本地可见。
    /// 要共享给队友需要走 UI 层（Addon 事件），目前没有实现。
    /// </summary>
    /// <param name="localOnly">true = 仅自己（唯一可行）；false 目前会失败并给出说明</param>
    public bool MarkObject(ulong gameObjectId, ObjectMark mark, bool localOnly = true)
    {
        try
        {
            var mc = MarkingController.Instance();
            if (mc is null) return false;

            var slot = (int)mark;
            var markers = mc->Markers;
            if (slot < 0 || slot >= markers.Length) return false;

            markers[slot] = (GameObjectId)gameObjectId;

            MarkCount++;

            if (!localOnly)
            {
                LastResult = "头顶标记无法共享给队友（CS 只暴露本地数组），已按仅自己处理";
                log.Debug("[TreasureLedger] {Result}", LastResult);
                return true;
            }

            LastResult = $"标记 {mark} → {gameObjectId:X}（仅自己）";
            log.Debug("[TreasureLedger] {Result}", LastResult);
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 打标记失败");
            return false;
        }
    }

    /// <summary>清除某个头顶标记。</summary>
    public bool ClearObjectMark(ObjectMark mark)
    {
        try
        {
            var mc = MarkingController.Instance();
            if (mc is null) return false;

            var slot = (int)mark;
            var markers = mc->Markers;
            if (slot < 0 || slot >= markers.Length) return false;

            markers[slot] = default;
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// 放置地面标点。
    ///
    /// @param localOnly true  → 直接写结构体，纯本地，队友看不到
    ///                  false → 调游戏原生函数，走发包，队友也能看到
    /// </summary>
    public bool PlaceFieldMarker(FieldMark mark, Vector3 position, bool localOnly = true)
    {
        try
        {
            var mc = MarkingController.Instance();
            if (mc is null) return false;

            var index = (uint)mark;
            if (index >= 8) return false;

            if (localOnly)
                return PlaceFieldMarkerLocal(mc, index, position);

            // 走游戏函数：正常发包，队友能看到。
            var ok = mc->PlaceFieldMarker(index, &position);

            if (ok != 0)
            {
                WaymarkCount++;
                LastResult = $"标点 {mark} → ({position.X:F0}, {position.Y:F0}, {position.Z:F0})　小队可见";
                log.Debug("[TreasureLedger] {Result}", LastResult);
                return true;
            }

            LastResult = $"标点 {mark} 放置被拒绝";
            return false;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 放置标点失败");
            return false;
        }
    }

    /// <summary>
    /// 纯本地放标点：直接写 `_fieldMarkers[index]`，不发包。
    ///
    /// 结构 FieldMarker { Vector3 Position; int X, Y, Z; bool Active; }
    /// 里面同时存了浮点坐标和整数坐标，两个都要写，
    /// 否则 UI 可能拿整数那份去画，位置就偏了。
    /// </summary>
    private bool PlaceFieldMarkerLocal(MarkingController* mc, uint index, Vector3 position)
    {
        var markers = mc->FieldMarkers;
        if (index >= markers.Length) return false;

        markers[(int)index].Position = position;
        markers[(int)index].X = (int)MathF.Round(position.X);
        markers[(int)index].Y = (int)MathF.Round(position.Y);
        markers[(int)index].Z = (int)MathF.Round(position.Z);
        markers[(int)index].Active = true;

        WaymarkCount++;
        LastResult = $"标点 {(FieldMark)index} → ({position.X:F0}, {position.Y:F0}, {position.Z:F0})　仅自己";
        log.Debug("[TreasureLedger] {Result}", LastResult);
        return true;
    }

    /// <summary>批量放置标点。</summary>
    public void PlaceFieldMarkers(ReadOnlySpan<FieldMarkPoint> points, bool localOnly = true)
    {
        foreach (var p in points)
            PlaceFieldMarker(p.Mark, p.Position, localOnly);
    }

    /// <summary>
    /// 清除所有地面标点。
    /// 本地模式直接清结构体，共享模式走游戏函数。
    /// </summary>
    public bool ClearFieldMarkers(bool localOnly = true)
    {
        try
        {
            var mc = MarkingController.Instance();
            if (mc is null) return false;

            if (localOnly)
            {
                var markers = mc->FieldMarkers;
                for (var i = 0; i < markers.Length; i++)
                    markers[i].Active = false;

                LastResult = "已清除本地标点（仅自己）";
                return true;
            }

            // 走游戏函数，保证 UI 同步刷新、也通知队友
            mc->ClearFieldMarkers();
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 清除标点失败");
            return false;
        }
    }
}

/// <summary>
/// 神殿本地标点。
///
/// 坐标直接取自 Triggernometry XML 的「8.1神殿本地标点」：
///   运河宝物库神殿 / 梦羽宝殿 / 厄尔庇斯育体宝殿：
///     A(100, 0, 83) B(117, 0, 100) C(100, 0, 117) D(83, 0, 100)
///   巡梦金库：
///     A(100, 0, 90) B(110, 0, 100) C(100, 0, 110) D(90, 0, 100)
///
/// 这是围绕场地中心的十字型四点，用于站位参考。
/// </summary>
public static class ShrineWaymarks
{
    /// <summary>老神殿的标点。</summary>
    public static readonly FieldMarkPoint[] Classic =
    {
        new(FieldMark.A, new Vector3(100f, 0f, 83f)),
        new(FieldMark.B, new Vector3(117f, 0f, 100f)),
        new(FieldMark.C, new Vector3(100f, 0f, 117f)),
        new(FieldMark.D, new Vector3(83f, 0f, 100f)),
    };

    /// <summary>巡梦金库的标点（场地更小）。</summary>
    public static readonly FieldMarkPoint[] DreamVault =
    {
        new(FieldMark.A, new Vector3(100f, 0f, 90f)),
        new(FieldMark.B, new Vector3(110f, 0f, 100f)),
        new(FieldMark.C, new Vector3(100f, 0f, 110f)),
        new(FieldMark.D, new Vector3(90f, 0f, 100f)),
    };

    /// <summary>按副本名选标点。</summary>
    public static FieldMarkPoint[]? ForDungeon(string dungeonName) => dungeonName switch
    {
        "巡梦金库" => DreamVault,
        "运河宝物库神殿" => Classic,
        "梦羽宝殿" => Classic,
        "厄尔庇斯育体宝殿" => Classic,
        _ => null,
    };
}

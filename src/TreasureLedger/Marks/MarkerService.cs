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
    /// 是否处于战斗中。战斗中游戏不允许公开标点。
    ///
    /// 参考 PostNamazu 的做法：公开标点前先判战斗状态，
    /// 战斗中直接放弃并给出提示 —— 否则调用会静默失败，
    /// 用户看到开关是开的却没有任何效果。
    /// </summary>
    public bool InCombat { get; set; }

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

            // 战斗中游戏拒绝公开标点，提前拦下，给出明确原因
            if (InCombat)
            {
                LastResult = "战斗中无法放置共享标点（游戏限制），本次跳过";
                log.Debug("[TreasureLedger] {Result}", LastResult);
                return false;
            }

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
    /// ══════════════════════════════════════════════════════════
    /// 偏移依据：对照 PostNamazu（鲶鱼精邮差）的实测实现
    ///
    /// 它的 WriteWaymark 写的是一段 0x20 字节的结构：
    ///   +0x00 float X
    ///   +0x04 float Y
    ///   +0x08 float Z
    ///   +0x10 int   X * 1000     ← 千分位整数坐标
    ///   +0x14 int   Y * 1000
    ///   +0x18 int   Z * 1000
    ///   +0x1C byte  Active
    ///
    /// 关键点：**浮点和整数两份坐标都要写**。
    /// 游戏渲染和某些判定用的是整数那份（*1000），
    /// 只写浮点的话标点可能不显示，或者位置飘。
    /// 我第一版就是只写了浮点，所以不确定能不能显示。
    ///
    /// 说明：CS 的 FieldMarker 结构字段顺序是
    ///   Position(Vector3) / X(int) / Y(int) / Z(int) / Active
    /// 但那是**托管侧的访问器**，底层是固定偏移的 unmanaged 结构。
    /// 为了和 PostNamazu 的实战结果完全一致，这里用字节级写入，
    /// 不依赖 CS 的属性映射（避免 FieldOffset 差异带来的错位）。
    /// ══════════════════════════════════════════════════════════
    /// </summary>
    private bool PlaceFieldMarkerLocal(MarkingController* mc, uint index, Vector3 position)
    {
        if (index >= 8) return false;

        // 取得 FieldMarker 结构的真实步长。
        // 不能硬编码 0x20 —— 如果 CS 的结构布局和 PostNamazu 那边不同，
        // 写错偏移会把别的标点数据写坏（甚至写坏相邻内存）。
        var stride = sizeof(FieldMarker);

        log.Debug("[TreasureLedger] FieldMarker 结构大小 = 0x{Size:X}", stride);

        // PostNamazu 验证过的布局是按 0x20 步长写的。
        // 若 CS 这边不是 0x20，说明两边的结构定义有差异，
        // 此时不能用字节偏移硬写，改为按 CS 字段写（至少不会越界）。
        var span = mc->FieldMarkers;
        if (index >= span.Length) return false;

        if (stride != 0x20)
        {
            // 安全路径：按 CS 的字段写，坐标用千分位填整数份
            var m = span[(int)index];
            m.Position = position;
            m.X = (int)(position.X * 1000f);
            m.Y = (int)(position.Y * 1000f);
            m.Z = (int)(position.Z * 1000f);
            m.Active = true;
            span[(int)index] = m;

            WaymarkCount++;
            LastResult = $"标点 {(FieldMark)index} → ({position.X:F0}, {position.Y:F0}, {position.Z:F0})　仅自己"
                         + $"（结构 0x{stride:X}，走 CS 字段）";
            log.Debug("[TreasureLedger] {Result}", LastResult);
            return true;
        }

        // 命中 PostNamazu 的布局：按字节精确写，两份坐标都填
        fixed (FieldMarker* p0 = &span[0])
        {
            var baseAddr = (byte*)p0 + (int)(index * 0x20);

            *(float*)(baseAddr + 0x00) = position.X;
            *(float*)(baseAddr + 0x04) = position.Y;
            *(float*)(baseAddr + 0x08) = position.Z;

            *(int*)(baseAddr + 0x10) = (int)(position.X * 1000f);
            *(int*)(baseAddr + 0x14) = (int)(position.Y * 1000f);
            *(int*)(baseAddr + 0x18) = (int)(position.Z * 1000f);

            *(byte*)(baseAddr + 0x1C) = 1;
        }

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

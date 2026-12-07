using System;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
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
    private readonly TreasureLedger.Chat.GameCommandExecutor? commandExecutor;
    private readonly IObjectTable? objectTable;

    public MarkerService(IPluginLog log, TreasureLedger.Chat.GameCommandExecutor? commandExecutor = null,
        IObjectTable? objectTable = null)
    {
        this.log = log;
        this.commandExecutor = commandExecutor;
        this.objectTable = objectTable;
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
    /// ══════════════════════════════════════════════════════════
    /// 两种可见性，实现完全不同
    ///
    /// 【仅自己】写 `_markers[slot]` 内存数组。
    ///   纯本机数据，服务器不知道，队友看不到。
    ///
    /// 【小队播报】走游戏指令 `/mk attackN`。
    ///   指令是官方通道，必然同步给全队。
    ///   但 `/mk` 不指定目标时只作用于「当前目标」，
    ///   所以要：记录原目标 → 设成目标 → 发指令 → 恢复原目标。
    ///   这个切换很快（同一帧内完成），玩家通常察觉不到。
    ///
    /// 之前认为头顶标记无法共享，是因为 CS 只暴露了内存数组 ——
    /// 忽略了「指令系统」这条路。实测 `/mk` 可行。
    /// ══════════════════════════════════════════════════════════
    /// </summary>
    /// <param name="localOnly">true = 仅自己；false = 小队播报</param>
    public bool MarkObject(ulong gameObjectId, ObjectMark mark, bool localOnly = true)
    {
        if (gameObjectId == 0) return false;

        return localOnly
            ? MarkObjectLocal(gameObjectId, mark)
            : MarkObjectShared(gameObjectId, mark);
    }

    /// <summary>
    /// 仅自己：写 `_markers` 内存数组。
    ///
    /// ⚠️ 已知问题：写进去了，但屏幕上不一定显示。
    ///
    /// 日志能证明写入成功（值读得回来）：
    ///   `标记 Attack1 → 40001E8E（仅自己）`
    /// 但游戏 UI 不重绘 —— 这和地面标点是同一个坑：
    /// 直接改结构体不会触发刷新，游戏要等自己的下一个事件才会重新画。
    ///
    /// 真实世界里，游戏画头顶标记靠的是 Markers 数组 + MarkerTimes，
    /// 后者记录每个槽位的显示时间。只写 ID 不写时间，
    /// UI 可能判定「这个标记太旧了/没有时间戳」而跳过绘制。
    ///
    /// 所以这里**同时写 MarkerTimes**，让游戏认为
    /// 这个标记是「刚刚打上的」。
    /// </summary>
    private bool MarkObjectLocal(ulong gameObjectId, ObjectMark mark)
    {
        try
        {
            var mc = MarkingController.Instance();
            if (mc is null) return false;

            var slot = (int)mark;
            var markers = mc->Markers;
            if (slot < 0 || slot >= markers.Length) return false;

            markers[slot] = (GameObjectId)gameObjectId;

            // 关键：补上时间戳。
            // MarkerTimes 是 long 数组，游戏用它判断标记该不该显示/何时过期。
            try
            {
                var times = mc->MarkerTimes;
                if (slot < times.Length)
                    times[slot] = Environment.TickCount64;
            }
            catch { }

            MarkCount++;
            LastResult = $"标记 {mark} → {gameObjectId:X}（仅自己）";
            log.Debug("[TreasureLedger] {Result}", LastResult);
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 本地标记失败");
            return false;
        }
    }

    /// <summary>
    /// 小队播报：切目标 → /mk → 恢复目标。
    ///
    /// 这个是同步 API，但游戏指令是异步执行的 ——
    /// 切目标后必须让游戏跑完一帧才能发 /mk，
    /// 否则 /mk 拿到的还是旧目标。
    /// 所以这里只负责「排队」，实际发送由 Tick 在下一帧完成。
    /// </summary>
    private bool MarkObjectShared(ulong gameObjectId, ObjectMark mark)
    {
        // 同一时刻只处理一个，避免目标来回跳。
        //
        // 但**不要直接丢弃** —— 之前是 `if (pendingShare is not null) return false;`，
        // 结果小怪成群出现时（日志里 5 只同时刷），只有第 1 只能标上，
        // 后面 4 只全被挡掉。
        //
        // 现在改成「排队（FIFO）」，最多积压几个，逐个处理。
        if (shareQueue.Count >= MaxQueuedMarks)
        {
            LastResult = "标记队列已满，跳过";
            return false;
        }

        shareQueue.Enqueue((gameObjectId, mark));
        LastResult = $"标记 {mark} 入队（小队播报，待处理 {shareQueue.Count}）";
        log.Debug("[TreasureLedger] {Result}", LastResult);
        return true;
    }

    /// <summary>等待发送的小队标记队列。</summary>
    private readonly Queue<(ulong Id, ObjectMark Mark)> shareQueue = new();

    /// <summary>队列上限，避免极端情况无限积压。</summary>
    private const int MaxQueuedMarks = 16;

    /// <summary>
    /// 按 GameObjectId 找对象指针。
    ///
    /// ══════════════════════════════════════════════════════════
    /// 之前只在 TargetSystem 的三个过滤数组里查 —— 找不到。
    ///
    /// 日志实锤：小怪刚出现时立刻标记，报
    ///   「找不到要标记的对象（可能已消失）」
    /// 原因：TargetSystem 的 ObjectFilterArray 只装**当前可见/可选中**的对象，
    /// 小怪刚刷出来的那一瞬间往往还不在里面。
    ///
    /// 所以改成优先用 IObjectTable —— 它装的是全场景对象表，
    /// 不依赖可见性，刚刷新的怪也能查到。
    /// 查不到再退回 TargetSystem 兜底。
    /// ══════════════════════════════════════════════════════════
    /// </summary>
    private GameObject* FindObjectById(ulong gameObjectId)
    {
        // ① 主路径：ObjectTable（全场景，最可靠）
        if (objectTable is not null)
        {
            try
            {
                foreach (var obj in objectTable)
                {
                    if (obj is null) continue;
                    if (obj.GameObjectId != gameObjectId) continue;
                    return (GameObject*)obj.Address;
                }
            }
            catch { }
        }

        // ② 兜底：TargetSystem 的过滤数组
        var ts = TargetSystem.Instance();
        if (ts is null) return null;

        ref var a1 = ref ts->ObjectFilterArray1;
        for (var i = 0; i < a1.Length && i < a1.Objects.Length; i++)
        {
            var p = a1.Objects[i].Value;
            if (p is not null && p->GetGameObjectId() == gameObjectId) return p;
        }

        ref var a2 = ref ts->ObjectFilterArray2;
        for (var i = 0; i < a2.Length && i < a2.Objects.Length; i++)
        {
            var p = a2.Objects[i].Value;
            if (p is not null && p->GetGameObjectId() == gameObjectId) return p;
        }

        ref var a3 = ref ts->ObjectFilterArray3;
        for (var i = 0; i < a3.Length && i < a3.Objects.Length; i++)
        {
            var p = a3.Objects[i].Value;
            if (p is not null && p->GetGameObjectId() == gameObjectId) return p;
        }

        return null;
    }

    /// <summary>待发送的小队标记：(目标ID, 标记槽)。</summary>
    private (ulong Id, ObjectMark Mark)? pendingShare;

    /// <summary>
    /// 每帧调用：推进「小队播报」标记的发送流程。
    ///
    /// 分三个阶段，每个阶段占一帧：
    ///   ① 记下当前目标，把目标切到要标记的对象
    ///   ② 发 /mk 指令（此时游戏已认新目标）
    ///   ③ 恢复原目标
    /// </summary>
    public void Tick()
    {
        // 队列空 → 没活干
        if (shareQueue.Count == 0 && pendingShare is null) return;

        // 队列有货但当前没在处理 → 取一个出来
        if (pendingShare is null)
        {
            pendingShare = shareQueue.Dequeue();
            shareStage = 0;
        }

        var (id, mark) = pendingShare.Value;

        switch (shareStage)
        {
            case 0:
                // ① 记原目标、切到新目标
                var ts = TargetSystem.Instance();
                if (ts is null)
                {
                    pendingShare = null;
                    return;
                }

                previousTarget = ts->TargetObjectId;

                var obj = FindObjectById(id);
                if (obj is null)
                {
                    LastResult = $"找不到要标记的对象 {id:X}（可能已消失）";
                    log.Debug("[TreasureLedger] {Result}", LastResult);
                    pendingShare = null;
                    return;
                }

                try
                {
                    ts->SetHardTarget(obj);
                }
                catch (Exception ex)
                {
                    log.Debug("[TreasureLedger] 切目标失败：{Msg}", ex.Message);
                    pendingShare = null;
                    return;
                }

                shareStage = 1;
                break;

            case 1:
                // ② 发指令
                var name = MarkCommandName(mark);
                if (name.Length == 0)
                {
                    pendingShare = null;
                    shareStage = 0;
                    return;
                }

                var cmd = $"/mk {name}";
                var ok = commandExecutor?.Execute(cmd) ?? false;

                MarkCount++;
                LastResult = ok
                    ? $"标记 {mark} → {id:X}（小队播报）"
                    : $"小队标记执行失败：{commandExecutor?.LastResult}";
                log.Debug("[TreasureLedger] {Result}", LastResult);

                shareStage = 2;
                break;

            case 2:
                // ③ 恢复原目标
                var ts2 = TargetSystem.Instance();
                if (ts2 is not null)
                {
                    try
                    {
                        // previousTarget 为 0 表示原本没有目标 —— 直接清空
                        if (previousTarget == 0)
                        {
                            ts2->Target = null;
                            ts2->TargetObjectId = 0;
                        }
                        else
                        {
                            var prev = FindObjectById(previousTarget);
                            if (prev is not null) ts2->SetHardTarget(prev);
                        }
                    }
                    catch { }
                }

                pendingShare = null;
                shareStage = 0;

                // 队列里还有就立刻开始下一个（下一帧继续）
                break;
        }
    }

    private int shareStage;
    private GameObjectId previousTarget;

    /// <summary>ObjectMark → /mk 的标记名。</summary>
    private static string MarkCommandName(ObjectMark mark) => mark switch
    {
        ObjectMark.Attack1 => "attack1",
        ObjectMark.Attack2 => "attack2",
        ObjectMark.Attack3 => "attack3",
        ObjectMark.Attack4 => "attack4",
        ObjectMark.Attack5 => "attack5",
        ObjectMark.Attack6 => "attack6",
        ObjectMark.Attack7 => "attack7",
        ObjectMark.Attack8 => "attack8",
        _ => string.Empty,
    };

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

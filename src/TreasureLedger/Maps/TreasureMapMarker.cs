using System;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace TreasureLedger.Maps;

/// <summary>
/// 自动标记：解读宝图后，自动把地图定位到挖掘点。
///
/// ══════════════════════════════════════════════════════════════
/// 实现在做什么
///
/// 挂两个游戏函数：
///   ① HandleActorControlSelf —— 解析「宝图解读/挖掘」封包
///        首字节必须是 0x54，然后连续三个 int：
///          +4  EventItemId   （哪张图，EventItem 表的 RowId）
///          +8  SubRowId      （第几个坑，TreasureHuntRank 的行号）
///          +12 JustOpened    （1 = 刚打开/刚解读）
///   ② ShowTreasureMap     —— 玩家点「显示地图」时截住
///
/// 拿到封包后，用 TreasureMapLocator 算出坐标，
/// 再调 IGameGui.OpenMapWithMapLink 把地图打开并标在点上。
///
/// **为什么用「打开地图」而不是「放地面标点」**：
///   地面标点会占队伍共享的那 8 个位置，而且战斗中游戏不让放。
///   打开地图只是本地 UI 行为，不占标点、不发包、任何时候都能用。
///   这也和 Globetrotter 的做法一致。
///
/// 特征码来源：Globetrotter 1.2.17（反编译）
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed unsafe class TreasureMapMarker : IDisposable
{
    // ── 特征码（照 Globetrotter）──
    private const string AcsSignature =
        "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 56 41 57 48 83 EC 30 33 FF 48 8B D9";

    private delegate byte HandleActorControlSelfDelegate(long a, long b, IntPtr data);

    private readonly IPluginLog log;
    private readonly IGameGui gameGui;
    private readonly IGameInteropProvider interop;
    private readonly TreasureMapLocator locator;

    private Hook<HandleActorControlSelfDelegate>? acsHook;

    /// <summary>最近一次解析到的宝图。</summary>
    public (uint EventItemId, uint SubRowId, bool JustOpened) LastMap { get; private set; }

    /// <summary>是否就绪。</summary>
    public bool Ready => acsHook is not null;

    /// <summary>累计自动定位次数。</summary>
    public int LocateCount { get; private set; }

    /// <summary>最近一次动作说明（UI 显示）。</summary>
    public string LastAction { get; private set; } = string.Empty;

    /// <summary>不可用原因。</summary>
    public string UnavailableReason { get; private set; } = string.Empty;

    /// <summary>开关：由配置控制，关掉时不打开地图。</summary>
    public bool Enabled { get; set; }

    public TreasureMapMarker(IPluginLog log, ISigScanner sigScanner, IGameGui gameGui,
        IDataManager data, IGameInteropProvider interop)
    {
        this.log = log;
        this.gameGui = gameGui;
        this.interop = interop;
        locator = new TreasureMapLocator(data, log);

        try
        {
            var acsAddr = sigScanner.ScanText(AcsSignature);
            if (acsAddr == IntPtr.Zero)
            {
                UnavailableReason = "HandleActorControlSelf 特征码未命中";
                log.Warning("[TreasureLedger] 宝图自动标记：{R}", UnavailableReason);
                return;
            }

            acsHook = interop.HookFromAddress<HandleActorControlSelfDelegate>(
                acsAddr, OnActorControlSelf);
            acsHook.Enable();

            log.Information("[TreasureLedger] 宝图封包钩子已挂上 @ {A:X}", acsAddr.ToInt64());
        }
        catch (Exception ex)
        {
            UnavailableReason = ex.Message;
            log.Warning(ex, "[TreasureLedger] 宝图自动标记初始化失败");
        }
    }

    private byte OnActorControlSelf(long a, long b, IntPtr data)
    {
        // 计数：证明钩子确实在工作（第 1/100/1000 次时记一笔）
        acsCalls++;
        if (acsCalls is 1 or 100 or 1000 or 10000)
            log.Information("[TreasureLedger] ACS 钩子累计调用 {N} 次（钩子工作正常）", acsCalls);

        try
        {
            if (data != IntPtr.Zero)
            {
                // 诊断：把每个封包的首字节都记下来。
                //
                // 之前「解读了宝图但没弹地图」，完全不知道是：
                //   · 钩子没触发（拿不到封包）
                //   · 首字节不是 0x54（判断条件不对）
                //   · 是 0x54 但 JustOpened 不是 1（时序判断不对）
                // 打出来才能定位。
                if (DiagEnabled)
                {
                    var b0 = System.Runtime.InteropServices.Marshal.ReadByte(data);
                    var b1 = System.Runtime.InteropServices.Marshal.ReadByte(data, 1);

                    // 只记首字节 0x54 的 —— 其他的不记，避免刷屏。
                    // 但如果一直没出现 0x54，就说明事件码判断错了，
                    // 那时把这里的条件去掉再看。
                    if (b0 == 0x54)
                    {
                        var i0 = System.Runtime.InteropServices.Marshal.ReadInt32(data, 4);
                        var i1 = System.Runtime.InteropServices.Marshal.ReadInt32(data, 8);
                        var i2 = System.Runtime.InteropServices.Marshal.ReadInt32(data, 12);
                        log.Information(
                            "[TreasureLedger] 宝图封包 b0=0x54 b1=0x{B1:X2} v4={I0} v8={I1} v12={I2}",
                            b1, i0, i1, i2);
                    }
                }

                var packet = ParsePacket(data);
                if (packet is not null)
                {
                    LastMap = packet.Value;

                    // 放宽条件：只要解析出 EventItemId 就尝试定位。
                    // 不再强制要求 JustOpened == 1 —— 那个字段的实际语义
                    // 在不同场景下不一样，卡死它会漏掉真正的解读事件。
                    if (Enabled && packet.Value.EventItemId != 0)
                        TryLocate(packet.Value.EventItemId, packet.Value.SubRowId);
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug("[TreasureLedger] 宝图封包解析异常：{Msg}", ex.Message);
        }

        return acsHook!.Original(a, b, data);
    }

    /// <summary>是否输出逐包诊断日志（排查宝图钩子用）。</summary>
    public static bool DiagEnabled { get; set; } = true;

    /// <summary>钩子累计调用次数（诊断用）。</summary>
    private long acsCalls;

    /// <summary>
    /// 解析封包。首字节不是 0x54 就不是宝图相关，直接返回 null。
    /// </summary>
    private static (uint EventItemId, uint SubRowId, bool JustOpened)? ParsePacket(IntPtr data)
    {
        if (System.Runtime.InteropServices.Marshal.ReadByte(data) != 0x54)
            return null;

        var p = IntPtr.Add(data, 4);
        var eventItemId = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(p);
        p = IntPtr.Add(p, 4);
        var subRowId = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(p);
        p = IntPtr.Add(p, 4);
        var justOpened = System.Runtime.InteropServices.Marshal.ReadInt32(p) == 1;

        return (eventItemId, subRowId, justOpened);
    }

    /// <summary>按封包内容定位。</summary>
    public bool TryLocate(uint eventItemId, uint subRowId)
    {
        var loc = subRowId != 0
            ? locator.Locate(eventItemId, subRowId)      // 有坑号：直接查
            : locator.LocateByEventItem(eventItemId, 0); // 只有图号：反查档位

        if (loc is null)
        {
            LastAction = "未能定位（数据表里没有对应挖掘点）";
            log.Debug("[TreasureLedger] {A}", LastAction);
            return false;
        }

        // 四参重载：territory, map, rawX, rawY（raw 是千分位整数坐标）
        var payload = new MapLinkPayload(
            loc.Value.TerritoryType,
            loc.Value.MapId,
            loc.Value.RawX,
            loc.Value.RawY);

        var ok = gameGui.OpenMapWithMapLink(payload);

        if (ok)
        {
            LocateCount++;
            LastAction = $"已定位 {loc.Value.PlaceName}（{loc.Value.RawX / 1000f:F1}, {loc.Value.RawY / 1000f:F1}）";
            log.Information("[TreasureLedger] 宝图自动定位：{A}", LastAction);
        }
        else
        {
            LastAction = "打开地图失败";
        }

        return ok;
    }

    public void Dispose()
    {
        acsHook?.Dispose();
        acsHook = null;
    }
}

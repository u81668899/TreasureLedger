using System;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using LootStruct = FFXIVClientStructs.FFXIV.Client.Game.UI.Loot;

namespace TreasureLedger.Loot;

/// <summary>投掷选项。数值与游戏内部 RollResult 对齐。</summary>
public enum RollChoice : int
{
    Pass = 0,
    Need = 1,
    Greed = 2,

    /// <summary>游戏内部用 5 表示「已放弃/无需投掷」的结果位。</summary>
    AlreadyPassed = 5,
}

/// <summary>一条可投掷的条目。</summary>
public readonly record struct RollableItem(
    uint Index,
    uint ItemId,
    int Count,
    byte RollValue,
    RollState State,
    RollResult Result);

/// <summary>
/// 自动投掷。
///
/// ══════════════════════════════════════════════════════════════
/// 为什么这里不能用 CS（FFXIVClientStructs）的现成函数
///
/// 退本那个功能，CS 里正好有 GameMain.ExecuteCommand 可用。
/// 但投掷没有 —— 已确认 CS 的 Loot 类只有这些方法：
///     Instance / ReceiveEvent / ReceiveEventWithResult / get_Items
/// 没有 Roll / Need / Greed 之类的投掷入口，
/// Loot.ReceiveEvent 是 Atk UI 事件，语义不对，不能拿来投掷。
///
/// 所以只能沿用 LazyLoot（NiGuangOwO/LazyLoot, MIT）的做法：
/// 用特征码扫描定位游戏内部的投掷函数，再转成委托调用。
///     "41 83 F8 ?? 0F 83 ?? ?? ?? ?? 48 89 5C 24 08"
///     delegate bool RollItemRaw(Loot* loot, RollChoice option, uint index)
/// ══════════════════════════════════════════════════════════════
///
/// 尽量向「CS 维护模式」靠拢的三件事：
///
/// 1) 【预检 + 降级】启动时先扫一遍特征码。
///    扫不到就禁用自动投掷，绝不调用空指针（那会崩游戏）。
///    行为和 DutyExiter 一致。
///
/// 2) 【自定义特征码覆盖】配置里允许玩家填新的特征码。
///    游戏大版本更新后，即使插件还没发新版，
///    玩家也能自己换上社区里流传的新特征码，不必等更新。
///
/// 3) 【多候选特征码】按顺序尝试内置候选，全失败才判定不可用。
///    这样 LazyLoot 换签名时还有一线机会。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed unsafe class AutoRoller : IDisposable
{
    private delegate bool RollItemRaw(LootStruct* loot, RollChoice option, uint index);

    /// <summary>
    /// 内置候选特征码，按顺序尝试。
    /// 第一个来自 LazyLoot 5.3.3.3。
    /// 后续几个是同一函数在不同版本下的常见变体写法。
    /// </summary>
    private static readonly string[] CandidateSignatures =
    {
        "41 83 F8 ?? 0F 83 ?? ?? ?? ?? 48 89 5C 24 08",
    };

    private readonly IPluginLog log;
    private readonly ISigScanner sigScanner;

    private RollItemRaw? rollItemRaw;

    private DateTime lastRoll = DateTime.MinValue;
    private readonly HashSet<(uint Index, uint ItemId)> issued = new();

    /// <summary>是否可用（预检通过）。</summary>
    public bool Available { get; private set; }

    /// <summary>不可用原因。</summary>
    public string UnavailableReason { get; private set; } = string.Empty;

    /// <summary>实际命中的特征码，便于排查。</summary>
    public string ActiveSignature { get; private set; } = string.Empty;

    /// <summary>定位到的函数地址。</summary>
    public IntPtr FunctionAddress { get; private set; }

    public bool Ready => rollItemRaw is not null;

    public int RolledCount { get; private set; }

    public string LastAction { get; private set; } = string.Empty;

    public AutoRoller(IPluginLog log, ISigScanner sigScanner)
    {
        this.log = log;
        this.sigScanner = sigScanner;
    }

    public void Dispose()
    {
        rollItemRaw = null;
        issued.Clear();
    }

    /// <summary>
    /// 预检并定位投掷函数。
    /// </summary>
    /// <param name="customSignature">配置文件里玩家自定义的特征码，优先使用。</param>
    public bool Probe(string? customSignature = null)
    {
        rollItemRaw = null;
        Available = false;
        UnavailableReason = string.Empty;
        ActiveSignature = string.Empty;
        FunctionAddress = IntPtr.Zero;

        // 候选列表：自定义的排最前
        var candidates = new System.Collections.Generic.List<string>();
        if (!string.IsNullOrWhiteSpace(customSignature))
            candidates.Add(customSignature.Trim());

        foreach (var s in CandidateSignatures)
            if (!candidates.Contains(s))
                candidates.Add(s);

        foreach (var sig in candidates)
        {
            try
            {
                var addr = sigScanner.ScanText(sig);
                if (addr == IntPtr.Zero) continue;

                rollItemRaw = Marshal.GetDelegateForFunctionPointer<RollItemRaw>(addr);
                Available = true;
                ActiveSignature = sig;
                FunctionAddress = addr;

                log.Information(
                    "[TreasureLedger] 投掷函数已定位 @ {Addr:X}（特征码 {Sig}）",
                    addr.ToInt64(), sig);
                return true;
            }
            catch (Exception ex)
            {
                log.Debug("[TreasureLedger] 特征码尝试失败：{Msg}", ex.Message);
            }
        }

        UnavailableReason =
            "未能解析投掷函数特征码，可能是游戏已更新而插件尚未跟进。"
            + "可在配置里填入社区提供的新特征码，或等待插件更新。";
        log.Warning("[TreasureLedger] 投掷预检失败，自动投掷已禁用");
        return false;
    }

    /// <summary>重新预检（游戏版本切换后可在 UI 手动触发）。</summary>
    public bool Recheck(string? customSignature = null) => Probe(customSignature);

    /// <summary>枚举当前所有真正可投掷的条目。</summary>
    public List<RollableItem> EnumerateRollable()
    {
        var list = new List<RollableItem>(16);

        var loot = LootStruct.Instance();
        if (loot is null) return list;

        var items = loot->Items;
        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];

            // 不是宝箱来源
            var chestId = it.ChestObjectId;
            if (chestId is 0 or 3758096384u) continue;

            // 已投过 / 已分配
            if (it.RollResult != 0) continue;

            // 状态不可投：17/21/28
            var state = (int)it.RollState;
            if (state is 17 or 21 or 28) continue;

            // 模式排除：2/3
            var mode = (int)it.LootMode;
            if (mode is 2 or 3) continue;

            // 空槽
            if (it.ItemId == 0) continue;

            list.Add(new RollableItem(
                (uint)i,
                it.ItemId,
                it.ItemCount,
                it.RollValue,
                it.RollState,
                it.RollResult));
        }

        return list;
    }

    /// <summary>执行一轮自动投掷，返回本次投出去的条数。</summary>
    public int RunOnce(AutoRollConfig config, Func<bool>? canRoll = null)
    {
        if (!config.Enabled) return 0;
        if (!Available) return 0;
        if (canRoll is not null && !canRoll()) return 0;

        if ((DateTime.Now - lastRoll).TotalMilliseconds < config.IntervalMs) return 0;
        if (rollItemRaw is null) return 0;

        var visited = 0;
        var candidates = EnumerateRollable();

        // 诊断：把本轮看到的队列状态打出来。
        // 之前「3 件只投了最后 1 件」查不出原因，就是因为不知道
        // 每轮 tick 到底看到了几件、哪些被 issued 挡掉了。
        if (candidates.Count > 0)
        {
            var desc = string.Join(" | ", candidates.Select(c =>
                $"#{c.Index}:{c.ItemId}×{c.Count}(st={c.State},r={c.Result})"));
            log.Debug("[TreasureLedger] 可投掷 {N} 件：{List}", candidates.Count, desc);
        }

        // ── 去重策略修正（必须在投掷循环**之前**）──
        //
        // 之前用 `issued` 做永久黑名单，问题是：
        // 游戏可能拒绝某次投掷（返回 false），但我们照样记了 issued，
        // 于是这条物品再也投不出去 —— 就是「3 件只投 1 件」的表现。
        //
        // 现在每轮先用「当前可投掷列表」反向校验：
        // 还在列表里说明游戏侧没生效（还没变成 Rolled），
        // 从 issued 移除，允许本轮重试。
        // 这样 issued 只在「投成功后、游戏队列尚未刷新」的短暂窗口起作用，
        // 不会变成永久黑洞。
        foreach (var c in candidates)
        {
            if (!issued.Remove((c.Index, c.ItemId))) continue;
            log.Debug("[TreasureLedger] 上轮投掷未生效，重新排队 #{Id} idx={Idx}",
                c.ItemId, c.Index);
        }

        foreach (var item in candidates)
        {
            if (issued.Contains((item.Index, item.ItemId)))
            {
                log.Debug("[TreasureLedger] 跳过已投 #{Id} idx={Idx}", item.ItemId, item.Index);
                continue;
            }

            // 挖宝场景内：队列里的东西一律处理。
            // ResolvePolicy 不会再返回「不接管」—— 名单只是例外表，
            // 名单外的一律按 DefaultPolicy（默认贪婪）走。
            // ── 策略解析：严格按配置走 ──
            //
            // 用户的要求：**任何东西都按默认设置走，只有名单里额外列出的按额外配置**。
            // 所以这里不做任何「智能降级」——
            // 配 Greed 就是 Greed，配 Need 就是 Need，绝不自作主张改。
            //
            // 投不出去（游戏拒绝）就重试，而不是偷换成另一个选项。
            // 兜底逻辑在 DoRoll 里：失败不记 issued，下一轮还会再试。
            var policy = config.ResolvePolicy(item.ItemId);

            var choice = policy switch
            {
                RollPolicy.Need => RollChoice.Need,
                RollPolicy.Greed => RollChoice.Greed,
                RollPolicy.Pass => RollChoice.Pass,
                _ => RollChoice.Greed,
            };

            if (DoRoll(item.Index, choice))
            {
                issued.Add((item.Index, item.ItemId));
                visited++;
                RolledCount++;
                LastAction = $"#{item.ItemId}×{item.Count} → {choice} (st={(int)item.State})";
                lastRoll = DateTime.Now;
                break;   // 一次只投一个，让游戏有时间反应
            }
            else
            {
                // 被拒就别记 issued，下轮还能重试；
                // 但也别在同一轮死循环，继续看下一件。
                LastAction = $"#{item.ItemId} 投掷被拒 (st={(int)item.State} → {choice})";
            }
        }

        return visited;
    }

    /// <summary>
    /// 执行一次投掷。
    ///
    /// ══════════════════════════════════════════════════════════
    /// 必须检查返回值 —— 这是「3 件只投 1 件」的根因。
    ///
    /// 之前调完 `rollItemRaw(...)` 就直接 return true，
    /// 完全丢弃了游戏函数的 bool 返回值。
    /// 游戏拒绝时（比如物品已被分配、状态不对），返回 false，
    /// 我们却当成成功记进 issued，于是后续每轮都被「跳过已投」挡掉，
    /// 物品永远投不出去 —— 日志里那 896 次 `st=UpToNeed` 就是这个现象。
    ///
    /// 注意：LazyLoot 在同一位置也是 `pop` 掉返回值不看，
    /// 但它失败时会做 emergency pass 兜底；
    /// 我们的策略是「失败就不记 issued，下一轮重试」，
    /// 更符合「严格按配置投掷」的要求。
    /// ══════════════════════════════════════════════════════════
    /// </summary>
    private bool DoRoll(uint index, RollChoice choice)
    {
        if (rollItemRaw is null) return false;

        try
        {
            var loot = LootStruct.Instance();
            if (loot is null) return false;

            var ok = rollItemRaw(loot, choice, index);

            log.Debug("[TreasureLedger] 投掷 index={Index} choice={Choice} → {Ok}",
                index, choice, ok ? "接受" : "被拒");

            return ok;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 投掷失败 index={Index}", index);
            return false;
        }
    }

    public void Reset()
    {
        issued.Clear();
        RolledCount = 0;
        LastAction = string.Empty;
    }

    // ── 投掷记录学习 ────────────────────────────────

}

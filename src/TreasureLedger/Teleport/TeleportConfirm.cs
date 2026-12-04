using System;
using System.Text.RegularExpressions;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace TreasureLedger.Teleport;

/// <summary>
/// 传送邀请自动确认。
///
/// 挖宝时队友频繁发传送邀请，每次都要手点确认，很烦。
/// 这个模块在「检测到自己在寻宝队伍」时自动点「是」。
///
/// ══════════════════════════════════════════════════════════════
/// 实测踩过的坑（v0.1.0.146 修复）
///
/// 1) 【旧正则一条都匹配不上】—— 这是「开了开关却没反应」的主因。
///    游戏实际弹出的文案是：
///        要接受前往“多玛飞地”的传送邀请吗？
///    而旧版列的是「收到…传送邀请」「去往…的传送邀请」「传送…接受」，
///    三条都要求关键词的顺序/用词与真实文案不符，全部落空。
///    正则是「全不中」而不是「中错」，所以开关打开也永远看不到动作。
///
/// 2) 【PostSetup 时读不到文本】
///    只在 PostSetup 读一次 AtkValues，若那一刻文本还没写入就永久错过。
///    改为：PostSetup / PostRefresh 记下「待处理」，随后由 Tick 在
///    最多 2 秒的窗口内反复重试，读到就立刻处理。
///
/// 3) 【读文本的顺序不对】
///    AtkValues[0] 在某些提示框里不是提示文本。
///    改为三级回退：文本节点 PromptText → AtkValues[0] → AtkValueSpan[0]。
///
/// 4) 【失败静默】
///    以前不点也不留痕，无法判断是「没匹配」还是「没触发」。
///    现在每次看到确认框都会记下原文与不点的原因，UI 里直接可查。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public sealed class TeleportConfirm : IDisposable
{
    private readonly IPluginLog log;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly IGameGui gameGui;

    private const string YesnoAddon = "SelectYesno";

    /// <summary>确认框出现后，最长等这么久去读出文本。</summary>
    private static readonly TimeSpan ReadWindow = TimeSpan.FromSeconds(2);

    /// <summary>重试读文本的间隔（每帧都读没必要）。</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(80);

    /// <summary>
    /// 传送邀请对话的正则。
    ///
    /// 以实测文案为基准：
    ///   中文：要接受前往“多玛飞地”的传送邀请吗？
    ///   日文：…へのテレポ申請を受け入れますか？
    ///   英文：Accept the teleport invitation to …?
    ///
    /// 第一条是核心判据（「传送邀请」四字相连），其余是各语言兜底。
    /// 注意不要把「传送魔纹」误判进来 —— 那不在 SelectYesno 里，无风险。
    /// </summary>
    private static readonly Regex[] TeleportPatterns =
    {
        // ── 中文（实测文案，必须最常见）──
        new(@"传送邀请", RegexOptions.Compiled),
        new(@"要接受前往.*的传送邀请", RegexOptions.Compiled),
        new(@"要接受.*(传送|テレポ|teleport)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(接受|同意).{0,12}(传送邀请|传送)", RegexOptions.Compiled),
        new(@"前往.{0,40}的传送", RegexOptions.Compiled),

        // ── 日文 ──
        new(@"テレポ.{0,10}(申請|受け入れ|よろしい)", RegexOptions.Compiled),
        new(@"(申請|受け入れ).{0,10}テレポ", RegexOptions.Compiled),

        // ── 英文 ──
        new(@"(?i)(accept|receive|allow).{0,30}teleport", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?i)teleport.{0,30}(invitation|request|invite)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
    };

    /// <summary>是否启用（由外部根据「是否在寻宝队伍」控制）。</summary>
    public bool Armed { get; set; }

    /// <summary>启用/未启用的原因说明，给 UI 直接显示。</summary>
    public string ArmedReason { get; set; } = "未初始化";

    /// <summary>最近一次被自动确认的对话文本。</summary>
    public string LastPrompt { get; private set; } = string.Empty;

    /// <summary>最近一次看到的确认框原文（不管有没有点）。</summary>
    public string LastSeenPrompt { get; private set; } = string.Empty;

    /// <summary>最近一次看到了确认框却没点的原因。</summary>
    public string LastSkipReason { get; private set; } = string.Empty;

    /// <summary>累计看到确认框的次数。</summary>
    public int SeenCount { get; private set; }

    /// <summary>累计自动确认次数。</summary>
    public int ConfirmCount { get; private set; }

    /// <summary>最近一次动作时间。</summary>
    public DateTime LastActionAt { get; private set; } = DateTime.MinValue;

    /// <summary>触发时回调（用于聊天栏提醒）。</summary>
    public event Action<string>? Confirmed;

    // ── 待处理状态 ──
    private DateTime pendingSince = DateTime.MinValue;
    private DateTime lastRetry = DateTime.MinValue;

    /// <summary>上一次把「被拦截原因」写进日志的时间，避免每次邀请刷屏。</summary>
    private DateTime lastBlockedLog = DateTime.MinValue;

    public TeleportConfirm(IPluginLog log, IAddonLifecycle addonLifecycle, IGameGui gameGui)
    {
        this.log = log;
        this.addonLifecycle = addonLifecycle;
        this.gameGui = gameGui;

        // 确认框出现 → 记下待处理，实际读文本与点击交给 Tick
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, YesnoAddon, OnYesnoShown);
        // 有些提示框是复用同一个 Addon 刷新内容，不会重新 Setup
        addonLifecycle.RegisterListener(AddonEvent.PostRefresh, YesnoAddon, OnYesnoShown);
    }

    public void Dispose()
    {
        addonLifecycle.UnregisterListener(AddonEvent.PostSetup, YesnoAddon, OnYesnoShown);
        addonLifecycle.UnregisterListener(AddonEvent.PostRefresh, YesnoAddon, OnYesnoShown);
    }

    private void OnYesnoShown(AddonEvent type, AddonArgs args)
    {
        // 只登记，不在这里读文本 —— Setup 那一刻文本往往还没写好
        pendingSince = DateTime.Now;
        lastRetry = DateTime.MinValue;
    }

    /// <summary>
    /// 每帧调用（开销极小：没有待处理时立刻返回）。
    /// 在确认框出现后的短窗口内重试读出文本，读到就判定并执行。
    /// </summary>
    public unsafe void Tick()
    {
        if (pendingSince == DateTime.MinValue) return;

        // 超过窗口还没读到文本 → 放弃这一次，避免以后误点别的框
        if (DateTime.Now - pendingSince > ReadWindow)
        {
            pendingSince = DateTime.MinValue;
            return;
        }

        if (DateTime.Now - lastRetry < RetryInterval) return;
        lastRetry = DateTime.Now;

        var unit = FindYesno();
        if (unit is null)
        {
            pendingSince = DateTime.MinValue;
            return;
        }

        var text = ReadPrompt(unit);
        if (string.IsNullOrWhiteSpace(text)) return;   // 还没渲染好，继续等

        // ── 关键：先判开关，未启用就不要丢掉这次的确认框 ──
        // 之前这里无条件 pendingSince = MinValue，导致「刚重载/证据还没恢复」
        // 的那一次邀请被永久吞掉，等 Armed 变 true 时已经晚了。
        if (!Armed)
        {
            if (!string.Equals(text, LastSeenPrompt, StringComparison.Ordinal))
            {
                LastSeenPrompt = text;
                log.Debug("[TreasureLedger] 确认框出现（未启用）：{Text}", text);
            }

            LastSkipReason = "未启用：" + ArmedReason;

            // 同一原因 5 秒内只记一次，避免每次邀请刷屏，
            // 但一定要留痕 —— 否则「开了没反应」又变成无迹可查。
            if (DateTime.Now - lastBlockedLog > TimeSpan.FromSeconds(5))
            {
                lastBlockedLog = DateTime.Now;
                log.Information(
                    "[TreasureLedger] 检测到传送邀请但未自动确认：{Text}｜原因：{Reason}",
                    text, ArmedReason);
            }

            // 留在窗口内继续重试，Armed 一旦变 true 就立刻点
            return;
        }

        pendingSince = DateTime.MinValue;
        SeenCount++;

        if (!string.Equals(text, LastSeenPrompt, StringComparison.Ordinal))
        {
            LastSeenPrompt = text;
            log.Debug("[TreasureLedger] 确认框出现：{Text}", text);
        }

        if (!IsTeleportPrompt(text))
        {
            LastSkipReason = "文本不像传送邀请，未处理";
            log.Debug("[TreasureLedger] 确认框不是传送邀请，跳过：{Text}", text);
            return;
        }

        try
        {
            LastPrompt = text;
            LastActionAt = DateTime.Now;

            // callbackValue = 0 → 点「是」
            ((AtkUnitBase*)unit)->FireCallbackInt(0);

            ConfirmCount++;
            LastSkipReason = string.Empty;

            log.Information("[TreasureLedger] 已自动确认传送：{Text}", text);
            Confirmed?.Invoke(text);
        }
        catch (Exception ex)
        {
            LastSkipReason = "点击失败：" + ex.Message;
            log.Error(ex, "[TreasureLedger] 自动确认传送失败");
        }
    }

    /// <summary>取当前可见的 SelectYesno。</summary>
    private unsafe AtkUnitBase* FindYesno()
    {
        try
        {
            var mgr = RaptureAtkUnitManager.Instance();
            if (mgr is null) return null;

            var unit = mgr->GetAddonByName(YesnoAddon, 1);
            if (unit is null) return null;
            if (!unit->IsVisible) return null;

            return unit;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 从 SelectYesno 里读提示文本。
    /// 三级回退，越靠前越可靠：
    ///   1. 文本节点 PromptText（已经渲染出来的就是玩家看到的）
    ///   2. AtkValues[0] 的字符串
    ///   3. AtkValueSpan[0] 的字符串
    /// </summary>
    private static unsafe string ReadPrompt(AtkUnitBase* unit)
    {
        // ① 文本节点
        try
        {
            var addon = (AddonSelectYesno*)unit;
            var node = addon->PromptText;
            if (node is not null)
            {
                var s = node->NodeText.ToString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        }
        catch { }

        // ② AtkValues[0]
        try
        {
            if (unit->AtkValues is not null && unit->AtkValuesCount > 0)
            {
                var val = unit->AtkValues[0];
                if (val.Type == AtkValueType.String)
                {
                    var s = val.String.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
        }
        catch { }

        // ③ AtkValueSpan[0]
        try
        {
            var addon = (AddonSelectYesno*)unit;
            var span = addon->AtkValuesSpan;
            if (!span.IsEmpty)
            {
                var val = span[0];
                if (val.Type == AtkValueType.String)
                {
                    var s = val.String.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
        }
        catch { }

        return string.Empty;
    }

    private static bool IsTeleportPrompt(string text)
    {
        foreach (var r in TeleportPatterns)
        {
            try { if (r.IsMatch(text)) return true; }
            catch { }
        }
        return false;
    }

    /// <summary>手动测试：对当前确认框点「是」（不受 Armed 限制）。</summary>
    public unsafe bool ForceYes()
    {
        try
        {
            var unit = FindYesno();
            if (unit is null) return false;

            var text = ReadPrompt(unit);
            LastSeenPrompt = text;
            LastPrompt = text;
            LastActionAt = DateTime.Now;

            unit->FireCallbackInt(0);
            ConfirmCount++;
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 强制确认失败");
            return false;
        }
    }

    /// <summary>读出当前确认框文本（测试按钮用，确认匹配规则是否命中）。</summary>
    public unsafe string ProbeCurrentPrompt(out bool matched)
    {
        matched = false;
        try
        {
            var unit = FindYesno();
            if (unit is null) return string.Empty;

            var text = ReadPrompt(unit);
            LastSeenPrompt = text;
            matched = IsTeleportPrompt(text);
            return text;
        }
        catch
        {
            return string.Empty;
        }
    }
}

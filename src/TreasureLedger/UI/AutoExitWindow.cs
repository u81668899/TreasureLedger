using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TreasureLedger.Maps;

namespace TreasureLedger.UI;

/// <summary>
/// 自动退出设置页。
/// 与自动投掷完全独立 —— 两者的开关、逻辑、循环都分开。
/// </summary>
public sealed class AutoExitWindow
{
    private readonly Configuration config;
    private readonly AutoExiter exiter;
    private readonly DutyExiter dutyExiter;
    private readonly VaultProbe probe;
    private readonly Action saveConfig;

    public AutoExitWindow(
        Configuration config,
        AutoExiter exiter,
        DutyExiter dutyExiter,
        VaultProbe probe,
        Action saveConfig)
    {
        this.config = config;
        this.exiter = exiter;
        this.dutyExiter = dutyExiter;
        this.probe = probe;
        this.saveConfig = saveConfig;
    }

    public void Draw()
    {
        UiKit.BlockHeader("当前状态");
        DrawStatus();

        UiKit.BlockHeader("退出条件");
        DrawSettings();

        UiKit.BlockHeader("测试");
        DrawTest();
    }

    private void DrawStatus()
    {
        var ecfg = config.AutoExit;

        if (!ecfg.Enabled)
        {
            ImGui.TextDisabled("自动退出：未启用");
            return;
        }

        // 实时探测
        int chests = 0, pending = 0;
        try
        {
            chests = probe.CountUnopenedChests();
            pending = probe.CountPendingRolls();
        }
        catch { }

        ImGui.Text($"未开宝箱：{chests}");
        ImGui.Text($"待投掷：{pending}");

        var state = exiter.State;
        var color = state switch
        {
            AutoExitState.Waiting => new Vector4(1f, 0.8f, 0.3f, 1f),
            AutoExitState.Exited => new Vector4(0.4f, 0.9f, 0.4f, 1f),
            _ => new Vector4(0.65f, 0.65f, 0.65f, 1f),
        };

        var label = state switch
        {
            AutoExitState.Waiting => "等待中",
            AutoExitState.Exited => "已退出",
            _ => "待机",
        };

        ImGui.TextColored(color, $"状态：{label}");

        if (exiter.LastReason.Length > 0)
            ImGui.TextDisabled(exiter.LastReason);

        ImGui.TextDisabled($"退本命令已发送 {dutyExiter.LeaveCount} 次");
    }

    private void DrawSettings()
    {
        var ecfg = config.AutoExit;

        var enabled = ecfg.Enabled;
        if (UiKit.Option("启用自动退出", ref enabled,
                "宝库清空后自动离开副本，省得手动退本。\n未启用时完全不动游戏。"))
        {
            ecfg.Enabled = enabled;
            saveConfig();
        }

        if (!ecfg.Enabled) return;

        ImGui.Spacing();

        // 退本可用性（CS 特征码预检）
        if (!dutyExiter.Available)
        {
            ImGui.TextColored(UiKit.Danger, "退本功能不可用");
            ImGui.TextWrapped(dutyExiter.UnavailableReason);
            ImGui.Spacing();
        }

        var requireBottom = ecfg.RequireBottom;
        if (UiKit.Option("必须下底过才退出", ref requireBottom,
                "只有这一趟下底过才自动退。\n防止普通进洞（还没到底）时被误触发。"))
        {
            ecfg.RequireBottom = requireBottom;
            saveConfig();
        }

        var requireRolls = ecfg.RequireRollsFinished;
        if (UiKit.Option("必须投掷全部结束才退出", ref requireRolls,
                "场上还有待投掷的物品时不退，免得漏 roll。"))
        {
            ecfg.RequireRollsFinished = requireRolls;
            saveConfig();
        }

        var wait = ecfg.WaitSeconds;
        ImGui.TextColored(UiKit.TextMuted, "退出前等待");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(140);
        if (ImGui.SliderInt("##ew", ref wait, 3, 60, $"{wait} 秒"))
        {
            ecfg.WaitSeconds = wait;
            saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("条件满足后再等这么久才退，\n避免刚打完、箱子还没刷出来就退了。");

        var notify = ecfg.NotifyBeforeExit;
        if (UiKit.Option("退出前在聊天栏提示", ref notify,
                "退本之前在聊天栏打一行提示，方便确认是插件退的。"))
        {
            ecfg.NotifyBeforeExit = notify;
            saveConfig();
        }

        ImGui.Spacing();
        UiKit.HintTip("触发条件：下底过 + 无未开宝箱 + 无待投掷",
            "三个条件同时满足才会退：\n"
            + "· 这一趟下底过（可在上面关掉）\n"
            + "· 场上没有未开启的宝箱\n"
            + "· 没有还在等投掷的物品（可在上面关掉）");
    }

    private void DrawTest()
    {
        if (UiKit.ButtonWithTip("立即退出副本", "不管条件，直接调用退本命令。\n用于测试退本功能是否正常。"))
        {
            dutyExiter.RequestExit();
        }

        ImGui.SameLine();
        if (UiKit.ButtonWithTip("重置退出状态", "把自动退出的内部状态清零，\n下次条件满足时会重新计时。"))
        {
            exiter.Reset();
        }

        if (dutyExiter.LastResult.Length > 0)
            ImGui.TextDisabled("最近：" + dutyExiter.LastResult);

        if (!dutyExiter.Available)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("重新预检##exitprobe"))
                dutyExiter.Recheck();
        }
    }
}

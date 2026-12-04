using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TreasureLedger.Teleport;

namespace TreasureLedger.UI;

/// <summary>传送提醒与自动确认设置页。</summary>
public sealed class TeleportWindow
{
    private readonly Configuration config;
    private readonly TeleportConfirm confirm;
    private readonly TreasurePartyDetector party;
    private readonly Action saveConfig;

    public TeleportWindow(
        Configuration config,
        TeleportConfirm confirm,
        TreasurePartyDetector party,
        Action saveConfig)
    {
        this.config = config;
        this.confirm = confirm;
        this.party = party;
        this.saveConfig = saveConfig;
    }

    public void Draw()
    {
        UiKit.BlockHeader("当前状态");
        DrawStatus();

        UiKit.BlockHeader("自动确认设置");
        DrawSettings();

        UiKit.BlockHeader("测试");
        DrawTest();
    }

    private void DrawStatus()
    {
        ImGui.TextDisabled("当前状态");
        ImGui.Spacing();

        var inParty = party.InParty;
        var isTreasure = party.IsTreasureParty(config.Teleport.TreasureEvidenceMinutes);

        ImGui.Text($"小队：{(inParty ? $"在队伍中（{party.PartySize} 人）" : "单人")}");

        // 招募信息（软证据）
        if (party.JoinedTitle.Length > 0 || party.JoinedDescription.Length > 0)
        {
            if (party.JoinedTitle.Length > 0)
                ImGui.Text($"招募标题：{party.JoinedTitle}");
            if (party.JoinedDescription.Length > 0)
                ImGui.TextWrapped($"招募简介：{party.JoinedDescription}");

            if (party.HasRecruitHint)
                ImGui.TextColored(new Vector4(0.5f, 0.8f, 0.9f, 1f), $"招募提示：{party.RecruitHintReason}");
        }

        // 硬证据
        if (party.LastHardEvidence != DateTime.MinValue)
        {
            var ago = (int)(DateTime.Now - party.LastHardEvidence).TotalMinutes;
            ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1f),
                $"挖宝证据：{party.LastEvidence}（{ago} 分钟前）");
            ImGui.TextDisabled($"累计 {party.HardEvidenceCount} 次");
        }

        ImGui.Text($"挖宝小队判定：{(isTreasure ? "是" : "否")}");
        ImGui.TextDisabled(party.VerdictText(config.Teleport.TreasureEvidenceMinutes));

        if (confirm.Armed)
            ImGui.TextColored(new Vector4(0.4f, 0.9f, 0.4f, 1f), "自动确认：已启用");
        else
            ImGui.TextColored(new Vector4(1f, 0.6f, 0.3f, 1f), "自动确认：未生效");

        // 为什么没生效 —— 直接给结论，不让用户猜
        if (confirm.ArmedReason.Length > 0)
            ImGui.TextWrapped("　→ " + confirm.ArmedReason);

        ImGui.TextDisabled($"累计监测到确认框 {confirm.SeenCount} 次");

        if (confirm.ConfirmCount > 0)
        {
            ImGui.TextDisabled($"已确认 {confirm.ConfirmCount} 次");
            if (confirm.LastPrompt.Length > 0)
                ImGui.TextWrapped("最近确认：" + confirm.LastPrompt);
        }

        if (confirm.LastSeenPrompt.Length > 0)
            ImGui.TextDisabled("最近确认框原文：" + confirm.LastSeenPrompt);

        if (confirm.LastSkipReason.Length > 0)
            ImGui.TextColored(new Vector4(1f, 0.6f, 0.3f, 1f), "最近未处理原因：" + confirm.LastSkipReason);
    }

    private void DrawSettings()
    {
        ImGui.TextDisabled("传送提醒");
        ImGui.Spacing();

        var cfg = config.Teleport;

        var notify = cfg.EnableNotify;
        if (ImGui.Checkbox("收到传送邀请时在聊天栏提醒##t1", ref notify))
        {
            cfg.EnableNotify = notify;
            saveConfig();
        }

        var auto = cfg.EnableAutoConfirm;
        if (ImGui.Checkbox("自动点击确认##t2", ref auto))
        {
            cfg.EnableAutoConfirm = auto;
            saveConfig();
        }

        if (cfg.EnableAutoConfirm)
        {
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1f, 0.75f, 0.3f, 1f), "会替你做决定，请确认场景");
        }

        var only = cfg.OnlyInTreasureParty;
        if (ImGui.Checkbox("只在挖宝队伍中生效##t3", ref only))
        {
            cfg.OnlyInTreasureParty = only;
            saveConfig();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("（默认需判定为挖宝队伍才生效；不生效原因见上方状态）");

        var window = cfg.TreasureEvidenceMinutes;
        ImGui.SetNextItemWidth(140);
        if (ImGui.SliderInt("证据有效期(分)##t4", ref window, 30, 480))
        {
            cfg.TreasureEvidenceMinutes = window;
            saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("打过挖宝怪、进过宝库之后，这段时间内仍算挖宝小队");
    }

    private void DrawTest()
    {
        ImGui.TextDisabled("测试");

        if (ImGui.Button("对当前确认框点「是」##tt1"))
            confirm.ForceYes();

        ImGui.SameLine();
        if (ImGui.Button("识别当前确认框##tt3"))
        {
            var text = confirm.ProbeCurrentPrompt(out var matched);
            lastProbe = text.Length == 0
                ? "当前没有可见的确认框"
                : $"原文：{text}\n判定：{(matched ? "是传送邀请，会自动点「是」" : "不是传送邀请，不会处理")}";
        }

        ImGui.SameLine();
        if (ImGui.Button("查看识别规则##tt2"))
            ImGui.OpenPopup("##teleportrules");

        if (lastProbe.Length > 0)
            ImGui.TextWrapped(lastProbe);

        DrawRulesPopup();
    }

    private string lastProbe = string.Empty;

    private void DrawRulesPopup()
    {
        if (!ImGui.BeginPopup("##teleportrules")) return;

        ImGui.TextDisabled("识别为传送邀请的对话文本：");
        ImGui.Separator();
        ImGui.Text("中文（实测）：要接受前往“多玛飞地”的传送邀请吗？");
        ImGui.Text("判据：「传送邀请」四字相连即命中");
        ImGui.Text("中文兜底：要接受…传送 / 前往…的传送");
        ImGui.Text("日文：テレポ…申請 / 受け入れ");
        ImGui.Text("英文：accept…teleport / teleport…invitation");
        ImGui.Spacing();
        ImGui.TextDisabled("匹配到才会自动点「是」，其他确认框不动。");
        ImGui.Spacing();
        ImGui.TextDisabled("若一直不点，请点「识别当前确认框」看原文。");

        ImGui.EndPopup();
    }
}

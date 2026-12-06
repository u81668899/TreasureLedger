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
        var cfg = config.Teleport;

        var notify = cfg.EnableNotify;
        if (UiKit.Option("收到传送邀请时提醒", ref notify,
                "队友发来传送邀请时，在聊天栏打一行提示。"))
        {
            cfg.EnableNotify = notify;
            saveConfig();
        }

        var auto = cfg.EnableAutoConfirm;
        if (UiKit.Option("自动点击确认", ref auto,
                "检测到是传送邀请时，自动点「是」。\n\n"
                + "只在匹配到传送关键词时才动手，其他确认框一律不碰。\n"
                + "这个操作为你做出决定，请确认场景后再开。"))
        {
            cfg.EnableAutoConfirm = auto;
            saveConfig();
        }

        var only = cfg.OnlyInTreasureParty;
        if (UiKit.Option("只在挖宝队伍中生效", ref only,
                "只有判定为「挖宝小队」时才自动确认，避免误确认别的邀请。\n\n"
                + "判定依据：在小队里 + 有挖宝证据（进过宝库、打过宝图怪、\n"
                + "出现传送魔纹、招募像挖宝队等）。不生效的具体原因看上方状态。"))
        {
            cfg.OnlyInTreasureParty = only;
            saveConfig();
        }

        var window = cfg.TreasureEvidenceMinutes;
        ImGui.TextColored(UiKit.TextMuted, "证据有效期");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160);
        if (ImGui.SliderInt("##t4", ref window, 30, 480, $"{window} 分"))
        {
            cfg.TreasureEvidenceMinutes = window;
            saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("打过挖宝怪、进过宝库之后，这段时间内仍算挖宝小队。");
    }

    private void DrawTest()
    {
        if (ImGui.Button("对当前确认框点「是」##tt1"))
            confirm.ForceYes();

        ImGui.SameLine();
        if (UiKit.ButtonWithTip("识别当前确认框",
                "读出当前确认框的原文，并告诉你它会不会被自动点。\n"
                + "如果该点却没点，点这个看原文，就知道是没匹配还是没触发。"))
        {
            var text = confirm.ProbeCurrentPrompt(out var matched);
            lastProbe = text.Length == 0
                ? "当前没有可见的确认框"
                : $"原文：{text}\n判定：{(matched ? "是传送邀请，会自动点「是」" : "不是传送邀请，不会处理")}";
        }

        ImGui.SameLine();
        if (UiKit.ButtonWithTip("查看识别规则",
                "列出哪些对话文本会被当成传送邀请。"))
        {
            ImGui.OpenPopup("##teleportrules");
        }

        if (lastProbe.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(UiKit.TextMuted, lastProbe);
        }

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

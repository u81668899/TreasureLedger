using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TreasureLedger.Items;
using TreasureLedger.Loot;

namespace TreasureLedger.UI;

/// <summary>自动投掷设置页。</summary>
public sealed class AutoRollWindow
{
    private readonly Configuration config;
    private readonly AutoRoller roller;
    private readonly ItemCatalog catalog;
    private readonly Action saveConfig;
    private readonly Action onDataChanged;
    private readonly Maps.TreasureContext? treasureContext;

    // 手动添加物品到名单
    private string addItemInput = string.Empty;
    private uint addItemResolved;
    private string addItemResolvedName = string.Empty;

    public AutoRollWindow(
        Configuration config,
        AutoRoller roller,
        ItemCatalog catalog,
        Action saveConfig,
        Action onDataChanged,
        Maps.TreasureContext? treasureContext = null)
    {
        this.config = config;
        this.roller = roller;
        this.catalog = catalog;
        this.saveConfig = saveConfig;
        this.onDataChanged = onDataChanged;
        this.treasureContext = treasureContext;
    }

    public void Draw()
    {
        var cfg = config.AutoRoll;

        // 开关和状态放最上面，一眼看到有没有生效
        DrawMasterSwitch(cfg);

        UiKit.BlockHeader("投掷设置");

        DrawBasicSettings(cfg);

        UiKit.BlockHeader("物品名单", $"{cfg.ItemPolicies.Count} 件");

        DrawItemList(cfg);
    }

    private void DrawMasterSwitch(AutoRollConfig cfg)
    {
        var enabled = cfg.Enabled;
        if (ImGui.Checkbox("启用自动投掷", ref enabled))
        {
            cfg.Enabled = enabled;
            saveConfig();
        }

        if (!cfg.Enabled)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("（未启用时不会动游戏）");
        }

        // 状态行
        if (roller.Available)
        {
            ImGui.TextDisabled($"投掷函数：已就绪 @ 0x{roller.FunctionAddress.ToInt64():X}　已投 {roller.RolledCount} 次");
        }
        else
        {
            ImGui.TextColored(new Vector4(1f, 0.55f, 0.3f, 1f), "投掷函数：不可用");
            ImGui.TextWrapped(roller.UnavailableReason);
        }

        if (roller.LastAction.Length > 0)
            ImGui.TextDisabled("最近：" + roller.LastAction);
    }

    private void DrawBasicSettings(AutoRollConfig cfg)
    {
        var onlyCtx = cfg.OnlyInTreasureContext;
        if (UiKit.Option("仅在挖宝场景生效", ref onlyCtx,
                "只在这两种情况下自动投掷：\n"
                + "· 在宝库副本里\n"
                + "· 站在野外宝图地图上\n\n"
                + "关掉它会在任何地方都自动 roll —— 不建议。"))
        {
            cfg.OnlyInTreasureContext = onlyCtx;
            saveConfig();
        }

        if (cfg.OnlyInTreasureContext)
            DrawContextWindowChoice(cfg);

        DrawPolicyComboRow("默认策略", "##default", () =>
        {
            var p = cfg.DefaultPolicy;
            if (!DrawPolicyCombo("", "##default2", ref p, allowDefault: false)) return;
            cfg.DefaultPolicy = p;
            saveConfig();
        }, cfg.DefaultPolicy);

        DrawIntervalChoice(cfg);

        DrawListModeNote();
    }

    /// <summary>「标签 + 下拉」一行，省得每处都写一遍 SameLine。</summary>
    private void DrawPolicyComboRow(string label, string id, Action onChange, RollPolicy current)
    {
        ImGui.TextColored(UiKit.TextMuted, label);
        ImGui.SameLine();

        ImGui.SetNextItemWidth(120);
        var p = current;
        if (DrawPolicyCombo("", id, ref p, allowDefault: false))
            onChange();

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("名单外的物品用这个策略");
    }

    /// <summary>
    /// 投掷间隔：0~2000ms，步长 50，直接显示毫秒。
    ///
    /// 之前用的是「很快/快/标准/慢」四档标签 —— 用户反馈那些字没有意义，
    /// 还是得知道具体多少毫秒。现在滑块本身就是毫秒值，显示也直接是 `N ms`。
    /// 步长 50 兼顾可操作性和精度（拖动时不用微调半天）。
    /// </summary>
    private void DrawIntervalChoice(AutoRollConfig cfg)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiKit.TextMuted, "投掷间隔");

        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 4f);

        ImGui.SetNextItemWidth(220);
        var ms = cfg.IntervalMs;

        // 吸附到 50 的整数倍，老配置里是奇怪的值也能对上
        ms = (int)(Math.Round(ms / 50.0) * 50);
        if (ms < 0) ms = 0;
        if (ms > 2000) ms = 2000;

        if (ImGui.SliderInt("##interval", ref ms, 0, 2000, $"{ms} ms"))
        {
            cfg.IntervalMs = ms;
            saveConfig();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("两次投掷之间至少等这么久。\n多人抢同一件东西时建议 500ms 以上。");
    }

    /// <summary>
    /// 野外兜底窗口：5~180 分，步长 5。
    ///
    /// 只在「不在宝图地图上、但刚打过宝图怪」时才起作用。
    /// 之前给了四档文字（15分/30分/1小时/2小时），不好对准想要的时长；
    /// 现在直接给分钟数，步长 5 分钟够用。
    /// </summary>
    private void DrawContextWindowChoice(AutoRollConfig cfg)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiKit.TextMuted, "野外兜底");

        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 4f);

        ImGui.SetNextItemWidth(220);
        var min = cfg.TreasureContextMinutes;

        min = (int)(Math.Round(min / 5.0) * 5);
        if (min < 5) min = 5;
        if (min > 180) min = 180;

        if (ImGui.SliderInt("##ctxwindow", ref min, 5, 180, $"{min} 分"))
        {
            cfg.TreasureContextMinutes = min;
            saveConfig();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("在野外打过宝图怪之后，这段时间内仍算挖宝场景。\n"
                             + "站在宝图地图上时不需要它兜底。");
    }

    /// <summary>
    /// 自定义特征码编辑区。
    ///
    /// 已经搬到「维护」页（见 ConfigWindow.DrawSignatureSection），
    /// 这里保留实现，由插件装配时注入过去。
    /// 它是开发者功能，普通用户永远不该碰，留在自动投掷页只会把那页搅乱。
    /// </summary>
    public void DrawSignatureEditor()
    {
        var cfg = config.AutoRoll;

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiKit.TextMuted, "特征码");
        ImGui.SameLine();

        ImGui.SetNextItemWidth(320f);
        var sig = cfg.CustomSignature;
        if (ImGui.InputTextWithHint("##siginput", "留空则用内置特征码", ref sig, 256))
        {
            cfg.CustomSignature = sig;
            saveConfig();
        }

        ImGui.SameLine();
        if (UiKit.ButtonWithTip("重新检测",
                "用当前填的特征码（或内置的）重新扫描一次投掷函数。\n扫描失败只会禁用自动投掷，不会崩游戏。"))
        {
            roller.Probe(cfg.CustomSignature);
            onDataChanged();
        }

        ImGui.Spacing();

        if (roller.ActiveSignature.Length > 0)
        {
            UiKit.StatusRowTip("当前生效", roller.ActiveSignature,
                "现在实际命中的特征码。\n如果这就是你填的，说明自定义的生效了。",
                UiKit.Ok);
        }
        else
        {
            UiKit.StatusRow("当前生效", "未定位到投掷函数", UiKit.Warn);
        }
    }

    /// <summary>
    /// 名单模式的说明 —— 并入基本设置，不再单独占一个 section。
    ///
    /// 界面上已经不给用户选黑白名单了（那是多余的选择）。
    /// 语义固定：名单内按各自策略，名单外不接管。
    /// </summary>
    /// <summary>
    /// 名单语义说明。
    ///
    /// 这里必须说清楚：名单是**例外表**，不是白名单。
    /// 用户的核心诉求是「挖宝时所有该 roll 的都 roll 掉」，
    /// 名单只是用来把重要的东西单独指定成需求/放弃。
    /// </summary>
    private void DrawListModeNote()
    {
        ImGui.Spacing();
        UiKit.HintTip("挖宝时队列里所有东西都会 roll，名单只用来单独指定",
            "在宝库 / 宝图地图上时，队列里需要 roll 的东西**全部自动 roll**，\n"
            + "不需要逐一加名单 —— 垃圾、材料、宠物默认都按「默认策略」处理。\n\n"
            + "名单是**例外表**，用来：\n"
            + "· 把重要的东西设成「需求」（优先抢）\n"
            + "· 把不想要的东西设成「放弃」（不参与）\n\n"
            + "不在挖宝场景时（普通副本、打怪）完全不接管。");
    }

    private void DrawItemList(AutoRollConfig cfg)
    {
        ImGui.TextDisabled("物品名单：单独指定每件物品的投掷方式");

        DrawBulkAdd(cfg);

        // 添加
        ImGui.SetNextItemWidth(200);
        ImGui.InputText("物品名或ID##rolladd", ref addItemInput, 96);
        ImGui.SameLine();
        if (ImGui.SmallButton("查找##roll"))
            ResolveAdd();

        if (addItemResolved != 0)
        {
            ImGui.TextDisabled($"→ #{addItemResolved}  {addItemResolvedName}");
            ImGui.SameLine();
            if (ImGui.SmallButton("加入名单"))
            {
                if (!cfg.ItemPolicies.ContainsKey(addItemResolved))
                {
                    cfg.ItemPolicies[addItemResolved] = RollPolicy.Default;
                    saveConfig();
                    onDataChanged();
                }
                addItemInput = string.Empty;
                addItemResolved = 0;
                addItemResolvedName = string.Empty;
            }
        }

        ImGui.Spacing();

        // 名单表格
        if (cfg.ItemPolicies.Count == 0)
        {
            ImGui.TextDisabled("名单为空。名单是例外表，不填也能正常 roll。");
            return;
        }

        // ⚠️ 不要给表格限高、也不要 ScrollY。
        //
        // 之前是 BeginTable(..., new Vector2(0, 240)) + ScrollY，
        // 结果表格自己有滚动条、外层窗口也有滚动条 —— 内外两层，
        // 滚轮经常滚错地方，很难用。
        //
        // 现在表格高度由内容决定，只保留表头冻结，
        // 滚动统一交给外层窗口。
        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.SizingStretchProp;

        if (!ImGui.BeginTable("tl-autoroll", 4, flags)) return;

        ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableSetupColumn("ID", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("投掷方式", ImGuiTableColumnFlags.WidthFixed, 110);
        ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 50);
        ImGui.TableHeadersRow();

        uint toRemove = 0;
        foreach (var kv in cfg.ItemPolicies.OrderBy(x => x.Key).ToList())
        {
            ImGui.TableNextRow();
            ImGui.PushID((int)kv.Key);

            ImGui.TableNextColumn();
            var name = catalog.GetName(kv.Key);
            ImGui.TextUnformatted(name.Length > 0 ? name : $"#{kv.Key}");

            ImGui.TableNextColumn();
            ImGui.TextDisabled(kv.Key.ToString());

            ImGui.TableNextColumn();
            var policy = kv.Value;
            if (DrawPolicyCombo("##p", "##pp", ref policy, allowDefault: true))
            {
                cfg.ItemPolicies[kv.Key] = policy;
                saveConfig();
            }

            ImGui.TableNextColumn();
            if (ImGui.SmallButton("移除"))
                toRemove = kv.Key;

            ImGui.PopID();
        }

        ImGui.EndTable();

        if (toRemove != 0)
        {
            cfg.ItemPolicies.Remove(toRemove);
            saveConfig();
            onDataChanged();
        }
    }

    /// <summary>
    /// 批量补充：把宝库里实际会 roll 的东西补进名单。
    ///
    /// ⚠️ 注意这跟「统计清单」是两件完全不同的事：
    ///   · 统计清单（另一个标签页）＝ 记账口径，只记值钱货
    ///   · 这里的投掷名单 ＝ 自动 roll 的点名册，点名了才 roll
    ///
    /// 之前文案把两者混着说，容易误解成「加了很多不该统计的东西」。
    /// 现在说清楚：这里加的只影响 roll，不影响记账。
    /// </summary>
    private void DrawBulkAdd(AutoRollConfig cfg)
    {
        if (ImGui.CollapsingHeader($"名单工具###bulkadd"))
        {
            UiKit.Hint(
                "名单是**例外表**：不在名单里的东西挖宝时也会自动 roll（按默认策略）。\n"
                + "只有你想单独指定「需求」或「放弃」的物品，才需要加进名单。\n\n"
                + "跟「统计清单」完全无关 —— 加这里不影响记账。\n"
                + "下面两个按钮只是方便你从常见物品里挑，不是必须。");

            ImGui.Spacing();

            // ① 内置清单
            var missingBuiltin = RollItemCatalog.All.Count(x => !cfg.ItemPolicies.ContainsKey(x.ItemId));
            if (missingBuiltin > 0)
            {
                if (ImGui.Button($"加入常见物品（缺 {missingBuiltin} 件）##mergebuiltin"))
                {
                    var n = cfg.MergeBuiltinRollItems();
                    saveConfig();
                    onDataChanged();
                    lastBulkMessage = $"已加入 {n} 件（之后可在表里改策略）";
                }
            }
            else
            {
                ImGui.TextColored(UiKit.Ok, "内置清单已全部在名单里");
            }

            // ② 本次实际看到的
            var seen = roller.UnlistedSeen()
                .Where(x => !cfg.ItemPolicies.ContainsKey(x.ItemId))
                .ToList();

            if (seen.Count > 0)
            {
                if (ImGui.Button($"补入本次见过的（缺 {seen.Count} 种）##mergeseen"))
                {
                    var n = 0;
                    foreach (var (id, _) in seen)
                    {
                        if (cfg.ItemPolicies.ContainsKey(id)) continue;
                        cfg.ItemPolicies[id] = RollPolicy.Default;
                        n++;
                    }
                    saveConfig();
                    onDataChanged();
                    lastBulkMessage = $"已补入 {n} 种（仅影响 roll）";
                }

                ImGui.SameLine();
                ImGui.TextDisabled("（本次进宝库后自动累计）");
            }
            else if (roller.SeenKinds > 0)
            {
                ImGui.TextDisabled("本次见到的投掷物品都已在名单里");
            }
            else
            {
                ImGui.TextDisabled("本次还没见过投掷物品（进宝库或打宝图怪后自动累计）");
            }

            if (lastBulkMessage.Length > 0)
                ImGui.TextColored(UiKit.Ok, lastBulkMessage);

            // ③ 批量操作
            ImGui.Spacing();
            if (ImGui.Button("全部设为「贪婪」##allgreed"))
            {
                foreach (var key in cfg.ItemPolicies.Keys.ToList())
                    cfg.ItemPolicies[key] = RollPolicy.Greed;
                saveConfig();
                lastBulkMessage = "全部已设为贪婪";
            }

            ImGui.SameLine();
            // 清理老版本自动塞进来的遗留项。
            //
            // v4 之前，插件会把「宝库常见投掷物品」自动合并进名单，
            // 包括风尚布、私语羊毛、各种布、乐谱……二十多件。
            // 现在语义改了：挖宝时本来就全 roll，名单只该放例外。
            // 那些遗留项如果都标着「跟默认」，留着纯属噪音。
            var legacyIds = new uint[]
            {
                23375, 24336, 24804, 24002, 21060, 23897, 24527, 24903,
                22414, 22463, 22493, 23377, 24254, 21205, 21206,
                24337, 24338, 24339, 24901, 24902, 22476,
            };

            // 只清「跟默认」的遗留项，用户改成需求/放弃的保留
            var removable = legacyIds
                .Where(id => cfg.ItemPolicies.TryGetValue(id, out var p) && p == RollPolicy.Default)
                .ToList();

            if (removable.Count > 0)
            {
                if (ImGui.Button($"清理遗留默认项（{removable.Count} 件）##clearlegacy"))
                {
                    foreach (var id in removable)
                        cfg.ItemPolicies.Remove(id);
                    saveConfig();
                    onDataChanged();
                    lastBulkMessage = $"已清理 {removable.Count} 件遗留项（改成需求/放弃的已保留）";
                }

                ImGui.SameLine();
                ImGui.TextColored(UiKit.TextMuted, "旧版本自动加进来的，现在不需要了");
            }

            ImGui.SameLine();
            if (ImGui.Button("清空全部##clearall"))
            {
                cfg.ItemPolicies.Clear();
                saveConfig();
                onDataChanged();
                lastBulkMessage = "名单已清空";
            }

            ImGui.Spacing();
        }
    }

    private string lastBulkMessage = string.Empty;

    private static bool DrawPolicyCombo(string label, string id, ref RollPolicy policy, bool allowDefault)
    {
        var options = allowDefault
            ? new[] { RollPolicy.Default, RollPolicy.Need, RollPolicy.Greed, RollPolicy.Pass }
            : new[] { RollPolicy.Need, RollPolicy.Greed, RollPolicy.Pass };

        var names = options.Select(PolicyName).ToArray();
        var current = Array.IndexOf(options, policy);
        if (current < 0) current = 0;

        if (!ImGui.Combo(label + id, ref current, names, names.Length)) return false;

        policy = options[current];
        return true;
    }

    public static string PolicyName(RollPolicy p) => p switch
    {
        RollPolicy.Default => "跟默认",
        RollPolicy.Need => "需求",
        RollPolicy.Greed => "贪婪",
        RollPolicy.Pass => "放弃",
        _ => p.ToString(),
    };

    private void ResolveAdd()
    {
        addItemResolved = 0;
        addItemResolvedName = string.Empty;

        var input = addItemInput.Trim();
        if (input.Length == 0) return;

        // 纯数字当 ID
        if (uint.TryParse(input, out var id) && id > 0)
        {
            var name = catalog.GetName(id);
            if (name.Length > 0)
            {
                addItemResolved = id;
                addItemResolvedName = name;
                return;
            }
        }

        // 否则当名字
        var found = catalog.FindByName(input);
        if (found is not null)
        {
            addItemResolved = found.Value.ItemId;
            addItemResolvedName = found.Value.Name;
        }
    }
}

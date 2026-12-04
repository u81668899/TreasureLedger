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

        UiKit.BlockHeader("开关与状态");

        DrawMasterSwitch(cfg);

        UiKit.BlockHeader("基本设置");

        DrawBasicSettings(cfg);

        UiKit.BlockHeader("名单模式");

        DrawListSettings(cfg);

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
        if (ImGui.Checkbox("仅在挖宝场景生效", ref onlyCtx))
        {
            cfg.OnlyInTreasureContext = onlyCtx;
            saveConfig();
        }
        ImGui.SameLine();
        ImGui.TextColored(UiKit.TextMuted, "宝库内 + 宝图地图上");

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

        DrawSignatureOverride(cfg);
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
    /// 投掷间隔：滑块，但**档位少**。
    ///
    /// 之前给了 100~2000 连续范围，滑不准；
    /// 后来改成 4 个按钮，反而占地方。
    /// 正解是「少档位的滑块」——拖动时自动吸附到最近的档位，
    /// 既能一眼看出区间，又能精确停在某个值。
    /// </summary>
    private void DrawIntervalChoice(AutoRollConfig cfg)
    {
        // 4 档：150 / 300 / 500 / 800，映射成 0..3 的滑块
        int[] steps = { 150, 300, 500, 800 };
        string[] labels = { "很快", "快", "标准", "慢" };

        var idx = Array.IndexOf(steps, cfg.IntervalMs);
        if (idx < 0)
        {
            // 配置里是别的值（老配置），找最接近的档
            idx = 1;
            var minDiff = int.MaxValue;
            for (var i = 0; i < steps.Length; i++)
            {
                var d = Math.Abs(steps[i] - cfg.IntervalMs);
                if (d >= minDiff) continue;
                minDiff = d;
                idx = i;
            }
        }

        ImGui.TextColored(UiKit.TextMuted, "投掷间隔");
        ImGui.SameLine();

        ImGui.SetNextItemWidth(160);
        if (ImGui.SliderInt("##interval", ref idx, 0, steps.Length - 1,
                labels[idx]))
        {
            cfg.IntervalMs = steps[idx];
            saveConfig();
        }

        ImGui.SameLine();
        ImGui.TextColored(UiKit.TextMuted, $"{steps[idx]}ms");

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("两次投掷之间至少等这么久\n宝库人多时建议「标准」以上");
    }

    /// <summary>
    /// 野外兜底窗口：少档位滑块。
    /// 这个参数只在「不在宝图地图上、但刚打过宝图怪」时才起作用。
    /// </summary>
    private void DrawContextWindowChoice(AutoRollConfig cfg)
    {
        int[] steps = { 15, 30, 60, 120 };
        string[] labels = { "15分", "30分", "1小时", "2小时" };

        var idx = Array.IndexOf(steps, cfg.TreasureContextMinutes);
        if (idx < 0)
        {
            idx = 1;
            var minDiff = int.MaxValue;
            for (var i = 0; i < steps.Length; i++)
            {
                var d = Math.Abs(steps[i] - cfg.TreasureContextMinutes);
                if (d >= minDiff) continue;
                minDiff = d;
                idx = i;
            }
        }

        ImGui.TextColored(UiKit.TextMuted, "野外兜底");
        ImGui.SameLine();

        ImGui.SetNextItemWidth(160);
        if (ImGui.SliderInt("##ctxwindow", ref idx, 0, steps.Length - 1,
                labels[idx]))
        {
            cfg.TreasureContextMinutes = steps[idx];
            saveConfig();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("在野外打过宝图怪之后，这段时间内仍算挖宝场景");
    }

    /// <summary>自定义特征码输入（游戏更新后自救用）。</summary>
    private void DrawSignatureOverride(AutoRollConfig cfg)
    {
        if (!ImGui.CollapsingHeader("高级：自定义特征码##sig")) return;

        ImGui.TextWrapped(
            "投掷函数由特征码定位。游戏大版本更新后若内置特征码失效，"
            + "可在此填入社区提供的新特征码，无需等待插件更新。");

        var sig = cfg.CustomSignature;
        ImGui.SetNextItemWidth(-120);
        if (ImGui.InputText("##siginput", ref sig, 256))
        {
            cfg.CustomSignature = sig;
            saveConfig();
        }

        ImGui.SameLine();
        if (ImGui.Button("重新检测##sigprobe"))
        {
            roller.Probe(cfg.CustomSignature);
            onDataChanged();
        }

        if (roller.ActiveSignature.Length > 0)
            ImGui.TextDisabled("当前生效：" + roller.ActiveSignature);
    }

    /// <summary>
    /// 名单模式：只留「按名单投掷」这一个开关。
    ///
    /// 之前给了黑白名单两种模式的单选框，实际用起来是多余的选择 ——
    /// 用户只关心「这件东西要不要、怎么 roll」，不关心底层是白名单还是黑名单。
    /// 现在固定为：名单内用指定策略，名单外跟默认策略。
    /// 黑名单语义（名单内一律放弃）改由「把该物品策略设成放弃」表达，效果等价且更直白。
    /// </summary>
    private void DrawListSettings(AutoRollConfig cfg)
    {
        UiKit.Hint("名单内的物品按各自设定投掷，名单外的跟上面的默认策略。"
                   + "想让某件东西不 roll，把它加进名单并设成「放弃」。");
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
            ImGui.TextDisabled("名单为空。可点上方「批量补充」一键补入内置清单。");
            return;
        }

        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;

        if (!ImGui.BeginTable("tl-autoroll", 4, flags, new Vector2(0, 240))) return;

        ImGui.TableSetupScrollFreeze(0, 1);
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
        if (ImGui.CollapsingHeader($"批量补充投掷名单（内置 {RollItemCatalog.Count} 件）###bulkadd"))
        {
            UiKit.Hint(
                "这是「自动 roll 的点名册」，跟统计清单无关 —— "
                + "加进来只影响 roll，不影响记账。\n"
                + "只有点名了的物品才会自动投掷；没点名的完全不管，"
                + "平时打本打怪不会被这个插件插手。");

            ImGui.Spacing();

            // ① 内置清单
            var missingBuiltin = RollItemCatalog.All.Count(x => !cfg.ItemPolicies.ContainsKey(x.ItemId));
            if (missingBuiltin > 0)
            {
                if (ImGui.Button($"补入宝库常见投掷物品（缺 {missingBuiltin} 件）##mergebuiltin"))
                {
                    var n = cfg.MergeBuiltinRollItems();
                    saveConfig();
                    onDataChanged();
                    lastBulkMessage = $"已补入 {n} 件（仅影响 roll，不影响统计）";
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
            // 只清内置项，保留用户自己加的 —— 避免手滑把辛苦挑的东西一起删了
            var builtinCount = cfg.ItemPolicies.Keys.Count(RollItemCatalog.Contains);
            if (ImGui.Button($"清除内置项（{builtinCount} 件）##clearbuiltin"))
            {
                foreach (var id in cfg.ItemPolicies.Keys.Where(RollItemCatalog.Contains).ToList())
                    cfg.ItemPolicies.Remove(id);
                saveConfig();
                onDataChanged();
                lastBulkMessage = $"已清除 {builtinCount} 件内置项";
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

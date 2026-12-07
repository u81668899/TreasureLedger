using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using TreasureLedger.Chat;
using TreasureLedger.Commands;
using TreasureLedger.Diagnostics;
using TreasureLedger.Items;
using TreasureLedger.Ledger;
using TreasureLedger.Loot;
using TreasureLedger.Maps;
using TreasureLedger.Marks;
using TreasureLedger.Mobs;
using TreasureLedger.Recruit;
using TreasureLedger.Storage;
using TreasureLedger.Teleport;
using TreasureLedger.UI;

namespace TreasureLedger;

public sealed class TreasureLedgerPlugin : IDalamudPlugin
{
    public string Name => "Treasure Ledger";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly IDataManager data;
    private readonly ICommandManager commands;
    private readonly IClientState clientState;
    private readonly ISigScanner sigScanner;
    private readonly IPartyFinderGui partyFinder;
    private readonly IFramework framework;
    private readonly IObjectTable objectTable;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly IPartyList partyList;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;

    private readonly Configuration config;
    private readonly SessionLedger ledger = new();
    private readonly ItemCatalog catalog;
    private readonly LootDeduplicator dedup = new();
    private readonly LootCapture capture;
    private readonly ChatSender sender;
    private readonly DungeonTracker tracker;
    private readonly ChatCommandListener chatCommands;
    private readonly LogProbe probe;
    private readonly AutoRoller roller;
    private readonly HistoryStore history;
    private readonly RecruitTracker recruit;
    private readonly RunGains runGains = new();
    private readonly TreasureContext treasureContext;
    private readonly VaultProbe vaultProbe;
    private readonly AutoExiter autoExiter;
    private readonly DutyExiter dutyExiter;
    private readonly GameCommandExecutor commandExecutor;
    private readonly AddonDumper addonDumper;
    private readonly MobTracker mobTracker;
    private readonly MarkerService markerService;
    private readonly TreasureMapMarker treasureMapMarker;
    private readonly TeleportConfirm teleportConfirm;
    private readonly TreasurePartyDetector treasureParty;

    private readonly WindowSystem windowSystem = new("TreasureLedger");
    private readonly ConfigWindow configWindow;
    private readonly HistoryWindow historyWindow;
    private readonly AutoRollWindow autoRollWindow;
    private readonly AutoExitWindow autoExitPage;
    private readonly MobWindow mobPage;
    private readonly TeleportWindow teleportPage;
    private readonly DebugWindow debugPage;
    private readonly AutomationPage automationPage;
    private readonly TreasureMapPanel treasureMapPanel;
    private readonly MarkTeleportPage markTeleportPage;
    private readonly StatsWindow statsPage;
    private readonly TabbedWindow statsWindow;
    private readonly TabbedWindow cfgWindow;
    private readonly WildTreasureZones wildZones;

    /// <summary>聊天指令：/tl 打开统计，/tlcfg 打开设置。</summary>
    private const string ToggleStatsCommand = "/tl";
    private const string ToggleConfigCommand = "/tlcfg";

    private DateTime lastPrune = DateTime.Now;

    /// <summary>本次进本是否已经放过神殿标点。</summary>
    private bool shrineWaymarksPlaced;

    public TreasureLedgerPlugin(
        IDalamudPluginInterface pluginInterface,
        IChatGui chat,
        IPluginLog log,
        IDataManager data,
        ICommandManager commands,
        IClientState clientState,
        ISigScanner sigScanner,
        IPartyFinderGui partyFinder,
        IFramework framework,
        IObjectTable objectTable,
        IAddonLifecycle addonLifecycle,
        IPartyList partyList,
        IGameGui gameGui,
        ICondition condition,
        IGameInteropProvider gameInterop)
    {
        this.pluginInterface = pluginInterface;
        this.chat = chat;
        this.log = log;
        this.data = data;
        this.commands = commands;
        this.clientState = clientState;
        this.sigScanner = sigScanner;
        this.partyFinder = partyFinder;
        this.framework = framework;
        this.objectTable = objectTable;
        this.addonLifecycle = addonLifecycle;
        this.partyList = partyList;
        this.gameGui = gameGui;
        this.condition = condition;

        config = Configuration.Load(pluginInterface);
        catalog = new ItemCatalog(data);
        sender = new ChatSender(chat, log) { PreviewOnly = config.ChannelPreviewOnly };
        history = new HistoryStore(log);
        recruit = new RecruitTracker(log, partyFinder);

        // 不再自动往投掷名单里塞东西。
        //
        // 语义已纠正：挖宝场景内队列里所有东西都自动 roll，
        // 名单只是例外表（指定需求/放弃）。所以默认名单应该是空的，
        // 由用户自己决定要不要加什么。
        //
        // v4 之前自动合并进去的那些（风尚布、私语羊毛…）不自动删除 ——
        // 保留用户可能手动改过的策略，只在 UI 上给个「清理」入口。
        if (config.AutoRoll.BuiltinRollMergedVersion < Loot.AutoRollConfig.BuiltinRollCatalogVersion)
        {
            config.AutoRoll.BuiltinRollMergedVersion = Loot.AutoRollConfig.BuiltinRollCatalogVersion;
            config.Save(pluginInterface);
            log.Information("[TreasureLedger] 投掷名单不再自动合并（清单 v{V}）",
                Loot.AutoRollConfig.BuiltinRollCatalogVersion);
        }

        treasureContext = new TreasureContext(log);
        // 野外宝图地图清单：用游戏 TreasureSpot 表反查，代替原来的关键词猜测
        wildZones = new WildTreasureZones(log, data);
        treasureContext.BindWildZones(wildZones);
        vaultProbe = new VaultProbe(log, objectTable);
        autoExiter = new AutoExiter(log, vaultProbe, msg => sender.SendTo(ReportChannel.Echo, config, msg));
        commandExecutor = new GameCommandExecutor(log, sigScanner);
        addonDumper = new AddonDumper(log);

        mobTracker = new MobTracker(log, objectTable);
        mobTracker.MobAppeared += OnMobAppeared;
        markerService = new MarkerService(log, commandExecutor, objectTable);
        treasureMapMarker = new TreasureMapMarker(log, sigScanner, gameGui, data, gameInterop);

        treasureParty = new TreasurePartyDetector(log, partyList);
        teleportConfirm = new TeleportConfirm(log, addonLifecycle, gameGui);
        teleportConfirm.Confirmed += OnTeleportConfirmed;
        recruit.JoinedRecruit += OnJoinedRecruit;
        dutyExiter = new DutyExiter(log, sigScanner);
        tracker = new DungeonTracker(clientState, log, ledger, config, ResetLedger);
        tracker.RunEnded += OnRunEnded;
        tracker.VaultEntered += dg => treasureParty.MarkHardEvidence("进入" + dg.Name);

        // 绑一手事实：此刻是否真的在宝库副本里。
        // 不靠事件，重载/重登/直接传本都不会漏判。
        // 必须在 tracker 创建之后绑，否则闭包会捕到 null。
        treasureParty.BindDungeonProbe(() => tracker.CurrentDungeon is not null);

        // 重载时人可能已经在本里，TerritoryChanged 不会再发一次。
        // 这里补记一次证据，避免「明明在挖宝却判成没有证据」。
        if (tracker.CurrentDungeon is not null)
        {
            treasureParty.MarkHardEvidence("重载时已在" + tracker.CurrentDungeon.Name);
            // 补记「进本」这一次洞数之外的状态：只补证据，不改统计口径
            shrineWaymarksPlaced = false;
        }

        capture = new LootCapture(chat, log, catalog);
        capture.LootReceived += OnLoot;
        capture.RollNotified += OnRollNotified;
        capture.GilReceived += OnGil;
        capture.LogSeen += OnLogSeen;

        chatCommands = new ChatCommandListener(
            chat, log, config, ledger, sender, ResetLedger, () => recruit.Current, catalog, () => mobTracker.Record.Summary());

        roller = new AutoRoller(log, sigScanner);
        var rollReady = roller.Probe(config.AutoRoll.CustomSignature);

        historyWindow = new HistoryWindow(history, config, catalog);
        configWindow = new ConfigWindow(
            config, ledger, tracker, catalog,
            SaveConfig, ResetLedger, s => sender.PrintLocal(s),
            b => sender.PreviewOnly = b,
            () => historyWindow.Invalidate(),
            () => recruit.Current,
            t => recruit.Set(t));

        autoRollWindow = new AutoRollWindow(
            config, roller, catalog, SaveConfig, () => historyWindow.Invalidate(), treasureContext);

        // 其余设置页先建好，稍后由标签栏统一平铺
        autoExitPage = new AutoExitWindow(config, autoExiter, dutyExiter, vaultProbe, SaveConfig);
        mobPage = new MobWindow(config, mobTracker, markerService, SaveConfig, objectTable, commandExecutor);
        teleportPage = new TeleportWindow(config, teleportConfirm, treasureParty, SaveConfig);
        debugPage = new DebugWindow(addonDumper, commandExecutor, dutyExiter);

        // 页内再分一层的组合页（学 DR/BMR 的左侧目录）
        treasureMapPanel = new TreasureMapPanel(config, treasureMapMarker, SaveConfig);
        automationPage = new AutomationPage(autoRollWindow, autoExitPage, treasureMapPanel);
        markTeleportPage = new MarkTeleportPage(mobPage, teleportPage);

        // ── 统计窗口（/tl）──
        // 只读看板：本次统计 / 掉落明细 / 长期统计
        // openSettings 用 lambda 延迟取 cfgWindow —— 此刻它还没构造，
        // 但按钮只会在用户点的时候才真正调用，那时字段早已赋值。
        statsPage = new StatsWindow(
            config, ledger, tracker, catalog,
            ResetLedger, s => sender.PrintLocal(s),
            () => historyWindow,
            treasureContext,
            () => mobTracker.Record.Summary(),
            () => OpenConfigFromStats());

        statsWindow = new TabbedWindow("挖宝会计 · 统计###tl-stats", new Vector2(820, 560), new Vector2(360, 240));

        // 统计窗口也是一排到底：总览 / 明细 / 历史
        statsWindow.Add("统计总览", () => statsPage.DrawSessionOnly());
        statsWindow.Add("掉落明细", () => statsPage.DrawLootOnly());
        statsWindow.Add("长期统计", () => historyWindow.Draw());

        // 顶栏：左标题 + 右「设置」，固定在窗口最上方，与标签/内容高度无关。
        // 之前画在标签栏下方，切到长期统计时按钮会跟着内容跑到中间偏下。
        statsWindow.HeaderTitle = "挖宝会计 · 统计";
        statsWindow.HeaderButtonWidth = StatsWindow.SettingsButtonWidth;
        statsWindow.HeaderButton = statsPage.DrawHeaderSettingsButton;

        // ── 设置窗口（/tlcfg）──
        // 学 DR / BMR 的组织方式：
        //   · 顶层标签按「功能大类」分，一屏放得下、名字完整
        //   · 页内内容多的，用左侧目录再分一层（AutomationPage / MarkTeleportPage）
        // 之前为了压缩标签数量，把投掷和退出硬塞一页、标记和传送硬塞一页，
        // 结果每页都又长又杂 —— 那是为了省标签而牺牲可读性，本末倒置。
        cfgWindow = new TabbedWindow("挖宝会计 · 设置###tl-cfg", new Vector2(940, 660), new Vector2(560, 400));

        cfgWindow.Add("统计清单", () => configWindow.DrawItems());
        cfgWindow.Add("播报", () => configWindow.DrawBroadcast());
        cfgWindow.Add("自动化", () => automationPage.Draw());
        cfgWindow.Add("标记与传送", () => markTeleportPage.Draw());

        // 「维护」和「调试」本来就是同一类（都是排查问题用的），
        // 合并成一页，用左侧目录分开：历史 / 日志 / 特征码 / 调试工具
        cfgWindow.Add("维护", () => configWindow.DrawMaintenance());

        // 把两个开发者功能注入到维护页
        configWindow.SignatureHost = autoRollWindow.DrawSignatureEditor;
        configWindow.DebugHost = debugPage.Draw;

        // 「去统计清单调整」按钮通过外层跳转
        configWindow.OnRequestPage = page => cfgWindow.JumpTo(page);

        // 设置窗口顶栏：左标题 + 右「统计面板」
        cfgWindow.HeaderTitle = "挖宝会计 · 设置";
        cfgWindow.HeaderButtonWidth = ConfigWindow.StatsButtonWidth;
        cfgWindow.HeaderButton = configWindow.DrawHeaderStatsButton;

        windowSystem.AddWindow(statsWindow);
        windowSystem.AddWindow(cfgWindow);

        // 设置页右上角「统计」按钮
        configWindow.OpenStats = OpenStatsFromConfig;

        // 清理历史里不符合当前统计口径的记录
        configWindow.OnPurgeHistory = () =>
        {
            history.PurgeJunkItems(config, catalog);
            historyWindow.Invalidate();
            return history.LastPurgeResult;
        };

        pluginInterface.UiBuilder.Draw += windowSystem.Draw;

        // 图标点开 → 统计（默认入口，别一上来就怼设置页）
        pluginInterface.UiBuilder.OpenConfigUi += ToggleConfig;
        pluginInterface.UiBuilder.OpenMainUi += ToggleStats;

        // /tl 与 /tlcfg
        // HandlerDelegate 签名是 (command, args)，不能直接塞无参方法组
        commands.AddHandler(ToggleStatsCommand, new Dalamud.Game.Command.CommandInfo((_, _) => ToggleStats())
        {
            HelpMessage = "打开挖宝统计面板",
            ShowInHelp = true,
        });
        commands.AddHandler(ToggleConfigCommand, new Dalamud.Game.Command.CommandInfo((_, _) => ToggleConfig())
        {
            HelpMessage = "打开挖宝会计设置面板",
            ShowInHelp = true,
        });

        framework.Update += OnFrameworkUpdate;

        probe = new LogProbe(log);
        if (config.EnableLogProbe) probe.Start(chat);

        var ver = typeof(TreasureLedgerPlugin).Assembly.GetName().Version;
        var cmdReady = commandExecutor.TryInitialize();

        // ── 启动信息：聊天栏只留一行 ──
        //
        // 之前这里往聊天栏打了 6 条（版本、指令、原生命令、自动投掷、
        // 野外地图张数、历史目录），每次重载都刷一屏 —— 用户根本不需要这些。
        // 现在只留一行「加载完成 + 怎么打开」，其余全部写 log。
        chat.Print($"[TreasureLedger] v{ver} 已加载　/tl 统计　/tlcfg 设置");

        log.Information("[TreasureLedger] 聊天查询「{Q}」　重置「{R}」",
            config.QueryCommand, config.ResetCommand);
        log.Information("[TreasureLedger] 原生命令执行：{S}", cmdReady ? "已就绪" : "未就绪");
        log.Information("[TreasureLedger] 自动投掷：{S}",
            rollReady ? "已就绪" : "未就绪：" + roller.UnavailableReason);
        log.Information("[TreasureLedger] 野外宝图地图：{S}",
            wildZones.Ready
                ? $"{wildZones.ZoneCount} 张 / {wildZones.SpotCount} 个挖掘点"
                : "未加载：" + wildZones.Error);
        log.Information("[TreasureLedger] 历史目录：{D}", history.HistoryDirectory);
        log.Information("[TreasureLedger] 加载完成 v{Ver}，投掷就绪={Ready}",
            ver?.ToString() ?? "?", rollReady);
    }

    public void Dispose()
    {
        pluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi -= ToggleConfig;
        pluginInterface.UiBuilder.OpenMainUi -= ToggleStats;
        commands.RemoveHandler(ToggleStatsCommand);
        commands.RemoveHandler(ToggleConfigCommand);
        windowSystem.RemoveAllWindows();

        // 未结束的行程也要落盘
        OnRunEnded();

        framework.Update -= OnFrameworkUpdate;
        mobTracker.MobAppeared -= OnMobAppeared;
        teleportConfirm.Confirmed -= OnTeleportConfirmed;
        teleportConfirm.Dispose();
        mobTracker.Dispose();
        treasureMapMarker.Dispose();

        capture.LootReceived -= OnLoot;
        capture.RollNotified -= OnRollNotified;
        capture.GilReceived -= OnGil;
        capture.LogSeen -= OnLogSeen;
        capture.Dispose();

        chatCommands.Dispose();
        tracker.Dispose();
        sender.Dispose();
        roller.Dispose();
        dutyExiter.Dispose();
        commandExecutor.Dispose();
        history.Dispose();
        recruit.Dispose();
        probe.Stop(chat);
        probe.Dispose();

        log.Information("[TreasureLedger] 已卸载");
    }

    private void ToggleStats() => statsWindow.Toggle();

    private void ToggleConfig() => cfgWindow.Toggle();

    /// <summary>
    /// 从统计页跳设置：只打开设置，**不动统计窗口**。
    ///
    /// 之前这里顺手把统计关掉了，是错的 ——
    /// 改设置时经常要对着统计看效果（比如调完投掷策略想看掉落明细），
    /// 窗口说没就没，还得再敲一次 /tl 找回来。
    /// 两个窗口各自独立开关，想关自己关。
    /// </summary>
    private void OpenConfigFromStats()
    {
        if (!cfgWindow.IsOpen) cfgWindow.IsOpen = true;
    }

    /// <summary>从设置页跳统计：只打开统计，不动设置窗口。</summary>
    private void OpenStatsFromConfig()
    {
        if (!statsWindow.IsOpen) statsWindow.IsOpen = true;
    }

    private void SaveConfig() => config.Save(pluginInterface);

    private void ResetLedger()
    {
        ledger.Reset();
        dedup.Reset();
        runGains.Clear();
        treasureContext.Reset();
        mobTracker.Reset();
        treasureMarkCursor = 0;
    }

    /// <summary>行程结束：把本趟收益写入历史。</summary>
    private void OnRunEnded()
    {
        var run = ledger.CurrentRun;
        if (run is null) return;

        // 没收益的空行程不记
        if (runGains.IsEmpty && run.TotalChests == 0 && run.MaxFloor == 0) return;

        try
        {
            run.EndedAt = DateTime.Now;
            var rec = RecordFactory.FromRun(run, runGains);
            history.Append(rec);

            log.Information("[TreasureLedger] 已记录行程 {Rec}", rec.ToString());
            historyWindow.Invalidate();
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 记录行程失败");
        }
        finally
        {
            runGains.Clear();
        }
    }

    private void OnRollNotified(uint itemId, int count)
    {
        // ══════════════════════════════════════════════════════
        // 投掷登记不能走 ShouldTrack！
        //
        // ShouldTrack 是**记账白名单**（68 件值钱货）。
        // 而 roll 队列里出的是另一批东西 —— 乐谱、材料、宠物都可能有。
        //
        // 之前这里写了 ShouldTrack，结果：
        //   玩家在宝库里看到「管弦乐琴乐谱：母以子贵」在 roll，
        //   但它的 ID 不在 68 件白名单里 → 直接被丢弃
        //   → 投掷登记 0 条 → 自动投掷完全不处理它。
        //
        // roll 登记只关心「这东西可能在队列里」，哪怕最后 AutoRoller
        // 因为策略是「不接管」而跳过，登记本身也该留下 ——
        // 否则去重队列（1254 → 1232 按件兑现）就断了。
        // ══════════════════════════════════════════════════════

        if (itemId == 0 || count <= 0) return;

        dedup.RegisterRoll(itemId, count);
        log.Debug("[TreasureLedger] 投掷登记 {Item}×{N}", catalog.GetName(itemId), count);
    }

    private void OnLoot(LootEntry entry)
    {
        // ══════════════════════════════════════════════════════
        // 顺序很重要：**先兑现去重队列，再决定记不记账**。
        //
        // 去重队列的语义是「1254 登记了 N 件，等 1232/1233 进包时按件兑现」。
        // 如果先判 ShouldTrack 就 return，那些不在白名单里的物品
        // 永远不会消费队列 —— 队列会越积越多，之后同类物品的进包
        // 会被错误地标成「投掷获得」。
        //
        // 所以：无论记不记账，都要让 dedup 走一遍。
        // ══════════════════════════════════════════════════════

        var r = dedup.Resolve(entry.ItemId, entry.Count, entry.Source);

        // 记账白名单：只认「物品」页勾选过的；
        // HQ 和碎晶/晶簇/魔晶石在 ShouldTrack 里已经挡掉。
        if (!config.ShouldTrack(entry.ItemId, entry.ItemName))
        {
            log.Debug("[TreasureLedger] 不记账（已过队列）：{Item}", entry.ItemName);
            PruneDedupIfNeeded();
            return;
        }

        if (r.Count > 0)
        {
            ledger.AddItem(entry.ItemId, r.Count, r.Source);
            runGains.AddItem(entry.ItemId, r.Count, r.Source);
        }

        if (r.HasLeftover)
        {
            ledger.AddItem(entry.ItemId, r.Leftover, r.LeftoverSource);
            runGains.AddItem(entry.ItemId, r.Leftover, r.LeftoverSource);
        }

        if (config.PrintLootLocally)
            chat.Print($"[TreasureLedger] {entry.ItemName} +{r.Count + r.Leftover}");

        PruneDedupIfNeeded();
    }

    /// <summary>定期清理去重队列里过期的登记（30 分钟）。</summary>
    private void PruneDedupIfNeeded()
    {
        if (DateTime.Now - lastPrune <= TimeSpan.FromMinutes(5)) return;
        dedup.Prune();
        lastPrune = DateTime.Now;
    }

    /// <summary>金币怪标记槽轮转计数。</summary>
    private int treasureMarkCursor;

    /// <summary>小怪出现 → 按配置打本地标记。</summary>
    /// <summary>进神殿时自动放十字四点。</summary>
    private void TickShrineWaymarks()
    {
        var dg = tracker.CurrentDungeon;
        if (dg is null)
        {
            shrineWaymarksPlaced = false;
            return;
        }

        if (shrineWaymarksPlaced) return;
        if (!config.Marks.EnableShrineWaymarks) return;

        var points = ShrineWaymarks.ForDungeon(dg.Name);
        if (points is null) return;

        // 把战斗状态通报给标记服务：战斗中游戏不允许公开标点，
        // 共享模式下会直接跳过并说明原因，而不是静默失败。
        try
        {
            markerService.InCombat =
                condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];        }
        catch { }

        markerService.PlaceFieldMarkers(points, config.Marks.ShrineWaymarksLocalOnly);
        shrineWaymarksPlaced = true;
        log.Information("[TreasureLedger] 已为 {Name} 放置神殿标点（{Mode}）",
            dg.Name, config.Marks.ShrineWaymarksLocalOnly ? "仅自己" : "小队可见");
    }

    private void OnMobAppeared(MobDefinition def, ulong gameObjectId)
    {
        try
        {
            // 挖宝小怪出现 = 硬证据
            treasureParty.MarkHardEvidence("出现" + def.Name);

            if (gameObjectId == 0) return;

            switch (def.Category)
            {
                case MobCategory.Order:
                    if (!config.Marks.EnableOrderMarks) return;
                    // 顺序怪用固定槽位：洋葱=1 茄子=2 蒜头=3 番茄=4 王后=5
                    if (def.MarkSlot is >= 1 and <= 5)
                        markerService.MarkObject(gameObjectId, (ObjectMark)(def.MarkSlot - 1), config.Marks.OrderMarksLocalOnly);
                    break;

                case MobCategory.Treasure:
                    if (!config.Marks.EnableTreasureMarks) return;
                    // 金币怪按出现顺序轮转 attack1-5
                    markerService.MarkObject(gameObjectId, (ObjectMark)(treasureMarkCursor % 5), config.Marks.TreasureMarksLocalOnly);
                    treasureMarkCursor = (treasureMarkCursor + 1) % 5;
                    break;
            }
        }
        catch (Exception ex)
        {
            log.Debug("[TreasureLedger] 自动标记失败：{Msg}", ex.Message);
        }
    }

    /// <summary>同步传送确认的启用状态，并推进确认框处理。</summary>
    /// <summary>同步宝图自动定位的开关（每 200ms 一次足够）。</summary>
    private void TickTreasureMap()
    {
        treasureMapMarker.Enabled = config.TreasureMap.Enabled;
    }

    private void TickTeleport()
    {
        var cfg = config.Teleport;

        // ── 先算开关状态，再 Tick ──
        // 顺序必须是「先同步后处理」：这样本轮刚出现的确认框
        // 用的就是本轮最新的开关状态，而不是上一轮的。
        var armed = cfg.EnableAutoConfirm;
        string reason;

        if (!armed)
        {
            reason = "总开关已关闭";
        }
        else if (!cfg.OnlyInTreasureParty)
        {
            reason = "已启用（不限场景）";
        }
        else if (treasureParty.IsTreasureParty(cfg.TreasureEvidenceMinutes))
        {
            reason = "已启用（" + treasureParty.VerdictText(cfg.TreasureEvidenceMinutes) + "）";
        }
        else
        {
            armed = false;
            reason = "已开启但被「只在挖宝队伍中生效」挡住：" +
                     treasureParty.VerdictText(cfg.TreasureEvidenceMinutes);
        }

        teleportConfirm.Armed = armed;
        teleportConfirm.ArmedReason = reason;

        // 再推进确认框读取与点击（未启用时不会丢框，启用后立刻补点）
        teleportConfirm.Tick();
    }

    /// <summary>传送被自动确认后提醒。</summary>
    private void OnTeleportConfirmed(string prompt)
    {
        if (!config.Teleport.EnableNotify) return;

        try
        {
            sender.SendTo(ReportChannel.Echo, config, "已自动确认传送：" + prompt);
        }
        catch { }
    }

    /// <summary>
    /// 进队时处理招募信息：既喂给队伍判定器，也在聊天栏播报一句。
    ///
    /// 挖宝队经常换人换招募，进队时说一句「加入了哪个队、招募写的什么」
    /// 能省掉回头翻招募板确认的麻烦。
    /// </summary>
    private void OnJoinedRecruit(string title, string desc)
    {
        // 判定器要的永远是这两项，先喂
        treasureParty.OnRecruitInfo(title, desc);

        if (!config.NotifyOnPartyJoin) return;

        try
        {
            // 组成一句话：优先「加入了XX的队伍」，没有就报招募内容
            var parts = new List<string>();

            if (!string.IsNullOrWhiteSpace(title))
                parts.Add("加入了「" + title.Trim() + "」");

            if (!string.IsNullOrWhiteSpace(desc) && desc.Trim() != title.Trim())
                parts.Add("招募：" + desc.Trim());

            if (parts.Count == 0)
                parts.Add("已加入队伍");

            // 报一下判定结论。
            // ⚠️ 进队这一刻队伍列表可能还没刷新（PartyList 尚未更新），
            // 此时说「非挖宝队」会误导。所以分三种说：
            //   在队且是挖宝 → 挖宝队
            //   在队但不是   → 非挖宝队
            //   还读不到队伍 → 待判定（等进本/打怪后再定）
            var isTreasure = treasureParty.IsTreasureParty(config.Teleport.TreasureEvidenceMinutes);

            if (!treasureParty.InParty && !isTreasure)
                parts.Add("判定：待确认");
            else
                parts.Add(isTreasure ? "判定：挖宝队" : "判定：非挖宝队");

            sender.SendTo(ReportChannel.Echo, config, string.Join("　", parts));
        }
        catch (Exception ex)
        {
            log.Debug("[TreasureLedger] 进队播报失败：{Msg}", ex.Message);
        }
    }

    private void OnGil(long amount)
    {
        ledger.Gil += amount;
        runGains.Gil += amount;
    }

    /// <summary>上一次做低频工作的时刻。</summary>
    private DateTime lastSlowTick = DateTime.MinValue;

    /// <summary>
    /// 低频工作间隔。
    /// 用户可能用很旧的机器，每帧做大量判断会掉帧。
    /// 这些工作（神殿标点、传送状态、投掷、退出）都不需要每帧精度，
    /// 统一 200ms 一次足够。
    /// </summary>
    private static readonly TimeSpan SlowTickInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>每帧检查。</summary>
    private void OnFrameworkUpdate(IFramework fw)
    {
        try
        {
            // 小怪扫描自己内部有 150ms 限流，直接调用即可
            mobTracker.Tick();

            // 其余工作统一降频
            var now = DateTime.Now;
            if (now - lastSlowTick < SlowTickInterval) return;
            lastSlowTick = now;

            // 进神殿自动放标点（每趟只放一次）
            TickShrineWaymarks();

            // 当前地图同步给上下文判定。
            // 必须无条件喂 —— 放在 TickAutoRoll 里的话，
            // 自动投掷一关，统计面板显示的当前地图就会停在旧值。
            treasureContext.CurrentTerritory = tracker.CurrentTerritory;

            // 传送自动确认的启用状态
            TickTeleport();

            // 宝图自动定位开关
            TickTreasureMap();

            // 小队标记的发送流程（切目标 → /mk → 恢复）
            markerService.Tick();

            // ── 自动投掷 ──
            TickAutoRoll();

            // ── 自动退出 ──
            // 注意：这里必须独立于自动投掷开关。
            // 之前把自动退出写在 `if (!cfg.Enabled) return;` 之后，
            // 导致自动投掷一关就连自动退出也失效了。
            TickAutoExit();
        }
        catch (Exception ex)
        {
            log.Error(ex, "[TreasureLedger] 主循环异常");
        }
    }

    /// <summary>自动投掷。</summary>
    private void TickAutoRoll()
    {
        var cfg = config.AutoRoll;
        if (!cfg.Enabled) return;

        // ══════════════════════════════════════════════════════
        // 场景闸门 —— 这是「只在挖宝时全 roll」的关键
        //
        // 在挖宝场景内：队列里的东西**一律 roll**（名单只是例外表，
        // 用来把重要的东西指定成需求/放弃，不是白名单）。
        // 不在挖宝场景：完全不接管，平时打本打怪不插手。
        //
        // 判断依据（TreasureContext）：
        //   · 在宝库副本里          ← 一手事实（TerritoryType）
        //   · 站在野外宝图地图上    ← 一手事实（TreasureSpot 表反查）
        //   · 最近打过宝图怪/开过宝图 ← 关键词兜底（OnlyInTreasureContext 打开时）
        // ══════════════════════════════════════════════════════

        var inDungeon = tracker.CurrentDungeon is not null;
        if (cfg.OnlyInTreasureContext
            && !treasureContext.IsTreasureContext(inDungeon, cfg.TreasureContextMinutes))
            return;

        roller.RunOnce(cfg);
    }

    /// <summary>自动退出。</summary>
    private void TickAutoExit()
    {
        var exitCfg = config.AutoExit;
        if (!exitCfg.Enabled) return;

        var run = ledger.CurrentRun;
        var hasBottom = run is not null && run.ReachedBottom;
        var inDungeon = tracker.CurrentDungeon is not null;

        if (autoExiter.Tick(exitCfg, inDungeon, hasBottom))
            dutyExiter.RequestExit();
    }

    private void OnLogSeen(uint id, string text)
    {
        // ── 性能约束 ──
        // LogMessage 在战斗时每秒可能有上百条。
        // 所以先用最便宜的整数比较把无关日志挡掉，
        // 只对少数几个关心的 id 才做字符串/正则处理。
        switch (id)
        {
            case Loot.LogIds.TrapMobsCleared:
                treasureParty.MarkHardEvidence("陷阱魔物全清");
                tracker.OnLog(id, string.Empty);
                return;

            case Loot.LogIds.PortalAppeared:
                treasureParty.MarkHardEvidence("传送魔纹出现");
                tracker.OnLog(id, string.Empty);
                return;

            case Loot.LogIds.DutyStarted:
            case Loot.LogIds.DutyEnded:
            case Loot.LogIds.GateOpenedA:
            case Loot.LogIds.GateOpenedB:
            case Loot.LogIds.FinalAreaA:
            case Loot.LogIds.FinalAreaB:
            case Loot.LogIds.JoinedParty:
            case Loot.LogIds.JoinedPartyOf:
            case Loot.LogIds.RecruitStartedA:
            case Loot.LogIds.RecruitStartedB:
                // 这些需要文本，但数量有限，正常处理
                break;

            default:
                // 其余日志直接丢弃，不做任何字符串处理
                return;
        }

        recruit.TryParseChat(text);
        treasureContext.TryMarkFromLog(text);
        tracker.OnLog(id, text);
    }
}

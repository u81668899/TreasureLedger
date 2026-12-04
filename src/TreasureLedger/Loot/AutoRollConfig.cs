using System;
using System.Collections.Generic;

namespace TreasureLedger.Loot;

/// <summary>单件物品的投掷策略。</summary>
public enum RollPolicy
{
    /// <summary>跟默认一致</summary>
    Default = 0,

    /// <summary>需求</summary>
    Need = 1,

    /// <summary>贪婪</summary>
    Greed = 2,

    /// <summary>放弃（不拿）</summary>
    Pass = 3,
}

/// <summary>
/// 名单模式。
///
/// 界面上已不再让用户选（那是多余的选择）。
/// 语义固定为白名单：名单内按各自策略，名单外跟默认策略。
/// 枚举本身保留，只为反序列化旧配置时不报错。
/// </summary>
public enum RollListMode
{
    /// <summary>白名单（唯一在用的语义）</summary>
    Whitelist = 0,

    /// <summary>旧的黑名单语义，已废弃</summary>
    Blacklist = 1,
}

/// <summary>
/// 自动投掷的配置。
/// 默认关闭 —— 这是会动游戏的写操作，必须玩家主动开启。
/// </summary>
public sealed class AutoRollConfig
{
    /// <summary>总开关。默认关。</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// 是否只在挖宝场景生效。
    /// 注意：挖宝的投掷不只在宝库里出现 ——
    /// 在野外打宝库看门怪（触发宝物库的那个怪）时也会掉东西要 roll。
    /// 所以这里的判断是「宝库副本内 或 最近有挖宝活动」，而不是单纯的副本判断。
    /// </summary>
    public bool OnlyInTreasureContext { get; set; } = true;

    /// <summary>
    /// 野外挖宝活动的判定窗口。
    /// 在野外打了宝图怪、开了宝图箱之后的一段时间内，仍算挖宝场景。
    /// </summary>
    public int TreasureContextMinutes { get; set; } = 30;

    /// <summary>
    /// 名单外物品的默认策略。
    /// </summary>
    public RollPolicy DefaultPolicy { get; set; } = RollPolicy.Greed;

    /// <summary>
    /// 保留字段以兼容旧配置。
    ///
    /// 界面上已经不给用户选黑白名单了 —— 那是多余的选择。
    /// 现在语义固定为白名单：名单内按各自策略，名单外跟 DefaultPolicy。
    /// 想「不 roll 某件东西」就把它加进名单设成放弃，比切黑名单更直白。
    /// 这个字段只为反序列化老配置时不出错而存在，不要再在 UI 里暴露。
    /// </summary>
    public RollListMode ListMode { get; set; } = RollListMode.Whitelist;

    /// <summary>旧配置兼容字段，已不参与判定。见 <see cref="ListMode"/>。</summary>
    public RollPolicy WhitelistPolicy { get; set; } = RollPolicy.Need;

    /// <summary>物品 ID → 单独指定的策略（优先级最高）。</summary>
    public Dictionary<uint, RollPolicy> ItemPolicies { get; set; } = new();

    /// <summary>两次投掷之间的最小间隔（毫秒），避免动作过快。</summary>
    public int IntervalMs { get; set; } = 300;

    /// <summary>
    /// 自定义投掷函数特征码（可选）。
    /// 游戏大版本更新后，若内置特征码失效，
    /// 可填入社区提供的新特征码，不必等插件更新。
    /// </summary>
    public string CustomSignature { get; set; } = string.Empty;

    /// <summary>
    /// 内置宝物库可投掷清单是否已合并过。
    ///
    /// 这个标记只用于「升级迁移」：老版本的用户名单里只有自己手动加的几件，
    /// 宝库里真正会出的投掷物品（像风尚布、私语羊毛）根本没进名单，
    /// 导致自动投掷对这些东西不生效。升上来时自动补齐一次，
    /// 之后用户删掉哪件就是哪件，不再强行加回来。
    /// </summary>
    public int BuiltinRollMergedVersion { get; set; } = 0;

    /// <summary>当前内置清单版本号。以后清单有增补就 +1，会再补一次。</summary>
    /// <summary>当前内置清单版本号，跟随 <see cref="RollItemCatalog.Version"/>。</summary>
    public const int BuiltinRollCatalogVersion = RollItemCatalog.Version;

    /// <summary>
    /// 把内置宝物库投掷清单合并进名单（只补缺失项，不改已有项）。
    /// 返回补进来的件数。
    /// </summary>
    public int MergeBuiltinRollItems()
    {
        var added = 0;

        foreach (var item in RollItemCatalog.All)
        {
            if (ItemPolicies.ContainsKey(item.ItemId)) continue;
            ItemPolicies[item.ItemId] = RollPolicy.Default;
            added++;
        }

        BuiltinRollMergedVersion = BuiltinRollCatalogVersion;
        return added;
    }

    /// <summary>
    /// 解析某件物品该用哪个策略。返回 <see cref="RollPolicy.Default"/> 表示「不接管」。
    ///
    /// ══════════════════════════════════════════════════════════
    /// 关键语义：**只有明确点名要投的物品才投**
    ///
    /// 之前的实现是「名单外也走 DefaultPolicy」，
    /// 于是打怪掉什么都会自动 roll —— 这违背了插件的定位：
    /// 挖宝会计只在**宝库里 / 野外挖宝时**帮你点，
    /// 平时打本打怪不该插手，那是别的插件（如 LazyLoot）的活。
    ///
    /// 所以现在的规则：
    ///   ① 名单里有、且策略不是「跟默认」→ 用该策略
    ///   ② 名单里有、策略是「跟默认」    → 用 DefaultPolicy
    ///   ③ 名单里没有                    → 返回 Default（不接管）
    ///
    /// 这样「批量补充」补进来的物品才会真正生效，
    /// 而没补进来的东西完全不受影响。
    /// ══════════════════════════════════════════════════════════
    /// </summary>
    public RollPolicy ResolvePolicy(uint itemId)
    {
        if (!ItemPolicies.TryGetValue(itemId, out var policy))
            return RollPolicy.Default;          // 名单外：不接管

        return policy == RollPolicy.Default
            ? DefaultPolicy                     // 名单内标了「跟默认」
            : policy;                           // 名单内显式指定
    }
}

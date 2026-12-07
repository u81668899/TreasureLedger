using System;
using System.Collections.Generic;
using System.Linq;

namespace TreasureLedger.Loot;

/// <summary>
/// 一件宝物库里会需要投掷的物品。
/// </summary>
public sealed record RollItem(uint ItemId, string Name, string Source);

/// <summary>
/// 名单的「常见物品库」—— 只提供候选，不自动加进名单。
///
/// ══════════════════════════════════════════════════════════════
/// 定位变了（v0.1.0.173）
///
/// 之前这份清单被当成「必须点名的白名单」，塞了 20 多件，
/// 还要在启动时自动合并进用户名单 —— 那是错的。
///
/// 用户的真实需求：
///   挖宝场景内，队列里所有要 roll 的东西**自动全 roll**；
///   名单只是**例外表**，用来把重要的东西单独指定成需求/放弃。
///
/// 所以：
///   · 名单默认应该是**空的**（或者只留用户自己加的那几件）
///   · 这份清单只是「候选池」，用户想挑时点一下加入
///   · 不再自动合并进名单
///
/// 保留下来的唯一一件：黄金大河狸（G12 稀有，用户明确要留）。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public static class RollItemCatalog
{
    /// <summary>
    /// 常见可投掷物品的候选池。
    /// 只在用户点「加入」时才进名单，不自动生效。
    /// </summary>
    public static readonly IReadOnlyList<RollItem> All = new[]
    {
        // 用户明确要留的一件
        new RollItem(32858, "黄金大河狸", "G12 稀有"),
    };

    private static readonly Dictionary<uint, RollItem> ById =
        All.GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.First());

    private static readonly HashSet<uint> IdSet = ById.Keys.ToHashSet();

    /// <summary>清单版本号。</summary>
    public const int Version = 4;

    /// <summary>
    /// 是否还需要做一次性迁移。
    ///
    /// v4 起不再自动往名单里塞东西 ——
    /// 老版本塞进去的那些（风尚布、私语羊毛…）需要用户自己决定留不留。
    /// 这个标记只用来判断「要不要提示用户清理」，不做自动删除。
    /// </summary>
    public const bool AutoMergeEnabled = false;

    public static bool Contains(uint itemId) => IdSet.Contains(itemId);

    public static RollItem? Find(uint itemId)
        => ById.TryGetValue(itemId, out var v) ? v : null;

    public static int Count => All.Count;
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace TreasureLedger.Loot;

/// <summary>
/// 一件宝物库里会需要投掷的物品。
/// </summary>
public sealed record RollItem(uint ItemId, string Name, string Source);

/// <summary>
/// 宝物库里会进投掷队列的物品清单。
///
/// ══════════════════════════════════════════════════════════════
/// 这份清单的定位（很重要，之前理解偏了）
///
/// 它是**自动 roll 的点名册**，不是统计清单。
///   · 进了这份名单 → 在宝库/野外挖宝时自动投掷
///   · 没进名单       → 完全不接管，平时打本打怪都不会被插手
///
/// 所以这份清单宁少勿多。之前塞了 20 件「通用材料」
/// （萨维奈棉布、圣麻布、真麻布、各种斜纹布…），
/// 那些是别的宝图才出的，运河/神殿根本见不到，
/// 堆在名单里只会让人困惑「为什么多了这些」。
///
/// 现在只保留**实测确认会出的**，其余交给「补入本次见过的」按钮
/// 按实际情况逐步长出来。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public static class RollItemCatalog
{
    /// <summary>
    /// 宝库可投掷物品。
    /// Source 标注来源，方便以后按宝库版本裁剪。
    /// </summary>
    public static readonly IReadOnlyList<RollItem> All = new[]
    {
        // ── 运河宝物库神殿 / 运河深层 ──
        // 2026-12-04 实测：这几件是真正在 roll 队列里反复出现的
        new RollItem(23375, "风尚布",     "运河神殿/深层"),
        new RollItem(24336, "私语羊毛",   "运河神殿/深层"),
        new RollItem(24804, "疏水棉布",   "运河神殿/深层"),
        new RollItem(24002, "水豚幼崽",   "运河神殿/深层"),
        new RollItem(21060, "象魔人偶",   "运河神殿/深层"),
        new RollItem(23897, "小鸟浴池",   "运河神殿/深层"),
        new RollItem(24527, "玩偶组合",   "运河神殿/深层"),
        new RollItem(24903, "小刺猬",     "运河神殿/深层"),

        // ── 2026-12-07 实测：宝库里会进 roll 队列的乐谱 ──
        // 之前漏了这类 —— 乐谱不在 68 件记账白名单里，
        // 但它在 roll 队列里，能不能拿到全看 roll。
        new RollItem(22476, "管弦乐琴乐谱：母以子贵", "运河神殿/深层"),
    };

    private static readonly Dictionary<uint, RollItem> ById =
        All.GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.First());

    private static readonly HashSet<uint> IdSet = ById.Keys.ToHashSet();

    /// <summary>清单版本号。增删条目时 +1，老用户会再合并一次。</summary>
    public const int Version = 3;

    public static bool Contains(uint itemId) => IdSet.Contains(itemId);

    public static RollItem? Find(uint itemId)
        => ById.TryGetValue(itemId, out var v) ? v : null;

    public static int Count => All.Count;
}

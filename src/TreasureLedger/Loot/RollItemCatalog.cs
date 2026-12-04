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
/// 为什么需要这份清单
///
/// 统计清单（<see cref="Items.TrackedItems"/>）是「值得记账的稀有产出」，
/// 只收录 68 件值钱货（幻梦武器箱、乐谱、坐骑那些）。
///
/// 但投掷队列里出的是完全另一批东西 —— 副本材料、宠物、家具。
/// 这些不值钱，却**每层都要 roll 好几次**。
/// 两套清单混在一起看，就会觉得「投掷名单不全面」。
///
/// 实测数据（2026-12-04 巡梦金库 + 运河神殿 + 运河深层 三趟）：
///   风尚布、私语羊毛、水豚幼崽、象魔人偶、
///   小鸟浴池、玩偶组合、疏水棉布、小刺猬
/// 这些全部没有进过投掷名单，所以自动投掷对它们完全不生效。
///
/// 本清单 = 那些实测到的 + 同批次宝库可投掷物品。
/// 缺少的可以之后用「从投掷记录补充」按钮补。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public static class RollItemCatalog
{
    /// <summary>
    /// 宝物库可投掷物品。
    /// Source 标注来源，方便以后按宝库版本裁剪。
    /// </summary>
    public static readonly IReadOnlyList<RollItem> All = new[]
    {
        // ── 运河宝物库神殿 / 运河深层（实测 2026-12-04）──
        new RollItem(23375, "风尚布",     "运河神殿/深层"),
        new RollItem(24336, "私语羊毛",   "运河神殿/深层"),
        new RollItem(24002, "水豚幼崽",   "运河神殿/深层"),
        new RollItem(21060, "象魔人偶",   "运河神殿/深层"),
        new RollItem(23897, "小鸟浴池",   "运河神殿/深层"),
        new RollItem(24527, "玩偶组合",   "运河神殿/深层"),
        new RollItem(24804, "疏水棉布",   "运河神殿/深层"),
        new RollItem(24903, "小刺猬",     "运河神殿/深层"),

        // ── 同批次织物 / 兽毛类（宝库常规投掷材料）──
        new RollItem(22414, "萨维奈棉布", "通用材料"),
        new RollItem(22463, "圣麻布",     "通用材料"),
        new RollItem(22493, "真麻布",     "通用材料"),
        new RollItem(23377, "花花公子布", "通用材料"),
        new RollItem(24254, "彗星棉布",   "通用材料"),
        new RollItem(21205, "拉札罕斜纹布", "通用材料"),
        new RollItem(21206, "萨维奈斜纹布", "通用材料"),
        new RollItem(24337, "卡托布莱帕斯角", "通用材料"),
        new RollItem(24338, "上级恶魔角", "通用材料"),
        new RollItem(24339, "古恶魔长角", "通用材料"),

        // ── 宠物 / 家具类 ──
        new RollItem(24901, "绵绵坐垫",   "宠物家具"),
        new RollItem(24902, "南方度假獭獭", "宠物家具"),

        // ── 已经手动加过的（保持兼容，不重复）──
        new RollItem(32858, "黄金大河狸", "G12 稀有"),
    };

    private static readonly Dictionary<uint, RollItem> ById =
        All.GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.First());

    private static readonly HashSet<uint> IdSet = ById.Keys.ToHashSet();

    public static bool Contains(uint itemId) => IdSet.Contains(itemId);

    public static RollItem? Find(uint itemId)
        => ById.TryGetValue(itemId, out var v) ? v : null;

    public static int Count => All.Count;
}

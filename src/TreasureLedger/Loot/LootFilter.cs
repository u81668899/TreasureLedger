using System;

namespace TreasureLedger.Loot;

/// <summary>
/// 掉落过滤的辅助判定。
///
/// ══════════════════════════════════════════════════════════════
/// 关于杂物（碎晶/水晶/晶簇/X型魔晶石）
///
/// 这些现在已经不用单独挡了 —— 统计改成**白名单制**：
/// 只有「物品」页勾选过的才进账本（见 <see cref="Configuration.ShouldTrack"/>）。
/// 碎晶、晶簇、魔晶石压根不在那 68 件清单里，自然进不来。
///
/// 留这个判断是为了「以后想放开清单外的统计」时有现成的规则可用，
/// 也方便万一有清单里的物品被人错加。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public static class LootFilter
{
    /// <summary>六属性碎晶/水晶/晶簇的固定 ID 段（2-19，连续）。</summary>
    private const uint CrystalIdMin = 2;
    private const uint CrystalIdMax = 19;

    /// <summary>
    /// 这些 ID 已经不在白名单里，但列出来让规则可读。
    /// 惰性晶簇、丰水晶簇、过属性晶簇等。
    /// </summary>
    private static readonly System.Collections.Generic.HashSet<uint> ExtraJunkIds = new()
    {
        18030, 18031, 24905, 4573, 4638, 10099, 10335,
        26819, 26820, 26821, 26822,
        36025, 36026, 36027, 36028,
        43942, 43943, 43944, 43945,
    };

    /// <summary>判断是不是六属性碎晶/水晶/晶簇这类纯杂物。</summary>
    public static bool IsJunk(uint baseItemId, string? name = null)
    {
        if (baseItemId == 0) return true;
        if (baseItemId == 1) return true;                        // 金币

        if (baseItemId is >= CrystalIdMin and <= CrystalIdMax) return true;
        if (ExtraJunkIds.Contains(baseItemId)) return true;

        if (!string.IsNullOrEmpty(name)
            && name.EndsWith("型", StringComparison.Ordinal)
            && name.Contains("魔晶石", StringComparison.Ordinal))
            return true;

        return false;
    }

    /// <summary>
    /// HQ 物品（ID = 基础 + 1,000,000）一律不统计。
    ///
    /// 挖宝会掉一堆 HQ 材料和半成品（山毛榉木材、赤麻布、翠银锭…），
    /// 在挖宝场景里没有记账意义。
    /// </summary>
    public static bool IsIgnorableHq(uint itemId) => itemId >= 1_000_000;
}

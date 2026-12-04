using System;
using System.Collections.Generic;

namespace TreasureLedger.Loot;

/// <summary>
/// 掉落过滤器：把不值得记账的东西挡在统计之外。
///
/// ══════════════════════════════════════════════════════════════
/// 为什么需要它
///
/// 原来收集层是「所有掉落都记」，于是统计表被下面这些淹了
/// （2026-12-04 实测一趟神殿的真实构成，共 51 种物品）：
///
///   土之晶簇×403　水之晶簇×282　火之晶簇×214　雷之晶簇×184
///   风之水晶×117　水之水晶×115　冰之晶簇×99　风之晶簇×63
///   巨匠魔晶石伍型×20　刚柔魔晶石伍型×19　神眼魔晶石伍型×14 …
///
/// 光碎晶/水晶/晶簇就 1400+ 件，魔晶石 100+ 件。
/// 真正有意义的（风尚布、私语羊毛、宠物、家具）只有个位数，
/// 全被埋在后面，一张统计表根本没法看。
///
/// 参考的原始 Triggernometry XML 里「碎晶」「晶簇」「魔晶石」
/// 出现次数是 **0** —— 它本来就是按**白名单 68 件**记账的，
/// 从设计上就不统计这些。本插件之前缺了这一层，等于把口径搞歪了。
///
/// 所以这里补上：默认挡掉杂物，保留「我要看全部」的开关。
/// ══════════════════════════════════════════════════════════════
/// </summary>
public static class LootFilter
{
    /// <summary>
    /// 六属性碎晶 / 水晶 / 晶簇 的固定 ID 段（2-19，连续）。
    ///
    ///   2-7   火冰风土雷水 碎晶
    ///   8-13  火冰风土雷水 水晶
    ///   14-19 火冰风土雷水 晶簇
    ///
    /// 这是游戏里最老的一批物品，ID 从来没变过，可以硬编码。
    /// </summary>
    private const uint CrystalIdMin = 2;
    private const uint CrystalIdMax = 19;

    /// <summary>
    /// 额外要挡的杂物实例 ID。
    /// 这些不在 2-19 里，但性质一样（惰性晶簇、丰水晶簇等）。
    /// </summary>
    private static readonly HashSet<uint> ExtraJunkIds = new()
    {
        18030,  // 惰性晶簇
        18031,  // 惰性水晶
        24905,  // 丰水晶簇
        4573,   // 过属性晶簇
        4638,   // 过属性水晶
        10099,  // 无属性水晶
        10335,  // 暗物质晶簇
        26819, 26820, 26821, 26822,  // 惰性多面/星形 晶簇/水晶
        36025, 36026, 36027, 36028,  // 惰性树枝状/花瓣状 晶簇/水晶
        43942, 43943, 43944, 43945,  // 惰性多棱/炸裂状 晶簇/水晶
    };

    /// <summary>
    /// 判断一个物品 ID 是不是「不值得记账的杂物」。
    /// 传入的 ID 应该已经剥掉 HQ 偏移。
    /// </summary>
    public static bool IsJunk(uint baseItemId, string? name = null)
    {
        if (baseItemId == 0) return true;
        if (baseItemId == 1) return true;                        // 金币

        // 六属性碎晶 / 水晶 / 晶簇
        if (baseItemId is >= CrystalIdMin and <= CrystalIdMax) return true;

        if (ExtraJunkIds.Contains(baseItemId)) return true;

        // 按名字兜底：魔晶石（壹型～拾型）也是纯杂物
        if (!string.IsNullOrEmpty(name))
        {
            if (name.EndsWith("型", StringComparison.Ordinal)
                && name.Contains("魔晶石", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 判断 HQ 物品是否该忽略。
    ///
    /// 挖宝会掉一堆 HQ 的材料和半成品（山毛榉木材、赤麻布、翠银锭…），
    /// 这些在挖宝场景里没有任何意义 —— 没人会为了这些 HQ 去挖宝，
    /// 记账只会让表更乱。
    /// </summary>
    public static bool IsIgnorableHq(uint itemId) => itemId >= 1_000_000;
}

using System;

namespace TreasureLedger.Marks;

/// <summary>
/// 标记与标点配置。
///
/// ══════════════════════════════════════════════════════════════
/// 每个开关后面跟一个「仅自己」选择框，含义：
///
///   勾选「仅自己」  → 只在你的屏幕上显示，队友看不到，也不发包
///   取消「仅自己」  → 小队播报，队友也能看到
///
/// 默认**全部仅自己**。理由：挖宝会计是个人记账工具，
/// 不该在队友不知情的情况下往队伍共享标记里塞东西。
/// 想帮队伍标点的人可以自己取消勾选。
/// ══════════════════════════════════════════════════════════════
///
/// 技术前提（决定了两种模式怎么实现）：
///
/// **头顶标记（攻击1-5）**：CS 只有 `_markers` 数组，直接写它就是本地，
/// 没有「发给队友」的公开入口 —— 想共享得走 UI 层，另外的活。
/// 所以「仅自己」在头顶标记上是**唯一可行的方式**，
/// 取消勾选时只能给个提示，说明该模式尚未实现。
///
/// **地面标点（A/B/C/D）**：CS 的 `MarkingController.PlaceFieldMarker`
/// 是游戏原生函数（MemberFunction），调用即走正常发包流程，
/// 队友能看到 —— 这正好对应「小队播报」。
/// 「仅自己」则不能调它，只能直接写 `_fieldMarkers` 结构体（纯本地）。
/// </summary>
public sealed class MarkConfig
{
    /// <summary>顺序怪自动打标记（洋葱→攻击1，茄子→攻击2，蒜头→3，番茄→4，王后→5）。</summary>
    public bool EnableOrderMarks { get; set; } = true;

    /// <summary>顺序怪标记是否仅自己可见。默认 true。</summary>
    public bool OrderMarksLocalOnly { get; set; } = true;

    /// <summary>金币怪自动打标记（按出现顺序轮转攻击1-5）。</summary>
    public bool EnableTreasureMarks { get; set; } = true;

    /// <summary>金币怪标记是否仅自己可见。默认 true。</summary>
    public bool TreasureMarksLocalOnly { get; set; } = true;

    /// <summary>进神殿自动放地面标点（十字四点）。</summary>
    public bool EnableShrineWaymarks { get; set; } = true;

    /// <summary>
    /// 神殿标点是否仅自己可见。默认 true。
    ///
    /// true  → 直接写结构体，纯本地，队友看不到
    /// false → 走游戏原生函数，正常发包，队友能看到
    /// </summary>
    public bool ShrineWaymarksLocalOnly { get; set; } = true;

    /// <summary>离开副本时清掉自己放的标点。</summary>
    public bool ClearWaymarksOnExit { get; set; } = true;
}

using System;

namespace TreasureLedger.Maps;

/// <summary>
/// 宝图自动定位的配置。
///
/// 解读宝图后自动把地图定位到挖掘点。
/// 只在本地打开地图界面，不占队伍标点、不发包。
/// </summary>
public sealed class TreasureMapConfig
{
    /// <summary>
    /// 总开关。默认关闭 —— 它会替你弹出地图，
    /// 得用户自己愿意才开。
    /// </summary>
    public bool Enabled { get; set; } = false;
}

namespace Starward.Features.Migration;

internal sealed class ImportSummary
{
    public int PlayTime, Gacha, Settings, Games, Wallpapers, Skipped;

    public string ResultText => PlayTime + Gacha + Settings + Games + Wallpapers == 0
        ? "未发现可新增的兼容数据，已有 Plus 数据保持不变。"
        : $"已合并新增数据：时长记录 {PlayTime} 条、抽卡历史 {Gacha} 条、设置 {Settings} 项、游戏位置 {Games} 项、壁纸 {Wallpapers} 张。";
}

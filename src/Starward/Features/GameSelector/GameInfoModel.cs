using CommunityToolkit.Mvvm.ComponentModel;
using Starward.Core.HoYoPlay;
using Starward.Helpers;
using Microsoft.UI.Xaml.Media;


namespace Starward.Features.GameSelector;

public class GameInfoModel : ObservableObject
{
    public GameInfo GameInfo { get; set; }
    public FontFamily GameFontFamily => GameTypography.ForGame(GameInfo.GameBiz.Value) ?? FontFamily.XamlAutoFontFamily;

    public bool IsPinned { get; set => SetProperty(ref field, value); }

    public bool EnableReservation => GameInfo.DisplayStatus is "LAUNCHER_GAME_DISPLAY_STATUS_RESERVATION_ENABLED";

    public GameInfoModel(GameInfo gameInfo)
    {
        GameInfo = gameInfo;
    }
}

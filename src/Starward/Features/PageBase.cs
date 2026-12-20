using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Helpers;
using Windows.Foundation;
using System.Threading;

namespace Starward.Features;

[INotifyPropertyChanged]
public abstract partial class PageBase : Page
{

    public GameId CurrentGameId { get; protected set => SetProperty(ref field, value); }

    public GameBiz CurrentGameBiz { get; protected set => SetProperty(ref field, value); }

    private CancellationTokenSource UnloadCancellationTokenSource = new();
    private CancellationToken _unloadCancellationToken;

    protected CancellationToken UnloadCancellationToken => _unloadCancellationToken;


    public PageBase()
    {
        _unloadCancellationToken = UnloadCancellationTokenSource.Token;
        Loaded += PageEx_Loaded;
        Unloaded += PageEx_Unloaded;
    }



    private void PageEx_Loaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_unloadCancellationToken.IsCancellationRequested)
        {
            UnloadCancellationTokenSource = new();
            _unloadCancellationToken = UnloadCancellationTokenSource.Token;
        }
        OnLoaded();
    }


    private void PageEx_Unloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_unloadCancellationToken.IsCancellationRequested) return;
        UnloadCancellationTokenSource.Cancel();
        OnUnloaded();
        UnloadCancellationTokenSource.Dispose();
    }


    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is GameId id)
        {
            CurrentGameId = id;
            CurrentGameBiz = id.GameBiz;
        }
        else if (e.Parameter is GameBiz biz)
        {
            CurrentGameBiz = biz;
            CurrentGameId = GameId.FromGameBiz(biz)!;
        }
        GameTypography.ApplyPage(this, CurrentGameBiz.Value);
    }

    protected IAsyncOperation<ContentDialogResult> ShowGameDialogAsync(ContentDialog dialog)
    {
        if (GameFontPolicy.IsGamePage(GetType().Name)) GameTypography.Apply(dialog, CurrentGameBiz.Value);
        return dialog.ShowWithMotionAsync();
    }


    protected virtual void OnLoaded()
    {

    }


    protected virtual void OnUnloaded()
    {

    }


    protected void TextBlock_IsTextTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args)
    {
        if (sender.FontSize > 12)
        {
            sender.FontSize -= 1;
        }
    }

}

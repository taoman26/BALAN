using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BALAN.UI.ViewModels;

namespace BALAN.UI.Tray;

/// <summary>
/// XEmbed 方式のトレイにはメニュー機能が無いため、右クリックで出す簡易メニュー(枠なしの小さなウィンドウ)。
/// 項目: Show BALAN / Connect(Disconnect)/ Scroll Mode(クリックで切替)/ Exit。他の場所を操作すると閉じる。
/// </summary>
public sealed class TrayMenuWindow : Window
{
    public TrayMenuWindow(MainViewModel viewModel)
    {
        SystemDecorations = SystemDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = new SolidColorBrush(Color.Parse("#2B2D38"));

        var connect = MenuButton(string.Empty, viewModel.ConnectCommand);
        connect.Bind(ContentProperty, new Avalonia.Data.Binding(nameof(MainViewModel.ConnectButtonText)) { Source = viewModel });

        var mode = MenuButton(string.Empty, viewModel.ToggleScrollModeCommand);
        mode.Bind(ContentProperty, new Avalonia.Data.Binding(nameof(MainViewModel.ScrollModeMenuText)) { Source = viewModel });

        Content = new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#4A4D5E")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = new StackPanel
            {
                MinWidth = 240,
                Children =
                {
                    MenuButton("Show BALAN", viewModel.ShowWindowCommand),
                    connect,
                    mode,
                    new Border { Height = 1, Margin = new Thickness(4, 4), Background = new SolidColorBrush(Color.Parse("#4A4D5E")) },
                    MenuButton("Exit", viewModel.ExitCommand),
                },
            },
        };

        Deactivated += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
            {
                Close();
            }
        };
    }

    /// <summary>画面上のカーソル位置の近く(画面内に収まる位置)に表示する。</summary>
    public void ShowAt(PixelPoint cursor)
    {
        // ウィンドウマネージャ(Xfce の xfwm4 など)は、表示の直後に独自の配置ルールで置き直すことがある。
        // 表示後に少し間を置いて、もう一度カーソルの近くへ動かす。
        Opened += (_, _) =>
        {
            PlaceNear(cursor);
            Activate();
            foreach (var delay in new[] { 50, 150, 400 })
            {
                DispatcherTimer.RunOnce(() => PlaceNear(cursor), TimeSpan.FromMilliseconds(delay));
            }
        };
        Position = cursor;
        Show();
    }

    /// <summary>カーソルの近くで、画面(作業領域)からはみ出さない位置を計算して移動する。</summary>
    private void PlaceNear(PixelPoint cursor)
    {
        if (!IsVisible)
        {
            return;
        }

        var screen = Screens.ScreenFromPoint(cursor) ?? Screens.Primary;
        var position = TrayMenuPlacement.Calculate(
            cursor,
            PixelSize.FromSize(Bounds.Size, screen?.Scaling ?? 1.0),
            screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080));
        if (Position != position)
        {
            Position = position;
        }
    }

    private Button MenuButton(string text, System.Windows.Input.ICommand command)
    {
        var button = new Button
        {
            Content = text,
            Command = command,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            Padding = new Thickness(12, 6),
        };
        button.Click += (_, _) => Close();
        return button;
    }
}

/// <summary>トレイメニューの表示位置の計算(画面部品に依存しない純粋なロジック)。</summary>
public static class TrayMenuPlacement
{
    /// <summary>
    /// カーソル位置から、作業領域に収まる左上の位置を返す。
    /// トレイが画面の下半分にあれば上へ、上半分なら下へ開く。右端からはみ出す場合は左へずらす。
    /// </summary>
    public static PixelPoint Calculate(PixelPoint cursor, PixelSize menu, PixelRect area)
    {
        var x = Math.Min(cursor.X, area.Right - menu.Width);
        var y = cursor.Y > area.Y + area.Height / 2 ? cursor.Y - menu.Height : cursor.Y;
        y = Math.Min(y, area.Bottom - menu.Height);
        return new PixelPoint(Math.Max(area.X, x), Math.Max(area.Y, y));
    }
}

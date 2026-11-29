using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using BALAN.Core.Abstractions;
using BALAN.UI.Tray;
using BALAN.UI.ViewModels;
using BALAN.UI.Views;

namespace BALAN.UI;

/// <summary>起動・終了のつなぎ込みのみ。画面のロジックは ViewModel にある。</summary>
public partial class App : Application
{
    private readonly Func<MainViewModel>? _viewModelFactory;
    private readonly AppOptions _options;
    private MainViewModel? _viewModel;
    private readonly IAppLog _log = new NullAppLog();
    private TrayController? _tray;

    /// <summary>XAML デザイナー用。実行時は使わない。</summary>
    public App()
    {
        _options = new AppOptions();
    }

    /// <param name="viewModelFactory">
    /// ViewModel の生成。ReactiveUI のスケジューラ(UI スレッド)が Avalonia の初期化で設定されるより前に作ると、
    /// コマンドの状態変化が別スレッドで通知されて落ちるため、初期化完了後(ここ)で呼ぶ。
    /// </param>
    public App(Func<MainViewModel> viewModelFactory, AppOptions options, IAppLog? log = null)
    {
        _viewModelFactory = viewModelFactory;
        _options = options;
        _log = log ?? new NullAppLog();
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && _viewModelFactory is not null)
        {
            var viewModel = _viewModel = _viewModelFactory();
            var window = new MainWindow { DataContext = viewModel };

            // トレイ方式は環境に合わせて選ぶ。使える方式が無ければ、隠すと戻れなくなるので常駐(非表示化)しない。
            var backend = _options.HideToTray ? TrayBackendFactory.Create(this, viewModel, _log) : null;
            var startHidden = backend is not null && _options.StartHidden;
            if (backend is not null)
            {
                _log.Info($"System tray: {backend.Name}");
                _tray = new TrayController(desktop, window, viewModel, backend);
            }

            if (startHidden)
            {
                // 常駐起動: ウィンドウを最初から出さない(トレイから表示したときに初めて開く)。
                // 以前は表示した直後に隠していたが、ウィンドウマネージャによっては(Enlightenment など)
                // 中身の無い枠が画面に残るため、MainWindow に設定せず、終了はトレイの Exit などで明示的に行う。
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
            else
            {
                desktop.MainWindow = window;
            }

            if (_options.AutoConnect)
            {
                if (startHidden)
                {
                    // ウィンドウが開かれないので、起動の完了後にそのまま始める。
                    Dispatcher.UIThread.Post(async () => await viewModel.InitializeAsync());
                }
                else
                {
                    OnFirstOpened(window, async () => await viewModel.InitializeAsync());
                }
            }

            // 終了時: 設定を保存し、切断し、トレイを片付ける。
            // ここで e.Cancel = true にして後から改めて終了する作りにしてはいけない。
            // Windows の OS シャットダウン/ログオフでは、キャンセルがシャットダウンの阻止として扱われ、止まってしまう。
            // 後始末は(時間を区切って)その場で済ませ、キャンセルせずに終了させる。
            var cleanedUp = false;
            desktop.ShutdownRequested += (_, _) =>
            {
                if (cleanedUp)
                {
                    return;
                }

                cleanedUp = true;
                ShutdownCleanup.Run(viewModel.ShutdownAsync, TimeSpan.FromSeconds(2));
                try
                {
                    _tray?.Dispose();
                }
                catch
                {
                    // 終了処理の失敗で終了を妨げない。
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// 最初に開かれたときだけ動かす。Avalonia の Opened は、トレイから再表示するたびにも発生するため、
    /// 毎回動かすと、常駐起動の設定ではトレイから出したウィンドウがすぐ隠れ、自動接続では再表示のたびに接続し直してしまう。
    /// </summary>
    internal static void OnFirstOpened(Window window, Action action)
    {
        void Handler(object? sender, EventArgs e)
        {
            window.Opened -= Handler;
            action();
        }

        window.Opened += Handler;
    }
}

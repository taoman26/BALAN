using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using BALAN.UI.ViewModels;

namespace BALAN.UI.Tray;

/// <summary>
/// 常駐の要。ウィンドウの「閉じる」「最小化」を「非表示」に置き換え、トレイ(<see cref="ITrayBackend"/>)と ViewModel をつなぐ。
/// 終了はトレイメニューの Exit から。アイコンの右下の丸が接続状態(赤/黄/緑)を表す。
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly Window _window;
    private readonly MainViewModel _viewModel;
    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly ITrayBackend _backend;
    private readonly IDisposable _stateSubscription;
    private bool _exiting;
    private bool _disposed;

    public TrayController(
        IClassicDesktopStyleApplicationLifetime lifetime,
        Window window,
        MainViewModel viewModel,
        ITrayBackend backend)
    {
        _lifetime = lifetime;
        _window = window;
        _viewModel = viewModel;
        _backend = backend;

        _backend.SetState(viewModel.IndicatorState);
        _backend.SetToolTip(viewModel.TrayToolTip);

        _window.Closing += OnClosing;
        _stateSubscription = _window.GetObservable(Window.WindowStateProperty).Subscribe(new StateObserver(OnStateChanged));

        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.ShowWindowRequested += OnShow;
        _viewModel.MinimizeRequested += OnMinimize;
        _viewModel.ExitRequested += OnExit;
        _lifetime.Exit += OnLifetimeExit;
    }

    /// <summary>使っているトレイ方式の名前(ログ用)。</summary>
    public string BackendName => _backend.Name;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel.ShowWindowRequested -= OnShow;
        _viewModel.MinimizeRequested -= OnMinimize;
        _viewModel.ExitRequested -= OnExit;
        _lifetime.Exit -= OnLifetimeExit;
        _window.Closing -= OnClosing;
        _stateSubscription.Dispose();
        _backend.Dispose();
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IndicatorState))
        {
            _backend.SetState(_viewModel.IndicatorState);
        }

        if (e.PropertyName is nameof(MainViewModel.TrayToolTip))
        {
            _backend.SetToolTip(_viewModel.TrayToolTip);
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (TrayPolicy.ShouldHideInsteadOfClose(e.CloseReason, _exiting))
        {
            e.Cancel = true;
            HideWindow();
        }
    }

    private void OnStateChanged(WindowState state)
    {
        if (!TrayPolicy.ShouldHideOnStateChange(state, _exiting))
        {
            return;
        }

        // 状態変更の通知の最中にウィンドウを操作しないよう、少し後で行う。
        // ここで通常状態へ戻すと、ウィンドウマネージャ(Xfce の xfwm4 など)が隠した後に「元に戻す」を実行して
        // 再表示してしまうため、隠すだけにする。通常状態へは、再表示するときに戻す(OnShow)。
        Dispatcher.UIThread.Post(HideWindow);
    }

    /// <summary>
    /// ウィンドウを隠す。Linux(X11)では、ウィンドウマネージャに「引っ込めた」ことも伝える
    /// (Enlightenment は、これが無いと中身の無い枠を画面に残す)。
    /// </summary>
    private void HideWindow()
    {
        _window.Hide();
        if (OperatingSystem.IsLinux()
            && _window.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle)
        {
            // Avalonia 側の非表示の要求が X サーバーへ送られてから通知する。
            DispatcherTimer.RunOnce(() => X11.X11Withdraw.Notify(handle.Handle), TimeSpan.FromMilliseconds(50));
        }
    }

    private void OnShow(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    });

    private void OnMinimize(object? sender, EventArgs e) => Dispatcher.UIThread.Post(HideWindow);

    private void OnExit(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        _exiting = true;
        _lifetime.Shutdown();
    });

    private void OnLifetimeExit(object? sender, ControlledApplicationLifetimeExitEventArgs e) => Dispose();

    private sealed class StateObserver : IObserver<WindowState>
    {
        private readonly Action<WindowState> _onNext;

        public StateObserver(Action<WindowState> onNext) => _onNext = onNext;

        public void OnNext(WindowState value) => _onNext(value);

        public void OnError(Exception error)
        {
        }

        public void OnCompleted()
        {
        }
    }
}

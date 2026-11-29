using Avalonia;
using BALAN.Core.Abstractions;
using BALAN.UI.Tray.X11;
using BALAN.UI.ViewModels;

namespace BALAN.UI.Tray;

/// <summary>
/// 実行環境で使えるトレイ方式を選ぶ。
/// Windows: Avalonia 標準。
/// Linux: XEmbed(Xfce など従来型)→ StatusNotifierItem(KDE・GNOME の拡張・Enlightenment など。BALAN 自前の実装)の順に試し、
/// どちらも使えなければ null(その場合は、ウィンドウを隠すと戻れなくなるので、トレイ常駐は行わない)。
/// 環境変数 <c>BALAN_TRAY</c> で方式を指定できる(<c>xembed</c> / <c>sni</c> / <c>none</c>)。
/// </summary>
public static class TrayBackendFactory
{
    public static ITrayBackend? Create(Application application, MainViewModel viewModel, IAppLog log)
    {
        try
        {
            if (!OperatingSystem.IsLinux())
            {
                return new AvaloniaTrayBackend(application, viewModel);
            }

            var forced = Environment.GetEnvironmentVariable("BALAN_TRAY")?.Trim().ToLowerInvariant();
            if (forced == "none")
            {
                log.Info("System tray disabled by BALAN_TRAY=none");
                return null;
            }

            if (forced is null or "" or "xembed")
            {
                var xembed = X11TrayBackend.TryCreate(viewModel, log);
                if (xembed is not null)
                {
                    return xembed;
                }
            }

            if (forced is null or "" or "sni")
            {
                var sni = SniTrayBackend.TryCreate(viewModel, log);
                if (sni is not null)
                {
                    return sni;
                }
            }

            log.Info("No system tray found (neither XEmbed nor StatusNotifier). The close button will exit the app.");
            return null;
        }
        catch (Exception ex)
        {
            log.Info($"System tray unavailable: {ex.Message}");
            return null;
        }
    }
}

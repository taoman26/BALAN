using Avalonia;
using BALAN.Core.Domain;
using BALAN.UI.Tray;
using BALAN.UI.Tray.Sni;
using BALAN.UI.Tray.X11;

namespace BALAN.Tests;

public class TrayMenuPlacementTests
{
    private static readonly PixelRect Area = new(0, 26, 1920, 1054); // 上に 26px のパネル
    private static readonly PixelSize Menu = new(240, 150);

    [Fact]
    public void TopPanel_OpensBelowTheCursor_InsideTheWorkingArea()
    {
        // Xfce のトレイ(画面上端)で右クリック: カーソルはパネル内(作業領域の外)なので、作業領域の上端に合わせる。
        Assert.Equal(new PixelPoint(1500, 26), TrayMenuPlacement.Calculate(new PixelPoint(1500, 13), Menu, Area));
    }

    [Fact]
    public void BottomPanel_OpensAboveTheCursor()
    {
        var area = new PixelRect(0, 0, 1920, 1040);

        Assert.Equal(new PixelPoint(1600, 1040 - 150), TrayMenuPlacement.Calculate(new PixelPoint(1600, 1060), Menu, area));
    }

    [Fact]
    public void NearTheRightEdge_ShiftsLeft()
    {
        Assert.Equal(1920 - 240, TrayMenuPlacement.Calculate(new PixelPoint(1900, 13), Menu, Area).X);
    }

    [Fact]
    public void NeverLeavesTheWorkingAreaOnTheLeftOrTop()
    {
        Assert.Equal(new PixelPoint(0, 26), TrayMenuPlacement.Calculate(new PixelPoint(-50, -50), Menu, Area));
    }
}

public class StatusNotifierTrayTests
{
    [Fact]
    public void ToArgb_ReordersBgraIntoNetworkOrderArgb()
    {
        // B,G,R,A = 1,2,3,4 → A,R,G,B = 4,3,2,1
        Assert.Equal(new byte[] { 4, 3, 2, 1 }, StatusNotifierTray.ToArgb(new BgraImage(1, 1, new byte[] { 1, 2, 3, 4 })));
    }

    [Fact]
    public void RootMenuItem_DeclaresSubmenuChildren()
    {
        // Enlightenment などは、ルートに children-display = submenu が無いとメニューを開かない。
        Assert.Equal("submenu", DBusMenuLayout.Properties(null)["children-display"]);
    }

    [Fact]
    public void Separator_HasTypeSeparatorAndNoLabel()
    {
        var properties = DBusMenuLayout.Properties(TrayMenuEntry.Separator(4));

        Assert.Equal("separator", properties["type"]);
        Assert.False(properties.ContainsKey("label"));
    }

    [Fact]
    public void Item_HasLabelEnabledAndVisible()
    {
        var properties = DBusMenuLayout.Properties(new TrayMenuEntry(2, "Connect", Enabled: false));

        Assert.Equal("Connect", properties["label"]);
        Assert.Equal(false, properties["enabled"]);
        Assert.Equal(true, properties["visible"]);
    }

    [Fact]
    public void TrayMenu_HasShowConnectModeSeparatorExit_WithUniqueIds()
    {
        var menu = SniTrayBackend.BuildMenu("Disconnect", connectEnabled: true, "Scroll Mode: Vertical  (click to switch)");

        Assert.Equal(
            new[] { "Show BALAN", "Disconnect", "Scroll Mode: Vertical  (click to switch)", "", "Exit" },
            menu.Select(e => e.Label));
        Assert.True(menu[3].IsSeparator);
        Assert.Equal(menu.Count, menu.Select(e => e.Id).Distinct().Count());
        Assert.DoesNotContain(menu, e => e.Id == 0); // 0 はルート
    }

    [Fact]
    public void TrayMenu_ReflectsWhetherConnectIsAvailable()
    {
        Assert.False(SniTrayBackend.BuildMenu("Connect", connectEnabled: false, "m")[1].Enabled);
    }

    [Fact]
    public void IconNames_AreDistinctPerState()
    {
        var names = Enum.GetValues<ConnectionState>().Select(SniTrayBackend.IconName).ToList();

        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal("balan-tray-connecting", SniTrayBackend.IconName(ConnectionState.Connecting));
    }
}

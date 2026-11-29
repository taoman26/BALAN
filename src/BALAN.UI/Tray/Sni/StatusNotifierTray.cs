using System.Text;
using BALAN.UI.Tray.X11;
using Tmds.DBus.Protocol;

namespace BALAN.UI.Tray.Sni;

/// <summary>トレイのメニュー項目。<see cref="IsSeparator"/> のときはラベルを使わない。</summary>
public sealed record TrayMenuEntry(int Id, string Label, bool Enabled = true, bool IsSeparator = false)
{
    public static TrayMenuEntry Separator(int id) => new(id, string.Empty, IsSeparator: true);
}

/// <summary>
/// DBus の StatusNotifierItem(SNI)と DBusMenu(com.canonical.dbusmenu)によるシステムトレイ。
/// KDE、GNOME(AppIndicator 拡張)、Enlightenment、Xfce の Status Tray など、SNI 対応のトレイに表示される。
/// <para>
/// Avalonia 標準の SNI 実装には、Status に仕様外の値(ツールチップの文字列)を入れる不具合と、
/// メニューのルート項目に children-display を付けない不具合がある。Enlightenment は前者でアイコンを表示せず、
/// 後者でメニューを開かない。そのため、仕様どおりに自前で実装する。
/// </para>
/// DBus の要求は接続ライブラリのスレッドから届き、イベントもそのスレッドから発火する。
/// </summary>
public sealed class StatusNotifierTray : IDisposable
{
    public const string ItemPath = "/StatusNotifierItem";
    public const string MenuPath = "/MenuBar";

    private const string ItemInterface = "org.kde.StatusNotifierItem";
    private const string MenuInterface = "com.canonical.dbusmenu";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    private const string WatcherName = "org.kde.StatusNotifierWatcher";
    private const string WatcherPath = "/StatusNotifierWatcher";
    private const string ItemTitle = "BALAN";

    /// <summary>トレイに渡すアイコンの大きさ。トレイが表示の大きさに近いものを選ぶ。</summary>
    private static readonly int[] PixmapSizes = { 16, 22, 24, 32, 48, 64 };

    private static readonly string[] ItemPropertyNames =
    {
        "Category", "Id", "Title", "Status", "WindowId", "IconThemePath", "Menu", "ItemIsMenu", "IconName",
        "IconPixmap", "OverlayIconName", "OverlayIconPixmap", "AttentionIconName", "AttentionIconPixmap",
        "AttentionMovieName", "ToolTip",
    };

    private static readonly string[] MenuPropertyNames = { "Version", "TextDirection", "Status", "IconThemePath" };

    private readonly object _gate = new();
    private Connection? _connection;
    private IDisposable? _watcherSubscription;
    private string _serviceName = string.Empty;
    private IReadOnlyList<(int Size, byte[] Argb)> _pixmaps = Array.Empty<(int, byte[])>();
    private string _toolTip = ItemTitle;
    private string _iconName = string.Empty;
    private string _iconThemePath = string.Empty;
    private IReadOnlyList<TrayMenuEntry> _menu = Array.Empty<TrayMenuEntry>();
    private uint _revision = 1;
    private bool _disposed;

    /// <summary>アイコンの左クリック(トレイが Activate を送る場合。KDE など)。</summary>
    public event EventHandler? Activated;

    /// <summary>メニュー項目が選ばれた。引数は項目の Id。</summary>
    public event EventHandler<int>? MenuItemClicked;

    /// <summary>診断メッセージ。</summary>
    public event EventHandler<string>? Diagnostic;

    /// <summary>
    /// セッションバスに接続し、トレイ(StatusNotifierWatcher)へ登録する。
    /// セッションバスやトレイが無い、登録を拒まれたなどの場合は false(例外は投げない)。
    /// </summary>
    /// <param name="image">アイコン(画素データ。IconPixmap として渡す)。</param>
    /// <param name="iconName">アイコン名(<paramref name="iconThemePath"/> 内のテーマから探される)。空なら画素データのみ。</param>
    /// <param name="iconThemePath">アイコン名を探すテーマのフォルダ。</param>
    /// <param name="menu">メニューの項目。</param>
    public async Task<bool> StartAsync(BgraImage image, string iconName, string iconThemePath, IReadOnlyList<TrayMenuEntry> menu)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(menu);
        lock (_gate)
        {
            _pixmaps = CreatePixmaps(image);
            _iconName = iconName ?? string.Empty;
            _iconThemePath = iconThemePath ?? string.Empty;
            _menu = menu;
        }

        var address = Address.Session;
        if (string.IsNullOrEmpty(address))
        {
            Report("SNI: no D-Bus session bus (DBUS_SESSION_BUS_ADDRESS is not set)");
            return false;
        }

        try
        {
            var connection = new Connection(address);
            await connection.ConnectAsync().ConfigureAwait(false);
            _connection = connection;
            _serviceName = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-1";

            await CallAsync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "RequestName",
                "su", (ref MessageWriter w) =>
                {
                    w.WriteString(_serviceName);
                    w.WriteUInt32(4); // DBUS_NAME_FLAG_DO_NOT_QUEUE
                }).ConfigureAwait(false);

            connection.AddMethodHandlers(new IMethodHandler[] { new Handler(this, ItemPath), new Handler(this, MenuPath) });
            await RegisterAsync().ConfigureAwait(false);

            // トレイ側(パネルの再起動など)が入れ替わったら、登録し直す。
            _watcherSubscription = await connection.AddMatchAsync(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = "org.freedesktop.DBus",
                    Interface = "org.freedesktop.DBus",
                    Member = "NameOwnerChanged",
                    Arg0 = WatcherName,
                },
                static (Message message, object? _) =>
                {
                    var reader = message.GetBodyReader();
                    reader.ReadString();
                    reader.ReadString();
                    return reader.ReadString();
                },
                (Exception? error, string newOwner, object? _, object? _) =>
                {
                    if (error is null && !string.IsNullOrEmpty(newOwner))
                    {
                        Report("SNI: tray host restarted; registering again");
                        _ = RegisterSafelyAsync();
                    }
                },
                ObserverFlags.None,
                readerState: null,
                handlerState: null,
                emitOnCapturedContext: false).ConfigureAwait(false);

            Report($"SNI: registered as {_serviceName}");
            return true;
        }
        catch (Exception ex)
        {
            Report($"SNI: registration failed ({ex.Message})");
            Dispose();
            return false;
        }
    }

    /// <summary>
    /// アイコンを差し替える。トレイによって、アイコン名で探すもの(Enlightenment など。画素データの変更は描き直さない)と、
    /// 画素データを使うものがあるため、両方を更新する。
    /// </summary>
    public void SetIcon(BgraImage image, string iconName)
    {
        ArgumentNullException.ThrowIfNull(image);
        lock (_gate)
        {
            _pixmaps = CreatePixmaps(image);
            _iconName = iconName ?? string.Empty;
        }

        EmitSignal(ItemPath, ItemInterface, "NewIcon");
    }

    /// <summary>ツールチップの文字列を変える。</summary>
    public void SetToolTip(string text)
    {
        lock (_gate)
        {
            if (_toolTip == text)
            {
                return;
            }

            _toolTip = text ?? string.Empty;
        }

        EmitSignal(ItemPath, ItemInterface, "NewToolTip");
    }

    /// <summary>メニューの項目(ラベルや有効/無効)を差し替え、トレイに作り直しを知らせる。</summary>
    public void SetMenu(IReadOnlyList<TrayMenuEntry> menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        uint revision;
        lock (_gate)
        {
            _menu = menu;
            revision = ++_revision;
        }

        EmitSignal(MenuPath, MenuInterface, "LayoutUpdated", "ui", (ref MessageWriter w) =>
        {
            w.WriteUInt32(revision);
            w.WriteInt32(0);
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcherSubscription?.Dispose();
        _connection?.Dispose();
        _connection = null;
    }

    /// <summary>
    /// SNI の IconPixmap の形式(ARGB32、ネットワークバイトオーダー = A,R,G,B の順)に変換する。
    /// </summary>
    public static byte[] ToArgb(BgraImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var source = image.Pixels;
        var result = new byte[source.Length];
        for (var i = 0; i < source.Length; i += 4)
        {
            result[i] = source[i + 3];     // A
            result[i + 1] = source[i + 2]; // R
            result[i + 2] = source[i + 1]; // G
            result[i + 3] = source[i];     // B
        }

        return result;
    }

    private static IReadOnlyList<(int Size, byte[] Argb)> CreatePixmaps(BgraImage image) =>
        PixmapSizes.Select(size => (size, ToArgb(image.ScaledTo(size, size)))).ToList();

    private void Report(string message) => Diagnostic?.Invoke(this, message);

    private Task RegisterAsync() =>
        CallAsync(WatcherName, WatcherPath, WatcherName, "RegisterStatusNotifierItem", "s",
            (ref MessageWriter w) => w.WriteString(_serviceName));

    private async Task RegisterSafelyAsync()
    {
        try
        {
            await RegisterAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Report($"SNI: registering again failed ({ex.Message})");
        }
    }

    private delegate void BodyWriter(ref MessageWriter writer);

    private Task CallAsync(string destination, string path, string @interface, string member, string signature, BodyWriter body)
    {
        var connection = _connection ?? throw new InvalidOperationException("Not connected.");
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(destination, path, @interface, member, signature);
            body(ref writer);
            return connection.CallMethodAsync(writer.CreateMessage());
        }
        finally
        {
            writer.Dispose();
        }
    }

    private void EmitSignal(string path, string @interface, string member, string? signature = null, BodyWriter? body = null)
    {
        var connection = _connection;
        if (connection is null || _disposed)
        {
            return;
        }

        try
        {
            var writer = connection.GetMessageWriter();
            try
            {
                writer.WriteSignalHeader(null, path, @interface, member, signature);
                body?.Invoke(ref writer);
                connection.TrySendMessage(writer.CreateMessage());
            }
            finally
            {
                writer.Dispose();
            }
        }
        catch (Exception ex)
        {
            Report($"SNI: failed to send {member} ({ex.Message})");
        }
    }

    // ---------------------------------------------------------------- 要求の処理

    private void Handle(MethodContext context, string path)
    {
        try
        {
            if (context.IsDBusIntrospectRequest)
            {
                var xml = path == ItemPath ? ItemIntrospection : MenuIntrospection;
                context.ReplyIntrospectXml(new ReadOnlyMemory<byte>[] { Encoding.UTF8.GetBytes(xml) });
                return;
            }

            var request = context.Request;
            var @interface = request.InterfaceAsString;
            var member = request.MemberAsString;

            if (@interface == PropertiesInterface)
            {
                HandleProperties(context, path, member);
            }
            else if (path == ItemPath && @interface == ItemInterface)
            {
                HandleItemMethod(context, member);
            }
            else if (path == MenuPath && @interface == MenuInterface)
            {
                HandleMenuMethod(context, member);
            }
            else
            {
                context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method {@interface}.{member}");
            }
        }
        catch (Exception ex)
        {
            if (!context.ReplySent && !context.NoReplyExpected)
            {
                context.ReplyError("org.freedesktop.DBus.Error.Failed", ex.Message);
            }
        }
    }

    private void HandleProperties(MethodContext context, string path, string? member)
    {
        var reader = context.Request.GetBodyReader();
        var names = path == ItemPath ? ItemPropertyNames : MenuPropertyNames;
        switch (member)
        {
            case "Get":
            {
                reader.ReadString(); // interface
                var name = reader.ReadString();
                if (!names.Contains(name))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", $"Unknown property {name}");
                    return;
                }

                var writer = context.CreateReplyWriter("v");
                WriteProperty(ref writer, path, name);
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            case "GetAll":
            {
                var writer = context.CreateReplyWriter("a{sv}");
                var dictionary = writer.WriteDictionaryStart();
                foreach (var name in names)
                {
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString(name);
                    WriteProperty(ref writer, path, name);
                }

                writer.WriteDictionaryEnd(dictionary);
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            case "Set":
                context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", "Properties are read-only.");
                return;

            default:
                context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method {member}");
                return;
        }
    }

    private void WriteProperty(ref MessageWriter writer, string path, string name)
    {
        if (path == ItemPath)
        {
            WriteItemProperty(ref writer, name);
        }
        else
        {
            WriteMenuProperty(ref writer, name);
        }
    }

    private void WriteItemProperty(ref MessageWriter writer, string name)
    {
        switch (name)
        {
            case "Category":
                writer.WriteVariantString("ApplicationStatus");
                break;
            case "Id":
            case "Title":
                writer.WriteVariantString(ItemTitle);
                break;
            case "Status":
                writer.WriteVariantString("Active");
                break;
            case "WindowId":
                writer.WriteVariantInt32(0);
                break;
            case "Menu":
                writer.WriteVariantObjectPath(MenuPath);
                break;
            case "ItemIsMenu":
                writer.WriteVariantBool(false);
                break;
            case "IconName":
                writer.WriteVariantString(CurrentIcon().Name);
                break;
            case "IconThemePath":
                writer.WriteVariantString(CurrentIcon().ThemePath);
                break;
            case "IconPixmap":
                writer.WriteSignature("a(iiay)");
                WritePixmaps(ref writer, CurrentPixmaps());
                break;
            case "OverlayIconPixmap":
            case "AttentionIconPixmap":
                writer.WriteSignature("a(iiay)");
                WritePixmaps(ref writer, Array.Empty<(int, byte[])>());
                break;
            case "ToolTip":
                writer.WriteSignature("(sa(iiay)ss)");
                writer.WriteStructureStart();
                writer.WriteString(string.Empty);
                WritePixmaps(ref writer, Array.Empty<(int, byte[])>());
                writer.WriteString(ItemTitle);
                writer.WriteString(CurrentToolTip());
                break;
            default:
                // OverlayIconName、AttentionIconName、AttentionMovieName
                writer.WriteVariantString(string.Empty);
                break;
        }
    }

    private static void WriteMenuProperty(ref MessageWriter writer, string name)
    {
        switch (name)
        {
            case "Version":
                writer.WriteVariantUInt32(3);
                break;
            case "TextDirection":
                writer.WriteVariantString("ltr");
                break;
            case "Status":
                writer.WriteVariantString("normal");
                break;
            default: // IconThemePath
                writer.WriteSignature("as");
                writer.WriteArray(Array.Empty<string>());
                break;
        }
    }

    private static void WritePixmaps(ref MessageWriter writer, IReadOnlyList<(int Size, byte[] Argb)> pixmaps)
    {
        var array = writer.WriteArrayStart(DBusType.Struct);
        foreach (var (size, argb) in pixmaps)
        {
            writer.WriteStructureStart();
            writer.WriteInt32(size);
            writer.WriteInt32(size);
            writer.WriteArray(argb);
        }

        writer.WriteArrayEnd(array);
    }

    private void HandleItemMethod(MethodContext context, string? member)
    {
        switch (member)
        {
            case "Activate":
                Activated?.Invoke(this, EventArgs.Empty);
                break;
            case "SecondaryActivate":
            case "ContextMenu":
            case "Scroll":
                // メニューは DBusMenu で提供するので、ここでは何もしない。
                break;
            default:
                context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method {member}");
                return;
        }

        ReplyEmpty(context);
    }

    private void HandleMenuMethod(MethodContext context, string? member)
    {
        var reader = context.Request.GetBodyReader();
        switch (member)
        {
            case "GetLayout":
            {
                var parentId = reader.ReadInt32();
                var depth = reader.ReadInt32();
                var (revision, menu) = Snapshot();
                var writer = context.CreateReplyWriter("u(ia{sv}av)");
                writer.WriteUInt32(revision);
                WriteLayout(ref writer, menu, parentId, depth);
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            case "GetGroupProperties":
            {
                var ids = reader.ReadArrayOfInt32();
                var (_, menu) = Snapshot();
                var targets = ids.Length == 0 ? menu.Select(e => e.Id).Prepend(0).ToArray() : ids;
                var writer = context.CreateReplyWriter("a(ia{sv})");
                var array = writer.WriteArrayStart(DBusType.Struct);
                foreach (var id in targets)
                {
                    if (id != 0 && menu.All(e => e.Id != id))
                    {
                        continue;
                    }

                    writer.WriteStructureStart();
                    writer.WriteInt32(id);
                    WriteEntryProperties(ref writer, id == 0 ? null : menu.First(e => e.Id == id));
                }

                writer.WriteArrayEnd(array);
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            case "GetProperty":
            {
                var id = reader.ReadInt32();
                var name = reader.ReadString();
                var (_, menu) = Snapshot();
                var properties = DBusMenuLayout.Properties(id == 0 ? null : menu.FirstOrDefault(e => e.Id == id));
                if (!properties.TryGetValue(name, out var value))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", $"Unknown property {name}");
                    return;
                }

                var writer = context.CreateReplyWriter("v");
                WriteVariant(ref writer, value);
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            case "Event":
            {
                var id = reader.ReadInt32();
                var eventId = reader.ReadString();
                OnMenuEvent(id, eventId);
                ReplyEmpty(context);
                return;
            }

            case "EventGroup":
            {
                var end = reader.ReadArrayStart(DBusType.Struct);
                while (reader.HasNext(end))
                {
                    reader.AlignStruct();
                    var id = reader.ReadInt32();
                    var eventId = reader.ReadString();
                    reader.ReadVariantValue();
                    reader.ReadUInt32();
                    OnMenuEvent(id, eventId);
                }

                var writer = context.CreateReplyWriter("ai");
                writer.WriteArray(Array.Empty<int>());
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            case "AboutToShow":
            {
                var writer = context.CreateReplyWriter("b");
                writer.WriteBool(false);
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            case "AboutToShowGroup":
            {
                var writer = context.CreateReplyWriter("(aiai)");
                writer.WriteStructureStart();
                writer.WriteArray(Array.Empty<int>());
                writer.WriteArray(Array.Empty<int>());
                context.Reply(writer.CreateMessage());
        writer.Dispose();
                return;
            }

            default:
                context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method {member}");
                return;
        }
    }

    private void OnMenuEvent(int id, string eventId)
    {
        if (eventId == "clicked" && id != 0)
        {
            MenuItemClicked?.Invoke(this, id);
        }
    }

    private static void WriteLayout(ref MessageWriter writer, IReadOnlyList<TrayMenuEntry> menu, int parentId, int depth)
    {
        var entry = parentId == 0 ? null : menu.FirstOrDefault(e => e.Id == parentId);
        writer.WriteStructureStart();
        writer.WriteInt32(parentId);
        WriteEntryProperties(ref writer, entry);

        var children = writer.WriteArrayStart(DBusType.Variant);
        if (parentId == 0 && depth != 0)
        {
            foreach (var child in menu)
            {
                writer.WriteSignature("(ia{sv}av)");
                WriteLayout(ref writer, menu, child.Id, depth - 1);
            }
        }

        writer.WriteArrayEnd(children);
    }

    private static void WriteEntryProperties(ref MessageWriter writer, TrayMenuEntry? entry)
    {
        var dictionary = writer.WriteDictionaryStart();
        foreach (var (key, value) in DBusMenuLayout.Properties(entry))
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString(key);
            WriteVariant(ref writer, value);
        }

        writer.WriteDictionaryEnd(dictionary);
    }

    private static void WriteVariant(ref MessageWriter writer, object value)
    {
        switch (value)
        {
            case bool b:
                writer.WriteVariantBool(b);
                break;
            default:
                writer.WriteVariantString(value.ToString() ?? string.Empty);
                break;
        }
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected)
        {
            return;
        }

        var writer = context.CreateReplyWriter(null!);
        context.Reply(writer.CreateMessage());
        writer.Dispose();
    }

    private (uint Revision, IReadOnlyList<TrayMenuEntry> Menu) Snapshot()
    {
        lock (_gate)
        {
            return (_revision, _menu);
        }
    }

    private IReadOnlyList<(int Size, byte[] Argb)> CurrentPixmaps()
    {
        lock (_gate)
        {
            return _pixmaps;
        }
    }

    private (string Name, string ThemePath) CurrentIcon()
    {
        lock (_gate)
        {
            return (_iconName, _iconThemePath);
        }
    }

    private string CurrentToolTip()
    {
        lock (_gate)
        {
            return _toolTip;
        }
    }

    private sealed class Handler : IMethodHandler
    {
        private readonly StatusNotifierTray _owner;

        public Handler(StatusNotifierTray owner, string path)
        {
            _owner = owner;
            Path = path;
        }

        public string Path { get; }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            _owner.Handle(context, Path);
            return default;
        }

        public bool RunMethodHandlerSynchronously(Message message) => true;
    }

    private const string ItemIntrospection = """
        <interface name="org.kde.StatusNotifierItem">
          <property name="Category" type="s" access="read"/>
          <property name="Id" type="s" access="read"/>
          <property name="Title" type="s" access="read"/>
          <property name="Status" type="s" access="read"/>
          <property name="WindowId" type="i" access="read"/>
          <property name="IconThemePath" type="s" access="read"/>
          <property name="Menu" type="o" access="read"/>
          <property name="ItemIsMenu" type="b" access="read"/>
          <property name="IconName" type="s" access="read"/>
          <property name="IconPixmap" type="a(iiay)" access="read"/>
          <property name="OverlayIconName" type="s" access="read"/>
          <property name="OverlayIconPixmap" type="a(iiay)" access="read"/>
          <property name="AttentionIconName" type="s" access="read"/>
          <property name="AttentionIconPixmap" type="a(iiay)" access="read"/>
          <property name="AttentionMovieName" type="s" access="read"/>
          <property name="ToolTip" type="(sa(iiay)ss)" access="read"/>
          <method name="ContextMenu"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="Activate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="SecondaryActivate"><arg name="x" type="i" direction="in"/><arg name="y" type="i" direction="in"/></method>
          <method name="Scroll"><arg name="delta" type="i" direction="in"/><arg name="orientation" type="s" direction="in"/></method>
          <signal name="NewTitle"/>
          <signal name="NewIcon"/>
          <signal name="NewAttentionIcon"/>
          <signal name="NewOverlayIcon"/>
          <signal name="NewToolTip"/>
          <signal name="NewStatus"><arg name="status" type="s"/></signal>
        </interface>
        """;

    private const string MenuIntrospection = """
        <interface name="com.canonical.dbusmenu">
          <property name="Version" type="u" access="read"/>
          <property name="TextDirection" type="s" access="read"/>
          <property name="Status" type="s" access="read"/>
          <property name="IconThemePath" type="as" access="read"/>
          <method name="GetLayout">
            <arg type="i" name="parentId" direction="in"/><arg type="i" name="recursionDepth" direction="in"/>
            <arg type="as" name="propertyNames" direction="in"/>
            <arg type="u" name="revision" direction="out"/><arg type="(ia{sv}av)" name="layout" direction="out"/>
          </method>
          <method name="GetGroupProperties">
            <arg type="ai" name="ids" direction="in"/><arg type="as" name="propertyNames" direction="in"/>
            <arg type="a(ia{sv})" name="properties" direction="out"/>
          </method>
          <method name="GetProperty">
            <arg type="i" name="id" direction="in"/><arg type="s" name="name" direction="in"/>
            <arg type="v" name="value" direction="out"/>
          </method>
          <method name="Event">
            <arg type="i" name="id" direction="in"/><arg type="s" name="eventId" direction="in"/>
            <arg type="v" name="data" direction="in"/><arg type="u" name="timestamp" direction="in"/>
          </method>
          <method name="EventGroup">
            <arg type="a(isvu)" name="events" direction="in"/><arg type="ai" name="idErrors" direction="out"/>
          </method>
          <method name="AboutToShow">
            <arg type="i" name="id" direction="in"/><arg type="b" name="needUpdate" direction="out"/>
          </method>
          <method name="AboutToShowGroup">
            <arg type="ai" name="ids" direction="in"/>
            <arg type="ai" name="updatesNeeded" direction="out"/><arg type="ai" name="idErrors" direction="out"/>
          </method>
          <signal name="ItemsPropertiesUpdated">
            <arg type="a(ia{sv})" name="updatedProps"/><arg type="a(ias)" name="removedProps"/>
          </signal>
          <signal name="LayoutUpdated"><arg type="u" name="revision"/><arg type="i" name="parent"/></signal>
          <signal name="ItemActivationRequested"><arg type="i" name="id"/><arg type="u" name="timestamp"/></signal>
        </interface>
        """;
}

/// <summary>DBusMenu の項目のプロパティ(画面部品に依存しない純粋なロジック)。</summary>
public static class DBusMenuLayout
{
    /// <summary>
    /// 項目のプロパティ。ルート(<paramref name="entry"/> が null)には children-display = submenu を付ける
    /// (Enlightenment などは、これが無いとメニューを開かない)。
    /// </summary>
    public static IReadOnlyDictionary<string, object> Properties(TrayMenuEntry? entry)
    {
        if (entry is null)
        {
            return new Dictionary<string, object> { ["children-display"] = "submenu" };
        }

        if (entry.IsSeparator)
        {
            return new Dictionary<string, object> { ["type"] = "separator", ["visible"] = true };
        }

        return new Dictionary<string, object>
        {
            ["label"] = entry.Label,
            ["enabled"] = entry.Enabled,
            ["visible"] = true,
        };
    }
}

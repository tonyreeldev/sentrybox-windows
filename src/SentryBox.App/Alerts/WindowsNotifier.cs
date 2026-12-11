using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using SentryBox.Core.Monitor;

namespace SentryBox.App.Alerts;

/// <summary>
/// Notificaciones de Windows (toasts) para una app sin instalador de la Tienda: se registra un AppUserModelID en
/// HKCU (nombre e ícono) y el proceso lo adopta. Clic en la notificación: abre el servidor (con la app en marcha).
/// </summary>
public sealed class WindowsNotifier : INotifier
{
    public const string AppId = "TonyReel.SentryBox";

    /// <summary>Clic en una notificación: el servidor al que se refiere.</summary>
    public Action<Guid>? OnOpen { get; set; }

    private readonly bool _ready;

    public WindowsNotifier()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        try
        {
            Register();
            SetCurrentProcessExplicitAppUserModelID(AppId);
            _ready = true;
        }
        catch (Exception) { /* sin notificaciones: los avisos siguen en el menú de la bandeja */ }
    }

    private static void Register()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SentryBox");
        Directory.CreateDirectory(dir);
        var icon = Path.Combine(dir, "SentryBox.png");
        if (!File.Exists(icon))
        {
            using var src = Avalonia.Platform.AssetLoader.Open(new Uri("avares://SentryBox/Assets/SentryBox-256.png"));
            using var dst = File.Create(icon);
            src.CopyTo(dst);
        }
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}");
        key.SetValue("DisplayName", "SentryBox");
        key.SetValue("IconUri", icon);
        key.SetValue("IconBackgroundColor", "FF14161D");
    }

    public bool Permitted
    {
        get
        {
#if WINDOWS
            if (!_ready || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return _ready;
            try { return Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(AppId).Setting == Windows.UI.Notifications.NotificationSetting.Enabled; }
            catch { return true; }
#else
            return false;
#endif
        }
    }

    public void Post(string id, string title, string body, Guid serverId)
    {
#if WINDOWS
        if (!_ready || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        try
        {
            var xml = new Windows.Data.Xml.Dom.XmlDocument();
            xml.LoadXml($"""
                <toast launch="server={serverId}">
                  <visual><binding template="ToastGeneric"><text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(body)}</text></binding></visual>
                </toast>
                """);
            var toast = new Windows.UI.Notifications.ToastNotification(xml);
            toast.Activated += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => OnOpen?.Invoke(serverId));
            Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(AppId).Show(toast);
        }
        catch (Exception) { /* notificaciones desactivadas o no disponibles */ }
#endif
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SetCurrentProcessExplicitAppUserModelID(string appId);
}

/// <summary>«Abrir al iniciar sesión»: entrada en HKCU\…\Run que abre la app en segundo plano (solo la bandeja).</summary>
public static class LoginItem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "SentryBox";
    public const string BackgroundArg = "--background";

    public static bool IsEnabled
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string;
        }
    }

    public static void Set(bool on)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(Name, $"\"{Environment.ProcessPath}\" {BackgroundArg}");
        else key.DeleteValue(Name, throwOnMissingValue: false);
    }
}

using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Rosterithm.Desktop.Services;

/// <summary>
/// Applies the selected theme to native parts of the UI: window title bars and Win32 common dialogs.
/// All calls are best-effort; unsupported Windows builds simply fall back to the system chrome.
/// </summary>
internal static class WindowsThemeInterop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int WhCbt = 5;
    private const int HcbtCreateWnd = 3;
    private const int PreferredAppModeForceDark = 2;
    private const int PreferredAppModeForceLight = 3;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    [DllImport("uxtheme.dll", EntryPoint = "#104")]
    private static extern void RefreshImmersiveColorPolicyState();

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();

    [DllImport("uxtheme.dll", EntryPoint = "#133")]
    private static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetCurrentThreadId();

    public static void ApplyApplicationMode(bool dark)
    {
        try
        {
            SetPreferredAppMode(dark ? PreferredAppModeForceDark : PreferredAppModeForceLight);
            RefreshImmersiveColorPolicyState();
            FlushMenuThemes();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Native dark mode is not available on this Windows version.
        }
    }

    public static void ApplyTitleBar(Window window, bool dark)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            ApplyTitleBar(handle, dark);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Keep the system title bar when DWM attributes are unavailable.
        }
    }

    public static DialogThemeScope BeginDialogTheme(bool dark)
    {
        return new DialogThemeScope(dark);
    }

    private static void ApplyTitleBar(IntPtr handle, bool dark)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var value = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref value, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Keep the system title bar.
        }
    }

    private static void ApplyNativeWindow(IntPtr handle, bool dark)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AllowDarkModeForWindow(handle, dark);
            SetWindowTheme(handle, dark ? "DarkMode_Explorer" : "Explorer", null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Continue with title bar only.
        }

        ApplyTitleBar(handle, dark);
    }

    internal sealed class DialogThemeScope : IDisposable
    {
        private readonly bool _dark;
        private readonly HookProc? _callback;
        private IntPtr _hook;

        public DialogThemeScope(bool dark)
        {
            _dark = dark;
            if (!dark)
            {
                return;
            }

            try
            {
                _callback = HookCallback;
                _hook = SetWindowsHookEx(WhCbt, _callback, IntPtr.Zero, GetCurrentThreadId());
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _hook = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero)
            {
                try
                {
                    UnhookWindowsHookEx(_hook);
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                {
                    // Ignore native cleanup failures.
                }

                _hook = IntPtr.Zero;
            }

            GC.KeepAlive(_callback);
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _dark && wParam == (IntPtr)HcbtCreateWnd)
            {
                ApplyNativeWindow(wParam, true);
            }

            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }
}

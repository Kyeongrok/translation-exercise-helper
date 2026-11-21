using System.Runtime.InteropServices;

namespace TranslationHelper.Main.Input;

/// <summary>
/// 지금 초점이 있는 창의 한/영 상태를 읽고 바꾼다.
/// WebView2 의 입력창은 다른 프로세스(브라우저) 창이라 ImmGetContext 로는 못 건드린다.
/// 대신 그 창의 기본 IME 창에 WM_IME_CONTROL 을 보내면 프로세스가 달라도 바뀐다(Vim 한/영 전환 도구들이 쓰는 방법).
/// </summary>
public static class ImeSwitcher
{
    private const int WM_IME_CONTROL = 0x0283;
    private const int IMC_GETCONVERSIONMODE = 0x0001;
    private const int IMC_SETCONVERSIONMODE = 0x0002;

    /// <summary>한글(네이티브) 입력 비트.</summary>
    public const int NativeBit = 0x0001;

    /// <summary>지금 변환 모드. 알 수 없으면 null.</summary>
    public static int? GetMode()
    {
        var ime = ImeWindow();
        if (ime == IntPtr.Zero)
            return null;
        return SendMessageTimeout(ime, WM_IME_CONTROL, IMC_GETCONVERSIONMODE, IntPtr.Zero, SMTO_ABORTIFHUNG, 200, out var result) == IntPtr.Zero
            ? null
            : (int)result;
    }

    public static void SetMode(int mode)
    {
        var ime = ImeWindow();
        if (ime != IntPtr.Zero)
            SendMessageTimeout(ime, WM_IME_CONTROL, IMC_SETCONVERSIONMODE, (IntPtr)mode, SMTO_ABORTIFHUNG, 200, out _);
    }

    /// <summary>영문으로 바꾼다. 바꾸기 전 모드를 돌려준다(되돌릴 때 쓴다).</summary>
    public static int? SwitchToEnglish()
    {
        var before = GetMode();
        if (before is { } mode && (mode & NativeBit) != 0)
            SetMode(mode & ~NativeBit);
        return before;
    }

    private static IntPtr ImeWindow()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
            return IntPtr.Zero;

        var target = foreground;
        var thread = GetWindowThreadProcessId(foreground, out _);
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero)
            target = info.hwndFocus;

        return ImmGetDefaultIMEWnd(target);
    }

    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO info);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, int msg, int wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}

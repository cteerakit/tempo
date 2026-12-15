using System.Drawing;
using Tempo.App.Interop;
using Tempo.Core.Shell;
using static Tempo.App.Interop.NativeMethods;

namespace Tempo.App.Shell;

/// <summary>Confirms the shell's full-screen reports, which desktop overlays such as docks can trigger.</summary>
internal static class FullscreenDetector
{
    public static bool IsAppFullscreen(RECT monitor)
    {
        var found = false;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var rect))
                return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            var candidate = new WindowCandidate(
                IsVisible: true,
                IsCloaked: IsCloaked(hwnd),
                HasOwner: false,
                ExStyle: (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE),
                Title: "",
                ClassName: GetWindowClass(hwnd),
                IsOwnProcess: pid == Environment.ProcessId);
            found = WindowFilter.IsFullscreenApp(candidate, ToRectangle(rect), IsZoomed(hwnd), ToRectangle(monitor));
            return !found;
        }, 0);
        return found;
    }

    private static Rectangle ToRectangle(RECT r) => Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
}

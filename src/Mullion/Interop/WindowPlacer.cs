using Mullion.Core;

namespace Mullion.Interop;

/// <summary>Moves and resizes windows that belong to other applications.</summary>
internal static class WindowPlacer
{
    /// <summary>
    /// Puts a window in front of all ordinary windows without giving it the keyboard.
    /// </summary>
    public static void BringToFront(nint window)
    {
        const uint Flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;

        bool alwaysOnTop = (Native.GetWindowLongPtr(window, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;
        if (alwaysOnTop)
        {
            Native.SetWindowPos(window, Native.HWND_TOP, 0, 0, 0, 0, Flags);
            return;
        }

        // Simply asking for "top" is often ignored for another program's window.
        // Making it always-on-top for a moment and then ordinary again is not, and
        // leaves it in front of every other ordinary window.
        Native.SetWindowPos(window, Native.HWND_TOPMOST, 0, 0, 0, 0, Flags);
        Native.SetWindowPos(window, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Flags);
    }

    /// <summary>Where a window was, and whether it was maximized, so it can be put back exactly.</summary>
    public readonly record struct Snapshot(bool Maximized, Native.WINDOWPLACEMENT Placement, RectI Outer);

    /// <summary>Notes where a window is now; null when it cannot be read.</summary>
    public static Snapshot? Capture(nint window)
    {
        var placement = new Native.WINDOWPLACEMENT
        {
            Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.WINDOWPLACEMENT>(),
        };

        if (!Native.IsWindow(window)
            || !Native.GetWindowPlacement(window, ref placement)
            || !Native.GetWindowRect(window, out var outer))
        {
            return null;
        }

        return new Snapshot(Native.IsZoomed(window), placement, outer.ToRectI());
    }

    /// <summary>Puts a window back the way <see cref="Capture"/> found it.</summary>
    public static void Restore(nint window, Snapshot snapshot)
    {
        if (!Native.IsWindow(window))
        {
            return;
        }

        if (snapshot.Maximized)
        {
            // Also gives back the size the window returns to when it is no longer
            // maximized, which moving it about has changed.
            var placement = snapshot.Placement;
            placement.ShowCommand = Native.SW_SHOWMAXIMIZED;
            Native.SetWindowPlacement(window, ref placement);
            return;
        }

        const uint Flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        var outer = snapshot.Outer;

        // Twice at most: a window coming back from a monitor with a different
        // scale may resize itself on the way.
        for (int pass = 0; pass < 2; pass++)
        {
            Native.SetWindowPos(window, 0, outer.Left, outer.Top, outer.Width, outer.Height, Flags);
            if (Native.GetWindowRect(window, out var now) && now.ToRectI() == outer)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Moves a window so that its visible bounds match <paramref name="target"/>.
    /// With <paramref name="keepSize"/>, or for a window that cannot be resized,
    /// only the position changes.
    /// </summary>
    public static void Place(nint window, RectI target, bool keepSize)
    {
        if (!Native.IsWindow(window) || target.IsEmpty)
        {
            return;
        }

        // A maximized or minimized window ignores new bounds until it is restored.
        if (Native.IsZoomed(window) || Native.IsIconic(window))
        {
            Native.ShowWindow(window, Native.SW_RESTORE);
        }

        bool resizable = (Native.GetWindowLongPtr(window, Native.GWL_STYLE) & Native.WS_THICKFRAME) != 0;
        bool moveOnly = keepSize || !resizable;

        uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
        if (moveOnly)
        {
            flags |= Native.SWP_NOSIZE;
        }

        // The invisible borders scale with the monitor's DPI, and a window that lands
        // on a monitor with a different scale may resize itself. Repeat until it fits.
        for (int pass = 0; pass < 3; pass++)
        {
            if (!Native.GetWindowRect(window, out var outer))
            {
                return;
            }

            var visible = Native.GetFrameBounds(window) ?? outer.ToRectI();
            int left = visible.Left - outer.Left;
            int top = visible.Top - outer.Top;
            int right = outer.Right - visible.Right;
            int bottom = outer.Bottom - visible.Bottom;

            Native.SetWindowPos(
                window,
                0,
                target.Left - left,
                target.Top - top,
                target.Width + left + right,
                target.Height + top + bottom,
                flags);

            var result = Native.GetFrameBounds(window);
            if (result is not { } now)
            {
                return;
            }

            bool positioned = now.Left == target.Left && now.Top == target.Top;
            bool sized = moveOnly || (now.Width == target.Width && now.Height == target.Height);
            if (positioned && sized)
            {
                return;
            }
        }
    }
}

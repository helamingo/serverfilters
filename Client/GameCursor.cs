using System.Runtime.InteropServices;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// Clears the Windows pointer cursor while the panel draws the game's own cursor sprite on the
/// foreground overlay layer. The next WM_SETCURSOR (or leaving the panel) restores the game cursor.
/// </summary>
sealed class GameCursor
{
    [DllImport("user32.dll")]
    static extern IntPtr SetCursor(IntPtr cursor);

    public void Hide()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            SetCursor(IntPtr.Zero);
        }
        catch
        {
        }
    }

    public void Restore()
    {
    }
}

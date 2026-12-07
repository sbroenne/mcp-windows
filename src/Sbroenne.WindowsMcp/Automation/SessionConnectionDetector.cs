using System.Runtime.InteropServices;
using Sbroenne.WindowsMcp.Native;

namespace Sbroenne.WindowsMcp.Automation;

/// <summary>
/// Detects whether the Windows session the server runs in is disconnected, for example after a
/// Remote Desktop window was closed without signing out. Such a session has no display to capture.
/// </summary>
public class SessionConnectionDetector
{
    /// <summary>WTSDisconnected from WTS_CONNECTSTATE_CLASS.</summary>
    internal const int WtsDisconnected = 4;

    /// <summary>
    /// Returns true when the current session is in the disconnected state.
    /// Returns false when the state cannot be read, so the existing checks keep deciding.
    /// </summary>
    public virtual bool IsSessionDisconnected()
    {
        if (!NativeMethods.WTSQuerySessionInformation(
                NativeMethods.WTS_CURRENT_SERVER_HANDLE,
                NativeMethods.WTS_CURRENT_SESSION,
                NativeMethods.WTSConnectState,
                out var buffer,
                out var bytesReturned))
        {
            return false;
        }

        try
        {
            if (buffer == IntPtr.Zero || bytesReturned < sizeof(int))
            {
                return false;
            }

            return IsDisconnectedState(Marshal.ReadInt32(buffer));
        }
        finally
        {
            NativeMethods.WTSFreeMemory(buffer);
        }
    }

    /// <summary>
    /// Returns true when a WTS_CONNECTSTATE_CLASS value is WTSDisconnected.
    /// </summary>
    internal static bool IsDisconnectedState(int connectState) => connectState == WtsDisconnected;
}

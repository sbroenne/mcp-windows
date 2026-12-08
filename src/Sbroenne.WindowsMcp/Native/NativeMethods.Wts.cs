using System.Runtime.InteropServices;

namespace Sbroenne.WindowsMcp.Native;

/// <summary>
/// P/Invoke declarations for the Windows Terminal Services session API. Used to tell whether the
/// current session is connected to a display.
/// </summary>
internal static partial class NativeMethods
{
    /// <summary>WTS_CURRENT_SERVER_HANDLE: the server the calling process runs on.</summary>
    internal static readonly nint WTS_CURRENT_SERVER_HANDLE = 0;

    /// <summary>WTS_CURRENT_SESSION: the session of the calling process.</summary>
    internal const uint WTS_CURRENT_SESSION = 0xFFFFFFFF;

    /// <summary>WTS_INFO_CLASS value WTSConnectState: the session's WTS_CONNECTSTATE_CLASS.</summary>
    internal const int WTSConnectState = 8;

    /// <summary>Retrieves session information for the specified session on the specified server.</summary>
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSQuerySessionInformation(
        nint hServer,
        uint sessionId,
        int wtsInfoClass,
        out nint ppBuffer,
        out uint pBytesReturned);

    /// <summary>Frees memory allocated by a Terminal Services function.</summary>
    [LibraryImport("wtsapi32.dll")]
    internal static partial void WTSFreeMemory(nint pMemory);
}

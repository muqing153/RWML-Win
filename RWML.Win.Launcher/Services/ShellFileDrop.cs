using System.Runtime.InteropServices;
using System.Text;

namespace Rwml.Win.Launcher.Services;

internal static class ShellFileDrop
{
    internal const int Message = 0x0233; // WM_DROPFILES
    private const uint CopyGlobalData = 0x0049; // Shell transfers the drop handle across processes.
    private const uint ResetFilter = 0;
    private const uint AllowMessage = 1;
    private const int DropTargetNotRegistered = unchecked((int)0x80040100); // DRAGDROP_E_NOTREGISTERED

    internal static bool TryPrepareWindow(nint window)
    {
        // Scope the exceptions to this window and the two messages needed for file drops.
        if (!ChangeWindowMessageFilterEx(window, CopyGlobalData, AllowMessage, 0)) return false;
        if (ChangeWindowMessageFilterEx(window, Message, AllowMessage, 0))
        {
            // HwndSource registers an OLE target even when the WPF window has AllowDrop=false.
            // Explorer tries that target before falling back to WM_DROPFILES.
            var result = RevokeDragDrop(window);
            if (result >= 0 || result == DropTargetNotRegistered) return true;

            ChangeWindowMessageFilterEx(window, Message, ResetFilter, 0);
        }
        ChangeWindowMessageFilterEx(window, CopyGlobalData, ResetFilter, 0);
        return false;
    }

    internal static void Disable(nint window)
    {
        DragAcceptFiles(window, false);
        ChangeWindowMessageFilterEx(window, Message, ResetFilter, 0);
        ChangeWindowMessageFilterEx(window, CopyGlobalData, ResetFilter, 0);
    }

    internal static string[] ReadAndRelease(nint drop, bool readPaths)
    {
        if (drop == 0) return [];
        try
        {
            if (!readPaths) return [];

            var paths = new List<string>();
            var count = DragQueryFile(drop, uint.MaxValue, null, 0);
            for (uint index = 0; index < count; index++)
            {
                var length = DragQueryFile(drop, index, null, 0);
                if (length == 0 || length >= 32767) continue;
                var path = new StringBuilder((int)length + 1);
                if (DragQueryFile(drop, index, path, (uint)path.Capacity) == length)
                    paths.Add(path.ToString());
            }
            return paths.ToArray();
        }
        finally
        {
            DragFinish(drop);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint change);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int RevokeDragDrop(nint window);

    [DllImport("shell32.dll", ExactSpelling = true)]
    internal static extern void DragAcceptFiles(nint window, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(nint drop, uint index, StringBuilder? file, uint length);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void DragFinish(nint drop);
}

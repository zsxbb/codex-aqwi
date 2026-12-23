using System;
using System.Runtime.InteropServices;

namespace CodexClient;

internal static class Win32Interop
{
    public const int GWL_STYLE = -16;
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_THICKFRAME = 0x00040000;
    public const int WS_MINIMIZEBOX = 0x00020000;
    public const int WS_MAXIMIZEBOX = 0x00010000;
    public const int WS_SYSMENU = 0x00080000;
    public const int WS_BORDER = 0x00800000;
    public const int WS_CHILD = 0x40000000;

    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;

    public const uint GW_CHILD = 5;

    public const int SW_SHOW = 5;
    public const uint WM_NULL = 0x0000;
    public const uint WM_ACTIVATE = 0x0006;
    public const uint WM_SETFOCUS = 0x0007;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_CHAR = 0x0102;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const int WA_ACTIVE = 1;
    public const int VK_RETURN = 0x0D;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    public static bool IsWindowResponsive(IntPtr hWnd, uint timeoutMs = 80)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return false;
        return SendMessageTimeout(hWnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, timeoutMs, out _) != IntPtr.Zero;
    }

    public static void FocusChildWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
        // Never attach input queues to a busy/loading Unity thread — prevents WPF "Not Responding"
        if (!IsWindowResponsive(hWnd, 80)) return;

        // Tell Unity it is active (async, never blocks WPF UI)
        PostMessage(hWnd, WM_ACTIVATE, (IntPtr)WA_ACTIVE, IntPtr.Zero);

        uint myThread = GetCurrentThreadId();
        uint targetThread = GetWindowThreadProcessId(hWnd, out _);
        bool attached = false;
        try
        {
            if (targetThread != 0 && targetThread != myThread)
                attached = AttachThreadInput(myThread, targetThread, true);
            SetFocus(hWnd);
            PostMessage(hWnd, WM_SETFOCUS, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            if (attached)
                AttachThreadInput(myThread, targetThread, false);
        }
    }

    public static void FocusPopupWindow(IntPtr popupHwnd, IntPtr gameHwnd)
    {
        if (popupHwnd == IntPtr.Zero || !IsWindow(popupHwnd)) return;

        uint myThread = GetCurrentThreadId();
        uint gameThread = (gameHwnd != IntPtr.Zero && IsWindow(gameHwnd))
            ? GetWindowThreadProcessId(gameHwnd, out _)
            : 0;
        bool attached = false;
        try
        {
            if (gameThread != 0 && gameThread != myThread)
                attached = AttachThreadInput(myThread, gameThread, true);
            // Do NOT call SetForegroundWindow(popupHwnd) — it deactivates MainWindow and closes StaysOpen=False Popups!
            SetFocus(popupHwnd);
        }
        finally
        {
            if (attached)
                AttachThreadInput(myThread, gameThread, false);
        }
    }

    [DllImport("user32.dll")]
    public static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private const uint MAPVK_VK_TO_VSC = 0;

    public static void RestoreGameFocus(IntPtr mainWindowHwnd, IntPtr gameHwnd)
    {
        if (gameHwnd == IntPtr.Zero || !IsWindow(gameHwnd)) return;
        if (!IsWindowResponsive(gameHwnd, 80)) return;
        // Do NOT call SetForegroundWindow(mainWindowHwnd) here — it re-fires MainWindow.Activated in an infinite flicker loop.
        FocusChildWindow(gameHwnd);
    }

    public static void ForwardKeyToWindow(IntPtr hWnd, int vkCode, bool isKeyUp)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
        uint scanCode = MapVirtualKey((uint)vkCode, MAPVK_VK_TO_VSC);
        uint lParam = 1u | (scanCode << 16);
        if (isKeyUp)
        {
            lParam |= 0xC0000000u; // previous state=1, transition state=1
            PostMessage(hWnd, WM_KEYUP, (IntPtr)vkCode, (IntPtr)unchecked((int)lParam));
        }
        else
        {
            PostMessage(hWnd, WM_KEYDOWN, (IntPtr)vkCode, (IntPtr)unchecked((int)lParam));
            if (vkCode == VK_RETURN)
                PostMessage(hWnd, WM_CHAR, (IntPtr)VK_RETURN, (IntPtr)unchecked((int)lParam));
        }
    }

    // Job Object ensures AQW Infinity closes automatically whenever CodexClient exits (even on crash/kill).
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    public static IntPtr CreateKillOnCloseJob()
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

        int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return job;
    }

    public static bool AssignToJob(IntPtr job, IntPtr processHandle)
    {
        if (job == IntPtr.Zero || processHandle == IntPtr.Zero) return false;
        return AssignProcessToJobObject(job, processHandle);
    }

    public static void CloseJob(IntPtr job)
    {
        if (job != IntPtr.Zero) CloseHandle(job);
    }
}

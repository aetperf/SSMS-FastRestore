using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace FastRestore.UI.Smoke;

/// <summary>
/// The items of a Win32 tree view of another process (the Object Explorer of SSMS, a WinForms TreeView that UI
/// Automation does not expose): text and screen rectangle, read with TVM_ messages through memory allocated in that
/// process. Read only: expanding and clicking go through real mouse input, as a user would.
/// </summary>
internal sealed class RemoteTreeView : IDisposable
{
    private const int TvmGetNextItem = 0x110A, TvmGetItemRect = 0x1104, TvmGetItemW = 0x113E, TvmEnsureVisible = 0x1114;
    private const int TvgnRoot = 0, TvgnNext = 1, TvgnChild = 4;
    private const int TvifText = 0x1, TvifState = 0x8, TvisExpanded = 0x20;

    private readonly IntPtr _tree;
    private readonly IntPtr _process;
    private readonly IntPtr _buffer;
    private const int BufferSize = 4096;

    public RemoteTreeView(IntPtr tree)
    {
        _tree = tree;
        GetWindowThreadProcessId(tree, out uint pid);
        _process = OpenProcess(0x0008 | 0x0010 | 0x0020 | 0x0400, false, pid); // VM operation, read, write, query
        if (_process == IntPtr.Zero) throw new InvalidOperationException("The process of the tree cannot be opened.");
        _buffer = VirtualAllocEx(_process, IntPtr.Zero, (UIntPtr)BufferSize, 0x3000, 0x04);
        if (_buffer == IntPtr.Zero) throw new InvalidOperationException("No memory in the process of the tree.");
    }

    public IntPtr Root => Send(TvmGetNextItem, (IntPtr)TvgnRoot, IntPtr.Zero);

    public IEnumerable<IntPtr> Children(IntPtr item)
    {
        for (IntPtr child = Send(TvmGetNextItem, (IntPtr)TvgnChild, item); child != IntPtr.Zero; child = Send(TvmGetNextItem, (IntPtr)TvgnNext, child))
            yield return child;
    }

    /// <summary>The roots, then siblings: the top level.</summary>
    public IEnumerable<IntPtr> Roots()
    {
        for (IntPtr item = Root; item != IntPtr.Zero; item = Send(TvmGetNextItem, (IntPtr)TvgnNext, item)) yield return item;
    }

    public string Text(IntPtr item)
    {
        // TVITEMW (64-bit): mask, hItem, state, stateMask, pszText, cchTextMax, ... ; the text after it in the buffer.
        int size = 56;
        IntPtr text = _buffer + 256;
        var tv = new byte[size];
        BitConverter.GetBytes(TvifText | TvifState).CopyTo(tv, 0);
        BitConverter.GetBytes(item.ToInt64()).CopyTo(tv, 8);
        BitConverter.GetBytes(0xFF).CopyTo(tv, 20);
        BitConverter.GetBytes(text.ToInt64()).CopyTo(tv, 24);
        BitConverter.GetBytes(1024).CopyTo(tv, 32);
        Write(_buffer, tv);
        Send(TvmGetItemW, IntPtr.Zero, _buffer);
        byte[] chars = Read(text, 2048);
        string value = Encoding.Unicode.GetString(chars);
        int end = value.IndexOf('\0');
        return end >= 0 ? value.Substring(0, end) : value;
    }

    public bool IsExpanded(IntPtr item)
    {
        Text(item);
        return (BitConverter.ToInt32(Read(_buffer, 56), 16) & TvisExpanded) != 0;
    }

    /// <summary>The rectangle of the item's text, in screen pixels; empty when it is scrolled out of view.</summary>
    public RECT TextRect(IntPtr item)
    {
        var rect = new byte[16];
        BitConverter.GetBytes(item.ToInt64()).CopyTo(rect, 0);
        Write(_buffer, rect);
        if (Send(TvmGetItemRect, (IntPtr)1, _buffer) == IntPtr.Zero) return default;
        byte[] r = Read(_buffer, 16);
        var point = new POINT { X = BitConverter.ToInt32(r, 0), Y = BitConverter.ToInt32(r, 4) };
        var corner = new POINT { X = BitConverter.ToInt32(r, 8), Y = BitConverter.ToInt32(r, 12) };
        ClientToScreen(_tree, ref point);
        ClientToScreen(_tree, ref corner);
        return new RECT { Left = point.X, Top = point.Y, Right = corner.X, Bottom = corner.Y };
    }

    public void EnsureVisible(IntPtr item) => Send(TvmEnsureVisible, IntPtr.Zero, item);

    /// <summary>Scrolls the tree so that the item is the first one in view.</summary>
    public void ScrollToTop(IntPtr item) => Send(0x110B, (IntPtr)5, item); // TVM_SELECTITEM, TVGN_FIRSTVISIBLE

    /// <summary>Folds an item (a take before left it unfolded); its children stay loaded.</summary>
    public void Collapse(IntPtr item) => Send(0x1102, (IntPtr)1, item); // TVM_EXPAND, TVE_COLLAPSE

    public IntPtr Find(IntPtr parent, Func<string, bool> match)
    {
        foreach (IntPtr child in parent == IntPtr.Zero ? Roots() : Children(parent))
        {
            if (match(Text(child))) return child;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        VirtualFreeEx(_process, _buffer, UIntPtr.Zero, 0x8000);
        CloseHandle(_process);
    }

    private IntPtr Send(int message, IntPtr w, IntPtr l) => SendMessage(_tree, message, w, l);

    private void Write(IntPtr address, byte[] data)
    {
        if (!WriteProcessMemory(_process, address, data, (UIntPtr)data.Length, out _)) throw new InvalidOperationException("Cannot write in the process of the tree.");
    }

    private byte[] Read(IntPtr address, int count)
    {
        var data = new byte[count];
        if (!ReadProcessMemory(_process, address, data, (UIntPtr)count, out _)) throw new InvalidOperationException("Cannot read the process of the tree.");
        return data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public bool IsEmpty => Right <= Left || Bottom <= Top;
        public int CenterX => (Left + Right) / 2;
        public int CenterY => (Top + Bottom) / 2;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, int type, int protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, int type);
    [DllImport("kernel32.dll")] private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] data, UIntPtr size, out UIntPtr written);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] data, UIntPtr size, out UIntPtr read);
}

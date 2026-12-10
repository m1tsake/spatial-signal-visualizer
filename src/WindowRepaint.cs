using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal static class WindowRepaint
    {
        private const int PositionChanging = 0x0046;
        private const int PositionChanged = 0x0047;
        private const uint NoSize = 0x0001;
        private const uint NoMove = 0x0002;
        private const uint NoCopyBits = 0x0100;
        private const uint InvalidateArea = 0x0001;
        private const uint EraseBackground = 0x0004;
        private const uint IncludeChildren = 0x0080;
        private const uint UpdateNow = 0x0100;

        public static void RefreshTree(Form window)
        {
            if (!window.IsHandleCreated || !window.Visible || window.Disposing ||
                window.WindowState == FormWindowState.Minimized)
                return;

            // Include native child windows and repaint the areas uncovered by the old layout.
            if (!RedrawWindow(window.Handle, IntPtr.Zero, IntPtr.Zero,
                InvalidateArea | EraseBackground | IncludeChildren | UpdateNow))
                window.Refresh();
        }

        public static unsafe bool GeometryChanged(ref Message message)
        {
            if ((message.Msg != PositionChanging && message.Msg != PositionChanged) || message.LParam == IntPtr.Zero)
                return false;

            var position = (WindowPosition*)message.LParam.ToPointer();
            if ((position->Flags & (NoSize | NoMove)) == (NoSize | NoMove))
                return false;

            if (message.Msg == PositionChanged)
                return true;

            // The layout is painted from scratch at the new bounds. Copying the old client
            // pixels can carry a child control's image into a now uncovered part of its parent.
            position->Flags |= NoCopyBits;
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPosition
        {
            public IntPtr Window, InsertAfter;
            public int X, Y, Width, Height;
            public uint Flags;
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RedrawWindow(IntPtr window, IntPtr rectangle, IntPtr region, uint flags);
    }
}

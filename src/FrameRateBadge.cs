using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class FrameRateBadge : BufferedCanvas
    {
        public const int BadgeWidth = 164;
        public const int BadgeHeight = 24;

        private const int NonClientHitTest = 0x0084;
        private const int HitTestTransparent = -1;

        private readonly Color fill;
        private readonly Color border;
        private string timing = "0 FPS";

        public FrameRateBadge(bool dark)
        {
            Size = new Size(BadgeWidth, BadgeHeight);
            BackColor = dark ? Theme.Scene : Theme.Plot;
            ForeColor = dark ? Theme.SceneText : Theme.Muted;
            fill = dark ? Theme.Scene : Theme.Card;
            border = dark ? Theme.SceneGrid : Theme.Line;
            SetStyle(ControlStyles.Selectable, false);
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = "绘制帧率，" + timing;
        }

        public void ShowTiming(double frameRate, double frameMilliseconds)
        {
            string text = frameRate.ToString("0.#", CultureInfo.InvariantCulture) + " FPS";
            if (!double.IsNaN(frameMilliseconds))
                text += " · " + frameMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms";
            if (text == timing)
                return;

            timing = text;
            AccessibleName = "绘制帧率，" + timing;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.Prepare(e.Graphics);
            Theme.Box(e.Graphics, ClientRectangle, 4, fill, border);
            Theme.Label(e.Graphics, timing, Theme.Tick, ForeColor,
                new Rectangle(8, 0, Width - 16, Height));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NonClientHitTest)
            {
                m.Result = (IntPtr)HitTestTransparent;
                return;
            }
            base.WndProc(ref m);
        }
    }
}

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

        private const int NoticeHeight = 24;
        private const int NoticeGap = 4;
        private const string PulseNotice = "短脉冲留显已启用";
        private const int NonClientHitTest = 0x0084;
        private const int HitTestTransparent = -1;

        private readonly Color fill;
        private readonly Color border;
        private readonly Color noticeFill;
        private readonly Color noticeBorder;
        private readonly Color noticeInk;
        private string timing = "0 FPS";
        private bool pulseEnabled;

        public FrameRateBadge(bool dark)
        {
            Size = new Size(BadgeWidth, BadgeHeight);
            BackColor = dark ? Theme.Scene : Theme.Plot;
            ForeColor = dark ? Theme.SceneText : Theme.Muted;
            fill = dark ? Theme.Scene : Theme.Card;
            border = dark ? Theme.SceneGrid : Theme.Line;
            noticeFill = dark ? Theme.Hex(0x4B351D) : Theme.Hex(0xFFF0D1);
            noticeBorder = dark ? Theme.Hex(0xA7793A) : Theme.Hex(0xC99644);
            noticeInk = dark ? Theme.Hex(0xFAD995) : Theme.Hex(0x704415);
            SetStyle(ControlStyles.Selectable, false);
            AccessibleRole = AccessibleRole.StaticText;
            UpdateAccessibleName();
        }

        public int DisplayHeight
        {
            get { return BadgeHeight + (pulseEnabled ? NoticeHeight + NoticeGap : 0); }
        }

        public bool SetPulseMode(bool enabled)
        {
            if (pulseEnabled == enabled)
                return false;
            pulseEnabled = enabled;
            UpdateAccessibleName();
            Invalidate();
            return true;
        }

        public void ShowTiming(double frameRate, double frameMilliseconds)
        {
            string text = frameRate.ToString("0.#", CultureInfo.InvariantCulture) + " FPS";
            if (!double.IsNaN(frameMilliseconds))
                text += " · " + frameMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms";
            if (text == timing)
                return;

            timing = text;
            UpdateAccessibleName();
            Invalidate();
        }

        private void UpdateAccessibleName()
        {
            AccessibleName = "绘制帧率，" + timing + (pulseEnabled ? "，" + PulseNotice : "");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            Theme.Prepare(graphics);
            var timingBounds = new Rectangle(0, Height - BadgeHeight, Width, BadgeHeight);
            Theme.Box(graphics, timingBounds, 4, fill, border);
            Theme.Label(graphics, timing, Theme.Tick, ForeColor,
                new Rectangle(8, timingBounds.Top, Width - 16, BadgeHeight));

            if (pulseEnabled && Height >= DisplayHeight)
            {
                var noticeBounds = new Rectangle(0, timingBounds.Top - NoticeGap - NoticeHeight, Width, NoticeHeight);
                Theme.Box(graphics, noticeBounds, 4, noticeFill, noticeBorder);
                using (var mark = new SolidBrush(noticeInk))
                    graphics.FillEllipse(mark, 8, noticeBounds.Top + (NoticeHeight - 6) / 2, 6, 6);
                Theme.Label(graphics, PulseNotice, Theme.Caption, noticeInk,
                    new Rectangle(20, noticeBounds.Top, Width - 28, NoticeHeight));
            }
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

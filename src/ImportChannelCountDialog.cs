using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class ImportChannelCountDialog : Form
    {
        private readonly TextBox channelCount = new TextBox();
        private readonly ActionButton import = new ActionButton("导入", Glyph.None, true);
        private readonly int detectedChannels;
        private string preview;

        public int? ChannelCount { get; private set; }

        public ImportChannelCountDialog(int detectedChannels)
        {
            this.detectedChannels = detectedChannels;
            Text = "导入无表头电压数据";
            ClientSize = new Size(390, 166);
            Font = Theme.Control;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            DoubleBuffered = true;

            channelCount.SetBounds(159, 50, 112, channelCount.PreferredHeight);
            channelCount.AccessibleName = "通道数，留空自动识别";
            channelCount.MaxLength = 10;
            channelCount.TabIndex = 0;
            channelCount.TextChanged += (sender, args) => UpdatePreview();

            var cancel = new ActionButton("取消", Glyph.None)
            {
                Bounds = new Rectangle(215, 113, 70, 32),
                DialogResult = DialogResult.Cancel,
                TabIndex = 1
            };
            import.SetBounds(293, 113, 77, 32);
            import.TabIndex = 2;
            import.Click += (sender, args) => DialogResult = DialogResult.OK;
            AcceptButton = import;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { channelCount, cancel, import });
            UpdatePreview();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            Theme.Prepare(graphics);
            Theme.Label(graphics, "第 1 列为时间，识别到 " + detectedChannels + " 路电压。",
                Theme.Control, Theme.Text, new Rectangle(20, 13, 350, 28));
            Theme.Label(graphics, "通道数（留空自动）", Theme.Control, Theme.Text, new Rectangle(20, 47, 133, 27));
            Theme.Label(graphics, preview, Theme.Caption, import.Enabled ? Theme.Muted : Theme.AccentDark,
                new Rectangle(20, 78, 350, 24));
        }

        private void UpdatePreview()
        {
            string text = channelCount.Text.Trim();
            bool automatic = text.Length == 0;
            int count = detectedChannels;
            int maximum = Math.Min(detectedChannels, Recording.MaximumAutomaticChannels);
            import.Enabled = (automatic || int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count)) &&
                count >= 1 && count <= maximum;
            if (import.Enabled)
            {
                ChannelCount = automatic ? (int?)null : count;
                int columns;
                int rows;
                Recording.AutomaticGridSize(count, out columns, out rows);
                preview = (automatic ? "自动导入全部 " : "导入前 ") + count + " 路，排列为 " + rows + " 行 × " + columns + " 列。";
            }
            else
            {
                preview = "请输入 1 到 " + maximum + " 之间的整数。";
            }
            channelCount.BackColor = import.Enabled ? Theme.Card : Theme.Selected;
            Invalidate();
        }
    }
}

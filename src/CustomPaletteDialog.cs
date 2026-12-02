using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class CustomPaletteDialog : Form
    {
        private static readonly string[] StopNames = { "低值", "中值", "高值" };
        private static readonly string[] StopLabels = { "低值 · 0%", "中值 · 50%", "高值 · 100%" };
        private readonly Color[] colors;
        private readonly Button[] swatches = new Button[3];
        private readonly TextBox[] hexFields = new TextBox[3];
        private readonly ActionButton apply = new ActionButton("应用", Glyph.None, true);
        private ColorPreset preview;

        public ColorPreset Preset { get; private set; }

        public CustomPaletteDialog(Color low, Color middle, Color high)
        {
            colors = new[] { low, middle, high };
            Text = "自定义配色";
            Font = Theme.Control;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            ClientSize = new Size(480, 231);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            DoubleBuffered = true;

            SuspendLayout();
            for (int index = 0; index < colors.Length; index++)
            {
                int stop = index;
                int left = 20 + index * 150;
                var swatch = new Button
                {
                    Bounds = new Rectangle(left, 108, 39, 28),
                    AccessibleName = "选择" + StopNames[index] + "颜色",
                    Cursor = Cursors.Hand,
                    FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false,
                    TabIndex = index * 2
                };
                swatch.FlatAppearance.BorderColor = Theme.ControlLine;
                swatch.Click += (sender, args) => PickColor(stop);
                swatches[index] = swatch;

                var field = new TextBox
                {
                    Font = Theme.NumberSmall,
                    Text = FormatHex(colors[index]),
                    CharacterCasing = CharacterCasing.Upper,
                    MaxLength = 9,
                    AccessibleName = StopNames[index] + "颜色的十六进制值",
                    TextAlign = HorizontalAlignment.Center,
                    TabIndex = index * 2 + 1
                };
                field.SetBounds(left + 45, 108 + (28 - field.PreferredHeight) / 2, 95, field.PreferredHeight);
                field.TextChanged += (sender, args) => UpdatePreview();
                hexFields[index] = field;
                Controls.Add(swatch);
                Controls.Add(field);
            }

            var cancel = new ActionButton("取消", Glyph.None)
            {
                Bounds = new Rectangle(286, 185, 76, 32),
                DialogResult = DialogResult.Cancel,
                TabIndex = 6
            };
            apply.Bounds = new Rectangle(370, 185, 90, 32);
            apply.TabIndex = 7;
            apply.Click += (sender, args) =>
            {
                Preset = preview;
                DialogResult = DialogResult.OK;
            };
            AcceptButton = apply;
            CancelButton = cancel;
            Controls.Add(cancel);
            Controls.Add(apply);
            UpdatePreview();
            ResumeLayout(false);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            hexFields[0].Focus();
            hexFields[0].SelectAll();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            Theme.Prepare(graphics);
            var previewFrame = new Rectangle(20, 20, 440, 53);
            Theme.Box(graphics, previewFrame, 4, Theme.Card, Theme.Line);
            if (preview != null)
                preview.DrawGradient(graphics, Rectangle.Inflate(previewFrame, -5, -5));

            for (int index = 0; index < StopLabels.Length; index++)
            {
                Theme.Label(graphics, StopLabels[index], Theme.Caption, Theme.Text,
                    new Rectangle(20 + index * 150, 80, 140, 22));
            }

            Theme.Label(graphics, apply.Enabled ? "点击色块选色，或输入 #RRGGBB。"
                    : "请输入六位十六进制颜色，例如 #6E4027。",
                Theme.Caption, apply.Enabled ? Theme.Muted : Theme.AccentDark,
                new Rectangle(20, 145, 440, 22));
            using (var line = new Pen(Theme.Line))
                graphics.DrawLine(line, 20, 174, 460, 174);
        }

        private void PickColor(int index)
        {
            using (var picker = new ColorDialog { Color = colors[index], FullOpen = true })
            {
                if (picker.ShowDialog(this) == DialogResult.OK)
                    hexFields[index].Text = FormatHex(picker.Color);
            }
        }

        private void UpdatePreview()
        {
            bool valid = true;
            for (int index = 0; index < colors.Length; index++)
            {
                TextBox field = hexFields[index];
                Color color;
                if (TryParseHex(field.Text, out color))
                {
                    colors[index] = color;
                    swatches[index].BackColor = color;
                    swatches[index].FlatAppearance.MouseOverBackColor = color;
                    swatches[index].FlatAppearance.MouseDownBackColor = color;
                    field.BackColor = Theme.Card;
                }
                else
                {
                    field.BackColor = Theme.Selected;
                    valid = false;
                }
            }
            if (valid)
                preview = ColorPreset.CreateCustom(colors[0], colors[1], colors[2]);
            apply.Enabled = valid;
            Invalidate();
        }

        private static string FormatHex(Color color)
        {
            int rgb = color.ToArgb() & 0xFFFFFF;
            return "#" + rgb.ToString("X6", CultureInfo.InvariantCulture);
        }

        private static bool TryParseHex(string value, out Color color)
        {
            string hex = value.Trim();
            if (hex.StartsWith("#", StringComparison.Ordinal))
                hex = hex.Substring(1);
            int rgb;
            if (hex.Length == 6 && int.TryParse(hex, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out rgb))
            {
                color = Theme.Hex(rgb);
                return true;
            }
            color = Color.Empty;
            return false;
        }
    }
}

using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class VoltageRangeDialog : Form
    {
        private readonly TextBox lowerField;
        private readonly TextBox upperField;
        private readonly ActionButton apply = new ActionButton("应用", Glyph.None, true);
        private double lowerDraft;
        private double upperDraft;
        private string feedback;

        public double Lower { get; private set; }
        public double Upper { get; private set; }

        public VoltageRangeDialog(double lower, double upper)
        {
            Text = "信号上下界";
            ClientSize = new Size(404, 163);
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
            Lower = lower;
            Upper = upper;

            lowerField = MakeField(20, 0, "电压下界，单位伏", lower);
            upperField = MakeField(209, 1, "电压上界，单位伏", upper);
            lowerField.TextChanged += (sender, args) => ValidateRange();
            upperField.TextChanged += (sender, args) => ValidateRange();

            var cancel = new ActionButton("取消", Glyph.None)
            {
                Bounds = new Rectangle(210, 114, 76, 32),
                DialogResult = DialogResult.Cancel,
                TabIndex = 2
            };
            apply.Bounds = new Rectangle(294, 114, 90, 32);
            apply.TabIndex = 3;
            apply.Click += (sender, args) =>
            {
                Lower = lowerDraft;
                Upper = upperDraft;
                DialogResult = DialogResult.OK;
            };
            AcceptButton = apply;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { lowerField, upperField, cancel, apply });
            ValidateRange();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            lowerField.Focus();
            lowerField.SelectAll();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            Theme.Prepare(graphics);
            Theme.Label(graphics, "下界（V）", Theme.Caption, Theme.Text, new Rectangle(20, 13, 175, 23));
            Theme.Label(graphics, "上界（V）", Theme.Caption, Theme.Text, new Rectangle(209, 13, 175, 23));
            Theme.Label(graphics, feedback, Theme.Caption, apply.Enabled ? Theme.Muted : Theme.AccentDark,
                new Rectangle(20, 70, 364, 23));
            using (var line = new Pen(Theme.Line))
                graphics.DrawLine(line, 20, 102, 384, 102);
        }

        private static TextBox MakeField(int left, int index, string name, double value)
        {
            var field = new TextBox
            {
                Text = value.ToString("R", CultureInfo.InvariantCulture),
                Font = Theme.NumberSmall,
                AccessibleName = name,
                TabIndex = index
            };
            field.SetBounds(left, 40, 175, field.PreferredHeight);
            return field;
        }

        private void ValidateRange()
        {
            bool validLower = TryReadVoltage(lowerField.Text, out lowerDraft);
            bool validUpper = TryReadVoltage(upperField.Text, out upperDraft);
            bool ordered = validLower && validUpper && lowerDraft < upperDraft;
            apply.Enabled = ordered;
            lowerField.BackColor = validLower ? Theme.Card : Theme.Selected;
            upperField.BackColor = validUpper ? Theme.Card : Theme.Selected;

            if (!validLower || !validUpper)
                feedback = "请输入有效的有限电压值。";
            else if (!ordered)
                feedback = "下界应小于上界。";
            else
                feedback = "应用到热力图和三维图的量程。";
            Invalidate();
        }

        private static bool TryReadVoltage(string text, out double voltage)
        {
            bool parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out voltage) ||
                double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out voltage);
            return parsed && !double.IsNaN(voltage) && !double.IsInfinity(voltage);
        }
    }
}

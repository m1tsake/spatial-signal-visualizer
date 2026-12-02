using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class SettingsDialog : Form
    {
        private const int RowTop = 200;
        private const int RowHeight = 30;
        private const int ShortcutTabStart = 8;
        private const int RefreshCenter = 27;
        private const int PlaybackOptionsTop = 42;
        private const string CaptureHelp = "点击当前按键，再按下新热键或组合键。";
        private const string SmoothPlaybackHelp = "在相邻采样点之间插值。";
        private const string PulseHoldHelp = "二维和三维图保留尖峰约 0.3 秒。";

        private static readonly int[] RefreshPresets = { 1, 5, 10, 15, 20, 24, 30, 45, 60, 75, 90, 120, 144, 165, 240 };
        private static readonly ShortcutAction[] Actions = (ShortcutAction[])Enum.GetValues(typeof(ShortcutAction));
        private static readonly Dictionary<ShortcutAction, string> ActionNames = new Dictionary<ShortcutAction, string>
        {
            { ShortcutAction.PlayPause, "播放 / 暂停" },
            { ShortcutAction.SeekBack, "后退 0.1 秒" },
            { ShortcutAction.SeekForward, "前进 0.1 秒" },
            { ShortcutAction.SeekBackLarge, "后退 1 秒" },
            { ShortcutAction.SeekForwardLarge, "前进 1 秒" },
            { ShortcutAction.SeekStart, "跳到起点" },
            { ShortcutAction.SeekEnd, "跳到终点" },
            { ShortcutAction.ResetCamera, "复位视角" },
            { ShortcutAction.ToggleExpanded, "进入 / 退出全屏" },
            { ShortcutAction.PickRange, "框选信号上下界" },
            { ShortcutAction.OpenFile, "打开 TXT" }
        };

        private readonly ComboBox refreshField = new ComboBox();
        private readonly Dictionary<ShortcutAction, Keys> shortcuts = new Dictionary<ShortcutAction, Keys>();
        private readonly ActionButton[] shortcutFields = new ActionButton[Actions.Length];
        private readonly ActionButton[] clearButtons = new ActionButton[Actions.Length];
        private readonly ActionButton apply = new ActionButton("应用", Glyph.None, true);

        private int captureRow = -1;
        private int refreshDraft;
        private bool validRefresh;
        private bool shortcutError;
        private string shortcutHint;
        private readonly KeysConverter keysConverter = new KeysConverter();

        public VisualizationSettings Settings { get; private set; }

        public SettingsDialog(VisualizationSettings initial)
        {
            Settings = initial;
            Text = "设置";
            Font = Theme.Control;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            ClientSize = new Size(568, RowTop + Actions.Length * RowHeight + 75);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            DoubleBuffered = true;

            SuspendLayout();
            refreshField.DropDownStyle = ComboBoxStyle.DropDown;
            refreshField.BackColor = Theme.Card;
            refreshField.ForeColor = Theme.Text;
            refreshField.Font = Theme.NumberSmall;
            refreshField.AccessibleName = "刷新率上限，单位 FPS";
            refreshField.MaxDropDownItems = 9;
            refreshField.SetBounds(132, RefreshCenter - refreshField.PreferredHeight / 2, 116, refreshField.PreferredHeight);
            refreshField.TabIndex = 0;
            foreach (int preset in RefreshPresets)
                refreshField.Items.Add(preset.ToString(CultureInfo.InvariantCulture));
            refreshField.Text = initial.RefreshLimit.ToString(CultureInfo.InvariantCulture);
            refreshField.TextChanged += (sender, args) => RefreshDraft();
            Controls.Add(refreshField);

            var smoothPlayback = new CheckBox { Text = "回放时平滑过渡", Checked = initial.SmoothPlayback,
                AccessibleDescription = SmoothPlaybackHelp, AutoSize = true,
                Location = new Point(132, PlaybackOptionsTop), TabIndex = 1 };
            var pulseHold = new CheckBox { Text = "短脉冲留显", Checked = initial.PulseHold,
                AccessibleDescription = PulseHoldHelp, AutoSize = true,
                Location = new Point(326, PlaybackOptionsTop), TabIndex = 2 };
            var grid = new CheckBox { Text = "显示网格", Checked = initial.ShowGrid, AutoSize = true,
                Location = new Point(110, 99), TabIndex = 3 };
            var vertices = new CheckBox { Text = "显示顶点", Checked = initial.ShowVertices, AutoSize = true,
                Location = new Point(212, 99), TabIndex = 4 };
            var missingLabel = new Label { Text = "无数据顶点", AutoSize = true, Location = new Point(318, 101) };
            var missing = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                AccessibleName = "无数据通道的顶点", Bounds = new Rectangle(409, 95, 139, 30), TabIndex = 5 };
            missing.Items.AddRange(new object[] { "隐藏", "特殊颜色标识" });
            missing.SelectedIndex = initial.MarkMissingVertices ? 1 : 0;
            missing.Enabled = missingLabel.Enabled = vertices.Checked;
            vertices.CheckedChanged += (sender, args) => missing.Enabled = missingLabel.Enabled = vertices.Checked;
            var contours = new CheckBox { Text = "显示等高线（量程十等分）", Checked = initial.ShowContours,
                AutoSize = true, Location = new Point(110, 127), TabIndex = 6 };
            Controls.AddRange(new Control[] { smoothPlayback, pulseHold, grid, vertices, missingLabel, missing, contours });

            var restoreShortcuts = new ActionButton("恢复默认热键", Glyph.None)
            {
                Bounds = new Rectangle(428, 146, 120, 28),
                TabIndex = 7
            };
            restoreShortcuts.Click += (sender, args) => ResetShortcuts();
            Controls.Add(restoreShortcuts);

            for (int index = 0; index < Actions.Length; index++)
                AddShortcutRow(index, initial.ShortcutFor(Actions[index]));

            int bottom = RowTop + Actions.Length * RowHeight;
            var cancel = new ActionButton("取消", Glyph.None)
            {
                Bounds = new Rectangle(373, bottom + 28, 76, 32),
                DialogResult = DialogResult.Cancel,
                TabIndex = ShortcutTabStart + Actions.Length * 2
            };
            apply.Bounds = new Rectangle(457, bottom + 28, 91, 32);
            apply.TabIndex = cancel.TabIndex + 1;
            apply.Click += (sender, args) =>
            {
                Settings = new VisualizationSettings(refreshDraft, shortcuts, grid.Checked, vertices.Checked,
                    missing.SelectedIndex == 1, contours.Checked, smoothPlayback.Checked, pulseHold.Checked);
                DialogResult = DialogResult.OK;
            };
            AcceptButton = apply;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { cancel, apply });
            RefreshDraft();
            ResumeLayout(false);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            refreshField.Focus();
            refreshField.SelectAll();
        }

        private void AddShortcutRow(int index, Keys initial)
        {
            ShortcutAction action = Actions[index];
            shortcuts.Add(action, initial);

            int y = RowTop + index * RowHeight + 3;
            var field = new ActionButton("", Glyph.None)
            {
                Bounds = new Rectangle(250, y, 198, 24),
                TabIndex = index * 2 + ShortcutTabStart
            };
            field.Click += (sender, args) =>
            {
                captureRow = index;
                field.Focus();
                RefreshDraft();
            };
            field.LostFocus += (sender, args) =>
            {
                if (captureRow == index)
                    EndCapture();
            };
            shortcutFields[index] = field;

            var clear = new ActionButton("清除", Glyph.None)
            {
                Bounds = new Rectangle(457, y, 80, 24),
                AccessibleName = "清除" + ActionNames[action] + "的热键",
                TabIndex = field.TabIndex + 1
            };
            clear.Click += (sender, args) =>
            {
                shortcuts[action] = Keys.None;
                EndCapture();
            };
            clearButtons[index] = clear;
            Controls.AddRange(new Control[] { field, clear });
        }

        private void ResetShortcuts()
        {
            foreach (ShortcutAction action in Actions)
                shortcuts[action] = VisualizationSettings.Default.ShortcutFor(action);
            EndCapture();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (captureRow < 0)
                return base.ProcessCmdKey(ref msg, keyData);

            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Escape)
            {
                EndCapture();
                return true;
            }
            if (key == Keys.Tab || (key == Keys.F4 && (keyData & Keys.Alt) != Keys.None))
            {
                EndCapture();
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (VisualizationSettings.IsModifierKey(keyData))
                return true;
            if (!VisualizationSettings.IsValidShortcut(keyData))
            {
                shortcutHint = "该按键由系统保留，请换一个组合。";
                shortcutError = true;
                Invalidate();
                return true;
            }

            shortcuts[Actions[captureRow]] = keyData;
            EndCapture();
            return true;
        }

        private void EndCapture()
        {
            captureRow = -1;
            RefreshDraft();
        }

        private void RefreshDraft()
        {
            validRefresh = int.TryParse(refreshField.Text, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out refreshDraft) && refreshDraft > 0;
            refreshField.BackColor = validRefresh ? Theme.Card : Theme.Selected;

            var occupied = new Dictionary<Keys, ShortcutAction>();
            var conflicts = new HashSet<ShortcutAction>();
            string conflictHint = null;
            foreach (ShortcutAction action in Actions)
            {
                Keys key = shortcuts[action];
                if (key == Keys.None)
                    continue;

                ShortcutAction other;
                if (occupied.TryGetValue(key, out other))
                {
                    conflicts.Add(action);
                    conflicts.Add(other);
                    if (conflictHint == null)
                        conflictHint = "「" + ActionNames[other] + "」与「" + ActionNames[action] + "」使用了相同的热键。";
                }
                else
                    occupied.Add(key, action);
            }

            shortcutError = conflictHint != null;
            shortcutHint = conflictHint ?? (captureRow >= 0 ? "按下新热键，或按 Esc 取消录入。" : CaptureHelp);
            apply.Enabled = validRefresh && !shortcutError && captureRow < 0;

            for (int index = 0; index < Actions.Length; index++)
            {
                ShortcutAction action = Actions[index];
                Keys key = shortcuts[action];
                string description = DescribeShortcut(key);
                bool capturing = index == captureRow;
                shortcutFields[index].Text = capturing ? "按下新热键…" : description;
                shortcutFields[index].Selected = capturing || conflicts.Contains(action);
                shortcutFields[index].AccessibleName = "修改" + ActionNames[action] + "的热键，当前" + description;
                clearButtons[index].Enabled = key != Keys.None;
            }
            Invalidate();
        }

        private string DescribeShortcut(Keys shortcut)
        {
            if (shortcut == Keys.None)
                return "未设置";

            string modifiers = "";
            if ((shortcut & Keys.Control) != Keys.None)
                modifiers += "Ctrl+";
            if ((shortcut & Keys.Alt) != Keys.None)
                modifiers += "Alt+";
            if ((shortcut & Keys.Shift) != Keys.None)
                modifiers += "Shift+";

            Keys key = shortcut & Keys.KeyCode;
            switch (key)
            {
                case Keys.Space: return modifiers + "空格";
                case Keys.Left: return modifiers + "←";
                case Keys.Right: return modifiers + "→";
                case Keys.Up: return modifiers + "↑";
                case Keys.Down: return modifiers + "↓";
                case Keys.Back: return modifiers + "Backspace";
                case Keys.PageUp: return modifiers + "Page Up";
                case Keys.PageDown: return modifiers + "Page Down";
                case Keys.Return: return modifiers + "Enter";
                default: return modifiers + keysConverter.ConvertToInvariantString(key);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            Theme.Prepare(graphics);
            Theme.Label(graphics, "刷新率上限", Theme.Heading, Theme.Text, new Rectangle(20, RefreshCenter - 18, 108, 36));
            Theme.Label(graphics, "FPS", Theme.Caption, Theme.Muted, new Rectangle(256, RefreshCenter - 18, 28, 36));
            Theme.Label(graphics, validRefresh ? "可选择预设，也可直接输入正整数。" : "请输入 1 至 2147483647 的整数。",
                Theme.Caption, validRefresh ? Theme.Muted : Theme.AccentDark, new Rectangle(290, RefreshCenter - 18, 258, 36));
            Theme.Label(graphics, SmoothPlaybackHelp, Theme.Caption, Theme.Muted, new Rectangle(146, 65, 180, 17));
            Theme.Label(graphics, PulseHoldHelp, Theme.Caption, Theme.Muted, new Rectangle(340, 65, 208, 17));
            Theme.Label(graphics, "三维显示", Theme.Heading, Theme.Text, new Rectangle(20, 88, 86, 38));
            Theme.Label(graphics, "热键", Theme.Heading, Theme.Text, new Rectangle(20, 143, 144, 34));
            Theme.Label(graphics, shortcutHint, Theme.Caption, shortcutError ? Theme.AccentDark : Theme.Muted,
                new Rectangle(20, 176, 528, 18));
            Theme.Box(graphics, new Rectangle(20, RowTop, 528, Actions.Length * RowHeight + 1), 3, Theme.Card, Theme.Line);

            using (var line = new Pen(Theme.Line))
            {
                graphics.DrawLine(line, 20, 84, 548, 84);
                graphics.DrawLine(line, 20, RowTop + Actions.Length * RowHeight + 16, 548, RowTop + Actions.Length * RowHeight + 16);
                for (int index = 0; index < Actions.Length; index++)
                {
                    int y = RowTop + index * RowHeight;
                    if (index > 0)
                        graphics.DrawLine(line, 21, y, 546, y);
                    Theme.Label(graphics, ActionNames[Actions[index]], Theme.Control, Theme.Text,
                        new Rectangle(32, y, 206, RowHeight));
                }
            }
        }
    }
}

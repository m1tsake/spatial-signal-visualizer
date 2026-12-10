using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal enum ShortcutAction
    {
        PlayPause,
        SeekBack,
        SeekForward,
        SeekBackLarge,
        SeekForwardLarge,
        SeekStart,
        SeekEnd,
        ResetCamera,
        ToggleExpanded,
        PickRange,
        OpenFile
    }

    internal sealed class VisualizationSettings
    {
        public const int DefaultPlaybackQualityThreshold = 400;
        public const int MaximumPlaybackQualityThreshold = Recording.MaximumGridSize * Recording.MaximumGridSize;

        private const Keys Modifiers = Keys.Control | Keys.Shift | Keys.Alt;
        private const Keys KeyboardBits = Keys.KeyCode | Modifiers;

        private static readonly Dictionary<ShortcutAction, Keys> DefaultShortcuts = new Dictionary<ShortcutAction, Keys>
        {
            { ShortcutAction.PlayPause, Keys.Space },
            { ShortcutAction.SeekBack, Keys.Left },
            { ShortcutAction.SeekForward, Keys.Right },
            { ShortcutAction.SeekBackLarge, Keys.Shift | Keys.Left },
            { ShortcutAction.SeekForwardLarge, Keys.Shift | Keys.Right },
            { ShortcutAction.SeekStart, Keys.Home },
            { ShortcutAction.SeekEnd, Keys.End },
            { ShortcutAction.ResetCamera, Keys.R },
            { ShortcutAction.ToggleExpanded, Keys.F11 },
            { ShortcutAction.PickRange, Keys.Control | Keys.L },
            { ShortcutAction.OpenFile, Keys.Control | Keys.O }
        };

        private static readonly VisualizationSettings Defaults = new VisualizationSettings(30, null);
        private readonly Dictionary<ShortcutAction, Keys> shortcutsByAction = new Dictionary<ShortcutAction, Keys>();
        private readonly Dictionary<Keys, ShortcutAction> actionsByShortcut = new Dictionary<Keys, ShortcutAction>();

        public VisualizationSettings(int refreshLimit, IDictionary<ShortcutAction, Keys> shortcuts,
            bool showGrid = true, bool showVertices = true, bool markMissingVertices = true, bool showContours = false,
            bool smoothPlayback = false, bool pulseHold = false, bool reducePlaybackQuality = true,
            int playbackQualityThreshold = DefaultPlaybackQualityThreshold, bool gpuEnabled = false, string gpuAdapterId = "",
            bool separatePalettes = false, bool skipEmptyChannels = false)
        {
            if (refreshLimit < 1)
                throw new ArgumentOutOfRangeException("refreshLimit");
            if (playbackQualityThreshold < 1 || playbackQualityThreshold > MaximumPlaybackQualityThreshold)
                throw new ArgumentOutOfRangeException("playbackQualityThreshold");
            if (gpuAdapterId != null && (gpuAdapterId.IndexOf('\r') >= 0 || gpuAdapterId.IndexOf('\n') >= 0))
                throw new ArgumentException("The GPU adapter ID must fit on one line.", "gpuAdapterId");

            RefreshLimit = refreshLimit;
            ShowGrid = showGrid;
            ShowVertices = showVertices;
            MarkMissingVertices = markMissingVertices;
            ShowContours = showContours;
            SmoothPlayback = smoothPlayback;
            PulseHold = pulseHold;
            ReducePlaybackQuality = reducePlaybackQuality;
            PlaybackQualityThreshold = playbackQualityThreshold;
            GpuEnabled = gpuEnabled;
            GpuAdapterId = gpuAdapterId ?? string.Empty;
            SeparatePalettes = separatePalettes;
            SkipEmptyChannels = skipEmptyChannels;

            foreach (var entry in DefaultShortcuts)
            {
                Keys shortcut;
                if (shortcuts == null || !shortcuts.TryGetValue(entry.Key, out shortcut))
                    shortcut = entry.Value;
                if (!IsValidShortcut(shortcut))
                    throw new ArgumentException("Invalid shortcut for " + entry.Key, "shortcuts");

                if (shortcut != Keys.None)
                {
                    if (actionsByShortcut.ContainsKey(shortcut))
                        throw new ArgumentException("Shortcut assigned to multiple actions: " + shortcut, "shortcuts");
                    actionsByShortcut.Add(shortcut, entry.Key);
                }
                shortcutsByAction.Add(entry.Key, shortcut);
            }
        }

        public static VisualizationSettings Default { get { return Defaults; } }
        public int RefreshLimit { get; private set; }
        public bool ShowGrid { get; private set; }
        public bool ShowVertices { get; private set; }
        public bool MarkMissingVertices { get; private set; }
        public bool ShowContours { get; private set; }
        public bool SmoothPlayback { get; private set; }
        public bool PulseHold { get; private set; }
        public bool ReducePlaybackQuality { get; private set; }
        public int PlaybackQualityThreshold { get; private set; }
        public bool GpuEnabled { get; private set; }
        public string GpuAdapterId { get; private set; }
        public bool SeparatePalettes { get; private set; }
        public bool SkipEmptyChannels { get; private set; }

        public Keys ShortcutFor(ShortcutAction action)
        {
            Keys shortcut;
            return shortcutsByAction.TryGetValue(action, out shortcut) ? shortcut : Keys.None;
        }

        public bool TryGetAction(Keys shortcut, out ShortcutAction action)
        {
            return actionsByShortcut.TryGetValue(shortcut & KeyboardBits, out action);
        }

        public static bool IsValidShortcut(Keys shortcut)
        {
            if (shortcut == Keys.None)
                return true;

            Keys key = shortcut & Keys.KeyCode;
            if ((shortcut & ~KeyboardBits) != Keys.None || IsModifierKey(key) ||
                key < Keys.Back || key > Keys.OemClear || !Enum.IsDefined(typeof(Keys), key))
                return false;
            if ((shortcut & Keys.Alt) != Keys.None && (key == Keys.F4 || key == Keys.Space))
                return false;
            if (key == Keys.Delete && (shortcut & (Keys.Control | Keys.Alt)) == (Keys.Control | Keys.Alt))
                return false;

            return key != Keys.Escape && key != Keys.Tab && key != Keys.ProcessKey && key != Keys.Packet;
        }

        internal static bool IsModifierKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.None:
                case Keys.ShiftKey:
                case Keys.ControlKey:
                case Keys.Menu:
                case Keys.LShiftKey:
                case Keys.RShiftKey:
                case Keys.LControlKey:
                case Keys.RControlKey:
                case Keys.LMenu:
                case Keys.RMenu:
                case Keys.LWin:
                case Keys.RWin:
                    return true;
                default:
                    return false;
            }
        }
    }
}

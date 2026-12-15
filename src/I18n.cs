using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Hd2Qd.HD2Music
{
    /// <summary>Language selection shared by the manager tab and the login window.
    /// Mode is persisted in ncm_language.txt; "follow" uses the manager's own language.</summary>
    static class I18n
    {
        public const string Follow = "follow";
        public const string Chinese = "zh-CN";
        public const string English = "en";

        static readonly string SettingFile = Path.Combine(Util.Root, "ncm_language.txt");

        static string _hostLang = "";
        static string _mode = LoadMode();

        public static string Mode
        {
            get { return _mode; }
            set
            {
                string next = string.IsNullOrEmpty(value) ? Follow : value;
                if (next == _mode) return;
                _mode = next;
                try
                {
                    Util.AtomicWrite(SettingFile, _mode);
                }
                catch
                {
                }
            }
        }

        public static void SetHostLang(string lang)
        {
            _hostLang = lang ?? "";
        }

        public static string CurrentLang
        {
            get
            {
                if (Mode != Follow) return Mode;
                return string.IsNullOrEmpty(_hostLang) ? English : _hostLang;
            }
        }

        static string LoadMode()
        {
            try
            {
                string text = (Util.ReadText(SettingFile) ?? "").Trim();
                return text == Chinese || text == English ? text : Follow;
            }
            catch
            {
                return Follow;
            }
        }

        /// <summary>Translate a known literal; leave song names and other dynamic text alone.</summary>
        public static string Text(string text)
        {
            return string.IsNullOrEmpty(text) ? text : Words.Get(CurrentLang, text);
        }

        public static void Apply(FrameworkElement root)
        {
            if (root == null)
            {
                return;
            }
            // A UserControl before its first layout has logical children but no visual ones.
            // Walking only VisualTreeHelper misses the nav rail and title bar at construction,
            // and the first tick does not walk again once it thinks the language is applied.
            Walk(root, false, new HashSet<DependencyObject>());
        }

        /// <summary>The Latin UI font renders CJK small, so text containing CJK gets a readable
        /// floor at the moment its size is chosen. Applying it here instead of inside Walk keeps
        /// an element's size final: a translation pass or a page switch must never rewrite it.</summary>
        const double CjkMinimumFontSize = 12.0;

        internal static bool HasCjk(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text)
                if (c >= 0x4E00 && c <= 0x9FFF) return true;
            return false;
        }

        /// <summary>The size a text element should be created with: the design size, raised to
        /// the CJK floor when the text contains CJK. Callers pass either a raw key or the text
        /// painted in the current language, so consult the Chinese dictionary as well: the size
        /// must not depend on which language happened to be active at construction. Decided
        /// once, never per tick.</summary>
        internal static double Size(string text, double size)
        {
            if (size >= CjkMinimumFontSize) return size;
            if (HasCjk(text)) return CjkMinimumFontSize;
            return !string.IsNullOrEmpty(text) && HasCjk(Words.Get(Chinese, text))
                ? CjkMinimumFontSize : size;
        }

        // In-place translation destroys the key: "创建房间" becomes "Create room", which no
        // dictionary maps back. Remember each element's raw text per channel so a second
        // language pass translates from the original, not from the previous translation.
        sealed class RawEntry
        {
            internal string Raw;
            internal string Shown;
        }

        sealed class RawChannel
        {
            internal readonly Dictionary<string, RawEntry> Entries = new Dictionary<string, RawEntry>(StringComparer.Ordinal);
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, RawChannel> RawTexts =
            new System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, RawChannel>();

        static string Translate(DependencyObject owner, string channel, string current)
        {
            RawChannel memory = RawTexts.GetValue(owner, delegate { return new RawChannel(); });
            RawEntry entry;
            if (!memory.Entries.TryGetValue(channel, out entry)
                || !string.Equals(entry.Shown, current, StringComparison.Ordinal))
            {
                // the visible text changed outside the dictionary pass: that is the new raw
                entry = new RawEntry { Raw = current };
                memory.Entries[channel] = entry;
            }
            string next = Text(entry.Raw);
            entry.Shown = next;
            return next;
        }

        static void Walk(DependencyObject node, bool inheritedRaw, HashSet<DependencyObject> visited)
        {
            if (node == null || !visited.Add(node))
            {
                return;
            }
            // Song titles, playlist names, chat lines and room names are data, not UI keys.
            // A title that happens to read "播放" must survive an English pass. The CJK size
            // floor is applied where each element is created (I18n.Size), never here: mutating
            // FontSize on a walk made the sheet and the pages oscillate between 10 and 12.
            bool raw = inheritedRaw
                || (node is FrameworkElement marked && string.Equals(marked.Tag as string, "raw", StringComparison.Ordinal));
            if (node is TextBlock block)
            {
                if (!raw)
                {
                    string next = Translate(block, "text", block.Text);
                    if (!string.Equals(next, block.Text, StringComparison.Ordinal))
                    {
                        block.Text = next;
                    }
                }
                if (!raw && block.ToolTip is string tip)
                {
                    string nextTip = Translate(block, "tip", tip);
                    if (!string.Equals(nextTip, tip, StringComparison.Ordinal))
                    {
                        block.ToolTip = nextTip;
                    }
                }
            }
            else if (node is Button button && button.Content is string buttonText)
            {
                // the transport's label is owned by UpdatePlayButton; a second pass here
                // could translate "暂停"/"播放" again and fight the click handler
                if (!raw && !string.Equals(button.Tag as string, "transport", StringComparison.Ordinal))
                {
                    string next = Translate(button, "content", buttonText);
                    if (!string.Equals(next, buttonText, StringComparison.Ordinal))
                    {
                        button.Content = next;
                    }
                }
                if (!raw && button.ToolTip is string tip)
                {
                    string nextTip = Translate(button, "tip", tip);
                    if (!string.Equals(nextTip, tip, StringComparison.Ordinal))
                    {
                        button.ToolTip = nextTip;
                    }
                }
            }
            else if (node is CheckBox check && check.Content is string checkText)
            {
                if (!raw)
                {
                    string next = Translate(check, "content", checkText);
                    if (!string.Equals(next, checkText, StringComparison.Ordinal))
                    {
                        check.Content = next;
                    }
                }
                if (!raw && check.ToolTip is string tip)
                {
                    string nextTip = Translate(check, "tip", tip);
                    if (!string.Equals(nextTip, tip, StringComparison.Ordinal))
                    {
                        check.ToolTip = nextTip;
                    }
                }
            }
            else if (node is TabItem tab && tab.Header is string tabText)
            {
                if (!raw)
                {
                    string next = Translate(tab, "header", tabText);
                    if (!string.Equals(next, tabText, StringComparison.Ordinal))
                    {
                        tab.Header = next;
                    }
                }
                if (!raw && tab.ToolTip is string tip)
                {
                    string nextTip = Translate(tab, "tip", tip);
                    if (!string.Equals(nextTip, tip, StringComparison.Ordinal))
                    {
                        tab.ToolTip = nextTip;
                    }
                }
            }
            else if (node is ComboBoxItem item && item.Content is string itemText)
            {
                if (!raw)
                {
                    string next = Translate(item, "content", itemText);
                    if (!string.Equals(next, itemText, StringComparison.Ordinal))
                    {
                        item.Content = next;
                    }
                }
                if (!raw && item.ToolTip is string tip)
                {
                    string nextTip = Translate(item, "tip", tip);
                    if (!string.Equals(nextTip, tip, StringComparison.Ordinal))
                    {
                        item.ToolTip = nextTip;
                    }
                }
            }
            else if (node is TextBox box && !raw)
            {
                if (box.ToolTip is string tip)
                {
                    string nextTip = Translate(box, "tip", tip);
                    if (!string.Equals(nextTip, tip, StringComparison.Ordinal))
                    {
                        box.ToolTip = nextTip;
                    }
                }
                if (box.Tag is string tag)
                {
                    string nextTag = Translate(box, "tag", tag);
                    if (!string.Equals(nextTag, tag, StringComparison.Ordinal))
                    {
                        box.Tag = nextTag;
                    }
                }
            }
            if (node is Visual)
            {
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++)
                {
                    Walk(VisualTreeHelper.GetChild(node, i), raw, visited);
                }
            }
            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject logical)
                {
                    Walk(logical, raw, visited);
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
            if (root != null)
            {
                Walk(root, false);
            }
        }

        /// <summary>The Latin UI font renders CJK small. Give translated text a readable floor;
        /// the operation is idempotent so a 300 ms refresh cannot keep growing the font.</summary>
        const double CjkMinimumFontSize = 12.0;

        static bool HasCjk(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text)
                if (c >= 0x4E00 && c <= 0x9FFF) return true;
            return false;
        }

        static void Readable(FrameworkElement element, string text)
        {
            if (element == null || !HasCjk(text)) return;
            PropertyInfo size = element.GetType().GetProperty("FontSize");
            if (size == null || size.PropertyType != typeof(double)) return;
            double current = (double)size.GetValue(element, null);
            if (current > 0.0 && current < CjkMinimumFontSize)
                size.SetValue(element, CjkMinimumFontSize, null);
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

        static void Walk(DependencyObject node, bool inheritedRaw)
        {
            // Song titles, playlist names, chat lines and room names are data, not UI keys.
            // A title that happens to read "播放" must survive an English pass. Raw data still
            // gets the CJK size floor, or a mixed-script device name renders smaller than the
            // Chinese labels around it.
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
                Readable(block, block.Text);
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
                    Readable(button, next);
                }
                else
                {
                    Readable(button, buttonText);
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
                Readable(check, checkText);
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
                Readable(tab, tabText);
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
                Readable(item, itemText);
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
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                Walk(VisualTreeHelper.GetChild(node, i), raw);
            }
        }
    }
}

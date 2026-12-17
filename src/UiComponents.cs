using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hd2Qd.HD2Music
{
    /// <summary>The reusable pieces of the PC workbench. Every visible string is a parameter:
    /// callers pass a bilingual key and I18n.Apply translates the tree, so this file adds no
    /// hardcoded visible text. Colours, brushes and fonts come only from Theme / Ui.xaml, and
    /// Yellow stays the one accent. No page is migrated here; later tasks consume these parts.</summary>
    internal static class UiComponents
    {
        // # 44 / TRACK * / LENGTH 88 / EDIT 144 — one geometry for the header and the rows.
        // 144 is a measured minimum: four 22px actions + three 8px gaps + the 16px edge inset.
        const double NumberWidth = 44.0;
        const double LengthWidth = 88.0;
        const double EditWidth = 144.0;
        const double LabelColumnWidth = 92.0;
        const double BarHeight = 28.0;
        const double BarGap = 8.0;
        const double RowInset = 12.0;     // Row style in Ui.xaml has Padding 12,7
        const double EdgeInset = 16.0;    // the right-aligned last column does not touch the edge

        /// <summary>One action factory for the five button shapes the pages used to hand-roll.
        /// All variants share the caller's height (28 by default) and baseline; the variant only
        /// changes weight and colour, so a row of mixed actions still reads as one line.</summary>
        internal static Button ActionButton(string text, Action action, string variant = "Ghost", double height = 28.0)
        {
            var button = new Button
            {
                Content = text,
                Style = Theme.S("Ghost"),
                Height = height,
                MinHeight = height,
                Padding = new Thickness(14.0, 0.0, 14.0, 0.0),
                FontSize = 11.0,
                Margin = new Thickness(0.0, 0.0, BarGap, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            switch (variant)
            {
                case "Primary":
                    button.Style = Theme.S("Primary");
                    button.Padding = new Thickness(20.0, 0.0, 20.0, 0.0);
                    break;
                case "Tiny":
                    button.Width = 22.0;
                    button.MinWidth = 22.0;
                    button.Padding = new Thickness(0.0);
                    break;
                case "RoomBar":
                    button.Padding = new Thickness(12.0, 0.0, 12.0, 0.0);
                    button.Foreground = Theme.Yellow;
                    button.BorderBrush = Theme.Yellow;
                    break;
                case "Link":
                    button.Background = Brushes.Transparent;
                    button.BorderBrush = Brushes.Transparent;
                    button.Foreground = Theme.Muted;
                    button.Padding = new Thickness(0.0);
                    button.FontSize = 10.0;
                    break;
            }
            if (action != null)
                button.Click += delegate
                {
                    try { action(); }
                    catch { }
                };
            return button;
        }

        /// <summary>The face runs the default action; hovering folds out the alternate instead of
        /// spending a second button on the row. Moving down into the pop-up cancels the close, and
        /// the timer gives the pointer 220ms to cross the gap between face and menu.</summary>
        internal static FrameworkElement SplitActionButton(string label, Action primary, string alternate,
            Action alternateAction, double height = 28.0)
        {
            var group = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0.0, 0.0, BarGap, 0.0)
            };
            Button face = ActionButton(label, primary, "Ghost", height);
            // The row already owns the 8px gap on this composite; a second margin on the face
            // doubled the space to the next button and pulled the visible face off the right edge.
            face.Margin = new Thickness(0.0);
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock
            {
                Text = "▾",
                FontSize = 9.0,
                Margin = new Thickness(6.0, 1.0, 0.0, 0.0),
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            });
            face.Content = content;
            group.Children.Add(face);

            Button other = ActionButton(alternate, alternateAction, "Ghost", height);
            other.MinWidth = 128.0;
            other.Margin = new Thickness(0.0);
            Border menu = Theme.Card(other, 6.0);
            // StaysOpen=false re-evaluates mouse focus the moment the popup opens, which raises a
            // spurious MouseLeave on the face and starts the close timer before the pointer can
            // reach the menu. The face/menu hover pair below owns closing instead.
            var popup = new Popup
            {
                PlacementTarget = face,
                Placement = PlacementMode.Bottom,
                VerticalOffset = 4.0,
                StaysOpen = true,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                Child = menu
            };
            // I18n.Apply walks only VisualTreeHelper children, which never cross into
            // Popup.Child, so this menu is outside the main tree's translation pass. Restore the
            // raw bilingual key first (the paste keys have no reverse mapping), then translate
            // the menu each time it opens so English mode never shows the Chinese alternate.
            popup.Opened += delegate
            {
                other.Content = alternate;
                I18n.Apply(menu);
            };
            var closer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220.0) };
            closer.Tick += delegate
            {
                if (!face.IsMouseOver && !menu.IsMouseOver)
                {
                    popup.IsOpen = false;
                    closer.Stop();
                }
            };
            face.MouseEnter += delegate { closer.Stop(); popup.IsOpen = true; };
            face.MouseLeave += delegate { closer.Start(); };
            menu.MouseEnter += delegate { closer.Stop(); };
            menu.MouseLeave += delegate { closer.Start(); };
            face.Click += delegate { popup.IsOpen = false; };
            other.Click += delegate { popup.IsOpen = false; };
            return group;
        }

        /// <summary>Input, buttons and any split action on one 28px line, 8px apart, centred.</summary>
        internal static FrameworkElement InputActionRow(TextBox input, params Button[] actions)
        {
            // Button[] is covariant with FrameworkElement[], so the shared builder keeps the
            // original "one column per passed action" behaviour (including null placeholders).
            return BuildInputRow(input, actions ?? new FrameworkElement[0]);
        }

        /// <summary>The same line when the first action is a composite split button instead of a
        /// plain Button; the split still owns its hover popup and 220ms click-friendly close.</summary>
        internal static FrameworkElement InputActionRow(TextBox input, FrameworkElement first, params Button[] rest)
        {
            var actions = new FrameworkElement[(rest?.Length ?? 0) + 1];
            actions[0] = first;
            for (int i = 0; rest != null && i < rest.Length; i++) actions[i + 1] = rest[i];
            return BuildInputRow(input, actions);
        }

        static FrameworkElement BuildInputRow(TextBox input, FrameworkElement[] actions)
        {
            var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            if (input != null)
            {
                input.Height = BarHeight;
                input.MinHeight = BarHeight;
                input.VerticalAlignment = VerticalAlignment.Center;
                input.VerticalContentAlignment = VerticalAlignment.Center;
                input.Margin = new Thickness(0.0, 0.0, BarGap, 0.0);
                row.Children.Add(input);
            }
            for (int i = 0; i < actions.Length; i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                FrameworkElement action = actions[i];
                if (action == null) continue;
                action.Height = BarHeight;
                action.MinHeight = BarHeight;
                action.VerticalAlignment = VerticalAlignment.Center;
                action.Margin = i == actions.Length - 1
                    ? new Thickness(0.0)
                    : new Thickness(0.0, 0.0, BarGap, 0.0);
                Grid.SetColumn(action, i + 1);
                row.Children.Add(action);
            }
            return row;
        }

        /// <summary>Makes a plain Border/Grid a keyboard-reachable action: Tab stop, the Blue
        /// focus ring, a mouse click, and Enter or Space. Used by the rail, cards, folder list
        /// and login tabs, which are Borders rather than Buttons.</summary>
        internal static void MakeClickable(FrameworkElement host, Action action)
        {
            if (host == null || action == null) return;
            host.Focusable = true;
            KeyboardNavigation.SetIsTabStop(host, true);
            host.FocusVisualStyle = Theme.S("FocusRing");
            host.MouseLeftButtonUp += delegate
            {
                try { action(); } catch { }
            };
            host.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter || e.Key == Key.Space)
                {
                    try { action(); } catch { }
                    e.Handled = true;
                }
            };
        }

        /// <summary>A card is header, list and footer; the page-level head never owns a list's
        /// refresh or paging actions.</summary>
        internal static Border CardWithHeaderListFooter(FrameworkElement header, FrameworkElement list, FrameworkElement footer)
        {
            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (header != null)
            {
                Grid.SetRow(header, 0);
                body.Children.Add(header);
            }
            if (list != null)
            {
                Grid.SetRow(list, 1);
                body.Children.Add(list);
            }
            if (footer != null)
            {
                Grid.SetRow(footer, 2);
                body.Children.Add(footer);
            }
            return Theme.Card(body, 14.0);
        }

        /// <summary>The header is inset by RowInset on both sides — exactly like the Row style —
        /// and copies the row's column widths, so every label sits above the value it names.</summary>
        internal static Grid TableHeader(string a, string b, string c, string d = null)
        {
            var row = new Grid
            {
                Height = 30.0,
                // The header is not a ListBoxItem, so it cannot inherit the Row style's
                // Padding 12,7. Apply the same 12px inset here on BOTH sides; insetting only
                // the first cell would leave LENGTH/EDIT 12px right of the row values.
                Margin = new Thickness(RowInset, 0.0, RowInset, 0.0)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NumberWidth) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LengthWidth) });

            var index = HeaderCell(a, 0);
            index.TextAlignment = TextAlignment.Right;
            index.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
            row.Children.Add(index);
            row.Children.Add(HeaderCell(b, 1));
            TextBlock length = HeaderCell(c, 2);
            length.TextAlignment = TextAlignment.Right;
            row.Children.Add(length);

            int columns = 3;
            if (d != null)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(EditWidth) });
                TextBlock edit = HeaderCell(d, 3);
                edit.TextAlignment = TextAlignment.Right;
                edit.Margin = new Thickness(0.0, 0.0, EdgeInset, 0.0);
                row.Children.Add(edit);
                columns = 4;
            }
            var line = new Border
            {
                Height = 1.0,
                Background = Theme.Grid,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            Grid.SetColumnSpan(line, columns);
            row.Children.Add(line);
            return row;
        }

        static TextBlock HeaderCell(string text, int column)
        {
            var cell = new TextBlock
            {
                // keep the raw key on the element: translating at construction with I18n.Text
                // made the visible translation the recorded "raw", so a later switch could
                // never find the key again. Painting the element once runs the dictionary on
                // the literal and remembers the key.
                // The size comes from the text that will actually be painted: "CHANNELS" is
                // 8.5px in English, but Chinese "频道" needs the 12px CJK floor.
                // The raw literal stays on the element so a later switch can translate it.
                Text = text,
                FontFamily = Theme.Font("Mono"),
                FontSize = I18n.Size(I18n.Text(text), 8.5),
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            I18n.Apply(cell);
            Grid.SetColumn(cell, column);
            return cell;
        }

        /// <summary>Gives a track row the same four columns as TableHeader. The row's own 12px
        /// inset comes from the Row style, so no margin is added here.</summary>
        internal static void ApplyTrackColumns(Grid row, bool withEdit)
        {
            if (row == null) return;
            row.ColumnDefinitions.Clear();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NumberWidth) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LengthWidth) });
            if (withEdit)
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(EditWidth) });
        }

        /// <summary>The 6x6 Yellow square and Mono 9 SemiBold that marks every section.</summary>
        internal static StackPanel SectionLabel(string text)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(new Border
            {
                Width = 6.0,
                Height = 6.0,
                Background = Theme.Yellow,
                Margin = new Thickness(0.0, 0.0, BarGap, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var label = new TextBlock
            {
                Text = text,
                FontFamily = Theme.Font("Mono"),
                // as in HeaderCell: size the text the reader sees, not the English key
                FontSize = I18n.Size(I18n.Text(text), 9.0),
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            // translate now, but keep the literal as the element's raw key for later switches
            I18n.Apply(label);
            line.Children.Add(label);
            return line;
        }

        /// <summary>A fixed 92px label beside a Mono value, for system and settings cards.</summary>
        internal static Grid LabelValueRow(string label, string value)
        {
            var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelColumnWidth) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            var caption = new TextBlock
            {
                Text = label,
                FontSize = 11.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            row.Children.Add(caption);
            TextBlock content = MonoText(value);
            content.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            return row;
        }

        /// <summary>A single-select folder row: a Yellow mark and left rule when active, the name
        /// trimmed, and the full path kept on the tooltip.</summary>
        internal static FrameworkElement FolderListItem(string name, string fullPath, bool selected, Action action)
        {
            var line = new Grid { VerticalAlignment = VerticalAlignment.Center };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            var mark = new Border
            {
                Width = 10.0,
                Height = 10.0,
                Margin = new Thickness(0.0, 0.0, 10.0, 0.0),
                CornerRadius = new CornerRadius(5.0),
                BorderThickness = new Thickness(1.0),
                BorderBrush = selected ? Theme.Yellow : Theme.Muted,
                Background = selected ? Theme.Yellow : Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center
            };
            line.Children.Add(mark);
            var title = new TextBlock
            {
                Text = name,
                FontSize = 12.0,
                Foreground = selected ? Theme.Yellow : Theme.Ink,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = fullPath
            };
            Grid.SetColumn(title, 1);
            line.Children.Add(title);

            var item = new Border
            {
                Height = 34.0,
                MinHeight = 34.0,
                Background = selected ? Theme.Ground700 : Brushes.Transparent,
                BorderBrush = selected ? Theme.Yellow : Brushes.Transparent,
                BorderThickness = new Thickness(3.0, 0.0, 0.0, 0.0),
                Padding = new Thickness(10.0, 0.0, BarGap, 0.0),
                Cursor = Cursors.Hand,
                Child = line
            };
            if (action != null)
                MakeClickable(item, action);
            return item;
        }

        /// <summary>A bounded tooltip for secondary text: wrap at a card width instead of
        /// becoming a one-line strip that forces the list to scroll horizontally.</summary>
        internal static ToolTip WrappedToolTip(string text) => new ToolTip
        {
            Style = Theme.TipStyle,
            Content = new TextBlock
            {
                Text = text,
                MaxWidth = 320.0,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Theme.Ink,
                FontFamily = Theme.Font("Ui"),
                FontSize = 12.0
            }
        };

        /// <summary>Muted, centred, and transparent to the pointer: the empty state belongs to
        /// the container the caller puts it in, not to the whole page.</summary>
        internal static TextBlock EmptyState(string text) => new TextBlock
        {
            Text = text,
            FontSize = I18n.Size(text, 12.0),
            Foreground = Theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
            Margin = new Thickness(16.0)
        };

        /// <summary>Previous / page / next on a fixed 28px line at the foot of a card.</summary>
        internal static FrameworkElement PagingFooter(string previous, string next, string page)
        {
            var bar = new Grid { Height = BarHeight, MinHeight = BarHeight, VerticalAlignment = VerticalAlignment.Center };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Button back = ActionButton(previous, null, "Ghost", BarHeight);
            Button forward = ActionButton(next, null, "Ghost", BarHeight);
            TextBlock number = MonoText(page);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(number, 1);
            Grid.SetColumn(forward, 2);
            bar.Children.Add(back);
            bar.Children.Add(number);
            bar.Children.Add(forward);
            return bar;
        }

        /// <summary>Numbers, times and counts share one Mono factory. Callers override the colour
        /// when a value is current or selected.</summary>
        internal static TextBlock MonoText(string text, double size = 12.0) => new TextBlock
        {
            Text = text,
            FontFamily = Theme.Font("Mono"),
            FontSize = I18n.Size(text, size),
            Foreground = Theme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    /// <summary>The plugin-wide left navigation shell. Items are page IDs (console, library,
    /// queue, search, radio, together); each label is the matching upper-case bilingual key
    /// (CONSOLE, ...), so I18n.Apply translates the rail with the rest of the view. The 176px
    /// rail uses only Theme tokens: a Yellow left rule and Ink text mark the selection, and
    /// hovering an item paints its Grid with the Grid token. No colour is introduced here and
    /// Yellow stays the only accent.</summary>
    internal sealed class NavRail
    {
        const double RailWidth = 176.0;
        const double ItemHeight = 44.0;
        const double RuleWidth = 3.0;
        const double TextInset = 14.0;

        sealed class Item
        {
            public string Page;
            public Border Rule;
            public TextBlock Label;
            public Grid Cell;
            public bool Enabled = true;
        }

        readonly List<Item> _items = new List<Item>();
        readonly Action<string> _onSelect;
        string _selected = "";

        /// <summary>The rail's visual root, ready to be placed in the view's grid.</summary>
        public FrameworkElement Root { get; private set; }

        public NavRail(IEnumerable<string> items, string selected, Action<string> onSelect)
        {
            _onSelect = onSelect;
            var rail = new Border
            {
                Width = RailWidth,
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(0.0, 0.0, 1.0, 0.0)
            };
            var list = new StackPanel();
            if (items != null)
            {
                foreach (string page in items)
                {
                    if (string.IsNullOrEmpty(page)) continue;
                    var cell = new Grid
                    {
                        Height = ItemHeight,
                        MinHeight = ItemHeight,
                        Background = Brushes.Transparent,
                        Cursor = Cursors.Hand
                    };
                    var rule = new Border
                    {
                        Width = RuleWidth,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Stretch,
                        Background = Brushes.Transparent
                    };
                    var label = new TextBlock
                    {
                        Text = page.ToUpperInvariant(),
                        FontFamily = Theme.Font("Mono"),
                        FontSize = 11.0,
                        Foreground = Theme.Muted,
                        Margin = new Thickness(TextInset, 0.0, 0.0, 0.0),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    cell.Children.Add(rule);
                    cell.Children.Add(label);
                    Item item = new Item { Page = page, Rule = rule, Label = label, Cell = cell };
                    cell.MouseEnter += delegate { if (item.Enabled) cell.Background = Theme.Grid; };
                    cell.MouseLeave += delegate { cell.Background = Brushes.Transparent; };
                    UiComponents.MakeClickable(cell, delegate
                    {
                        if (!item.Enabled) return;
                        if (_onSelect != null) _onSelect(item.Page);
                    });
                    _items.Add(item);
                    list.Children.Add(cell);
                }
            }
            rail.Child = list;
            Root = rail;
            Select(selected);
        }

        /// <summary>The single place selection visuals change; ShowPage calls this on every
        /// page switch, so the rail can never disagree with the visible page.</summary>
        public void Select(string page)
        {
            _selected = page ?? "";
            Apply();
        }

        /// <summary>A disabled entry ignores clicks and shows at the 0.4 disabled opacity in
        /// Muted; it can never take the selection rule.</summary>
        public void SetEnabled(string page, bool enabled)
        {
            foreach (Item item in _items)
            {
                if (!string.Equals(item.Page, page, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (item.Enabled == enabled)
                {
                    continue;
                }
                item.Enabled = enabled;
                item.Cell.Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
                item.Cell.Focusable = enabled;
                KeyboardNavigation.SetIsTabStop(item.Cell, enabled);
                if (!enabled)
                {
                    item.Cell.Background = Brushes.Transparent;
                }
            }
            Apply();
        }

        void Apply()
        {
            foreach (Item item in _items)
            {
                bool active = item.Enabled && string.Equals(item.Page, _selected, StringComparison.OrdinalIgnoreCase);
                item.Rule.Background = active ? Theme.Yellow : Brushes.Transparent;
                item.Label.Foreground = active ? Theme.Ink : Theme.Muted;
                item.Label.Opacity = item.Enabled ? 1.0 : 0.4;
            }
        }
    }
}

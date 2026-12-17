using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Hd2Qd.HD2Music
{
    /// <summary>The plugin's window body: a console of the manager's own parts — a command bar,
    /// the now-playing panel with its lyrics and spectrum, a rail of what plays next and the
    /// player's state, and four tables (library, queue, search, radio). Cards are grid-lined
    /// ground, labels are small caps, numbers are mono, and the only accent is the manager's
    /// yellow.</summary>
    public sealed partial class PlayerView : UserControl
    {
        readonly Engine _engine;
        readonly DispatcherTimer _tick;
        readonly DispatcherTimer _spectrumTick;
        // The six page IDs feed the left rail; ShowPage is their one selection source.
        readonly List<string> _tabs = new List<string>
        {
            "console", "library", "queue", "search", "radio", "mania", "together"
        };
        readonly NavRail NavRail;

        Grid _pages;
        string _page = "console";

        Border _led;
        TextBlock _stateText;
        Button _accountButton;
        Button _settingsButton;
        Border _sheet;
        Grid _overlay;
        ScrollViewer _sheetScroll;
        FrameworkElement _aboutSection;
        Button _modCloudButton;

        // The SMTC follow surface: a scrim over rows 1-2 with one now-playing card, built once
        // and painted from the snapshot. The settings sheet stays above it and the title bar
        // below it, so the header's SMTC switch can always turn follow off again.
        Grid _smtcOverlay;
        Border _smtcCard;
        StackPanel _smtcBanner;
        Image _smtcCover;
        Slider _smtcProgress;
        Button _smtcPrev;
        Button _smtcPlay;
        Button _smtcNext;
        Button _smtcExit;
        System.Windows.Shapes.Path _smtcPlayIcon;
        TextBlock _smtcTitle;
        TextBlock _smtcArtist;
        TextBlock _smtcAlbum;
        TextBlock _smtcSource;
        TextBlock _smtcLyricStatus;
        TextBlock _smtcTime;
        TextBlock _smtcTotal;
        bool _smtcDragging;
        byte[] _smtcCoverBytes;

        Image _cover;
        TextBlock _title;
        TextBlock _artist;
        TextBlock _meta;
        TextBlock _album;
        TextBlock _notice;
        TextBlock _time;
        TextBlock _duration;
        Slider _progress;

        Border _dock;
        Image _dockCover;
        TextBlock _dockTitle;
        TextBlock _dockArtist;
        TextBlock _dockSource;
        Button _playButton;
        Button _prevButton;
        Button _nextButton;
        System.Windows.Shapes.Path _playIcon;
        Button _volumeButton;
        System.Windows.Shapes.Path _volumeIcon;
        Button _qualityButton;
        Button _orderButton;
        System.Windows.Shapes.Path _orderIcon;
        Popup _volumePopup;
        Border _volumeTrack;
        Border _volumeFill;
        bool _volumeDragging;
        int _lastVolume = 65;
        bool _playingShown;
        string _qualityRequested;
        DateTime _qualityRequestedAt;
        string _qualityShown = "";
        DateTime _uiHeartbeatAt;
        ListBox _lyricSheet;
        string _lyricSheetSignature = "";
        string _lyricSheetTitle = "";
        int _lyricShown = -1;

        bool _lyricRebuilt;
        // a few blank rows at the end let the last lines centre too; none before the first
        const int LyricPad = 6;

        double _lyricFontScale = LoadLyricFontScale();
        SpectrumBars _spectrum;
        ListBox _peek;
        TextBlock _peekCount;
        TextBlock _sysState;
        TextBlock _sysLyrics;
        TextBlock _sysQueue;
        TextBlock _sysFfmpeg;
        TextBlock _sysHelper;
        TextBlock _sysPlaylist;
        TextBlock _sysTrack;

        WrapPanel _cards;
        TextBlock _libraryCount;
        TextBlock _libraryEmpty;
        Button _recommendedButton;
        bool _showRecommended;
        string _libraryView = "recommended";
        string _librarySignature = "";

        ListBox _queue;
        TextBlock _queueCount;
        TextBlock _queueMatch;
        Button _queueClear;
        TextBlock _queueEmpty;
        string _queueSignature = "";

        TextBox _search;

        Button _dailyButton;

        Button _fmButton;

        Button _myPlaylistsButton;

        UIElement _libraryBrowse;

        Grid _libraryDetail;

        ListBox _recentList;
        Button _continueButton;
        string _recentSignature = "";
        TextBlock _faultBar;
        Button _faultRetry;
        TextBox _queueFilter;
        StackPanel _audioPanel;
        string _audioSignature = "";
        StackPanel _localRootsPanel;
        TextBlock _maniaNotice;
        string _maniaSignature = "";
        TextBox _maniaSearch;
        ListBox _maniaList;
        StackPanel _maniaOnlinePanel;

        ListBox _detailTracks;
        TextBlock _detailEmpty;

        TextBlock _detailTitle;

        TextBox _detailSearch;

        string _detailFilter = "";

        // 本地音乐页内视图：三按钮选择器中的一个，不新增顶层页签。
        Button _localMusicButton;
        Grid _localView;
        TextBlock _localFolderText;
        TextBlock _localFolderCount;
        TextBlock _localCount;
        TextBlock _localNotice;
        TextBox _localSearch;
        ListBox _localTracks;
        TextBlock _localEmpty;
        Button[] _localModeButtons;
        string _localSignature = "";
        // The engine hands out one list instance per visible set, so identity is the exact
        // "the rows changed" signal; the string signature is the cheap fallback.
        List<LocalTrackView> _localShownRows;
        string _localFolderSignature = "";
        // A 5000-file folder built thousands of visual trees in one pass and froze the window.
        // RefreshLocal keeps the snapshot here and AddLocalRows adds it in bounded batches.
        const int LocalRowBatch = 200;
        List<LocalTrackView> _localPending;
        int _localPendingAt;
        int _localBatchSerial;

        string _detailSignature = "";

        Button _stopButton;

        TextBox _radioSearch;

        FrameworkElement _radioSearchButton;

        TextBox _podcastFilter;

        FrameworkElement _podcastFilterButton;

        StackPanel _languageMode;

        string _appliedLang = "";
        bool _langWalked;

        Dictionary<string, object> _host;
        ListBox _results;
        TextBlock _searchEmpty;
        TextBlock _searchHint;
        Button[] _searchSourceButtons;
        string _searchSignature = "";
        bool _searchPageRequested;

        ListBox _channels;
        ListBox _episodes;
        bool _episodePageRequested;
        TextBlock _channelEmpty;
        TextBlock _episodeEmpty;
        TextBlock _episodeTitle;
        Button _channelMore;
        Button _radioTimeSort;
        Button _radioTitleSort;
        string _radioChannelSignature = "";
        string _radioEpisodeSignature = "";
        string _podcastId = "";
        bool _suppressRadio;

        TextBlock _ffmpeg;
        TextBlock _ffmpegLabel;
        TextBlock _decoderActive;
        readonly List<Segment> _qualitySegments = new List<Segment>();
        readonly List<Segment> _orderSegments = new List<Segment>();
        FrameworkElement _systemCard;
        FrameworkElement _maniaPage;
        Border _recentCard;
        FrameworkElement _queueCard;
        CheckBox _lyricsTick;
        CheckBox _automixTick;
        CheckBox _stopOnGameExitTick;
        Button _smtcButton;
        TextBlock _lyricOffsetText;
        TextBlock _diagnosticsText;
        CheckBox _translationTick;
        CheckBox _onlineLyricTick;
        TextBlock _sheetAccount;
        TextBlock _sheetLock;

        TextBlock _statusNotice;
        TextBlock _statusAccount;
        TextBlock _statusQueue;
        TextBlock _statusQuality;
        TextBlock _statusFfmpeg;
        TextBlock _statusModVersion;

        // The unknown-version key: the mapping, the painted visuals and the click action all
        // compare against this literal, so the affordance cannot drift from the action.
        internal const string UnknownModKey = "Mod版本未知，点击导入发布文件";
        internal const string ModMissingTip = "点击打开设置 → 关于 → 原模块网盘";
        internal const string ModDisabledTip = "请在管理器库页中启用 HD2 Music";
        internal const string ModUndeployedTip = "请在管理器部署页执行部署";

        bool _draggingProgress;
        bool _stopped;
        bool _initialized;
        string _coverUrl = "";
        LoginWindow _login;
        Window _window;

        public PlayerView(Engine engine) : this(engine, (string)null)
        {
        }

        public PlayerView(Engine engine, Dictionary<string, object> host) : this(engine, Words.Lang(host))
        {
            _host = host;
        }

        public PlayerView(Engine engine, string hostLang)
        {
            _engine = engine;
            I18n.SetHostLang(hostLang);
            Background = Theme.Ground900;
            Foreground = Theme.Ink;
            FontFamily = Theme.Font("Ui");
            FontSize = 13.0;

            Grid root = new Grid
            {
                Background = Theme.Ground900,
                RowDefinitions =
                {
                    new RowDefinition { Height = new GridLength(58.0) },
                    new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) },
                    new RowDefinition { Height = new GridLength(26.0) }
                }
            };
            FrameworkElement top = BuildTopBar();
            Grid.SetColumnSpan(top, 2);
            root.Children.Add(top);
            NavRail = new NavRail(_tabs, "console", delegate (string page) { ShowPage(page); });
            // The rail owns its 176px width; the content column takes what is left.
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NavRail.Root.Width) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            Grid.SetRow(NavRail.Root, 1);
            Grid.SetColumn(NavRail.Root, 0);
            root.Children.Add(NavRail.Root);
            _pages = BuildPages();
            Grid.SetRow(_pages, 1);
            Grid.SetColumn(_pages, 1);
            root.Children.Add(_pages);
            FrameworkElement status = BuildStatusBar();
            Grid.SetRow(status, 2);
            Grid.SetColumnSpan(status, 2);
            root.Children.Add(status);

            // one transport for every page: a floating card over the content area
            _dock = BuildDock();
            Grid.SetRow(_dock, 1);
            Grid.SetColumn(_dock, 1);
            Panel.SetZIndex(_dock, 5);
            root.Children.Add(_dock);

            // While following an external player the page area goes under a scrim. The title bar
            // (row 0) and the status bar (row 2) stay clear: the SMTC switch stays clickable and
            // the status bar keeps reporting what the plugin is doing.
            _smtcOverlay = BuildSmtcOverlay();
            Grid.SetRow(_smtcOverlay, 1);
            Grid.SetColumnSpan(_smtcOverlay, 2);
            Panel.SetZIndex(_smtcOverlay, 8);
            root.Children.Add(_smtcOverlay);
            // the card scales with the window, exactly like the approved render; the overlay
            // itself is shorter (rows 1-2), so the view's own size is the layout input
            SizeChanged += delegate { LayoutSmtcOverlay(); };

            // a sibling of the transport, above it in Z order: the room's pending-decision
            // card slides in over the page area rather than being clipped inside one page
            _roomPendingCard = BuildRoomPendingCard();
            Grid.SetRow(_roomPendingCard, 1);
            Grid.SetColumn(_roomPendingCard, 1);
            Panel.SetZIndex(_roomPendingCard, 6);
            root.Children.Add(_roomPendingCard);

            _overlay = BuildSettingsSheet();
            Grid.SetRowSpan(_overlay, 3);
            Grid.SetColumnSpan(_overlay, 2);
            Panel.SetZIndex(_overlay, 10);
            root.Children.Add(_overlay);

            Content = root;
            ApplyLanguage();
            // build and translate the dynamic rows before the first paint. Doing this only
            // on the 300 ms tick made CJK rows grow from 9px to 12px right after loading.
            Refresh();

            // Background-priority ticks can be starved by a busy manager UI thread. Normal
            // keeps the dock alive while the host is pumping its own work.
            _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(300.0), DispatcherPriority.Normal,
                delegate { Refresh(); }, Dispatcher);
            _spectrumTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33.0) };
            _spectrumTick.Tick += delegate { PumpSpectrum(); };
            // The manager hosts this view as a tab and may never raise Loaded. Waiting for
            // that event froze every dynamic label (quality, timer, room state) at the
            // constructor's first Refresh while the engine kept publishing new state.
            _tick.Start();
            _spectrumTick.Start();

            Loaded += delegate
            {
                if (!_initialized)
                {
                    _initialized = true;
                    ShowPage("console");
                }
                Window host = Window.GetWindow(this);
                if (host != null && host != _window)
                {
                    if (_window != null)
                    {
                        _window.PreviewKeyDown -= OnWindowKey;
                    }
                    _window = host;
                    _window.PreviewKeyDown += OnWindowKey;
                }
                Refresh();
            };
        }

        /// <summary>Stops the clocks and lets go of the mod's playlist covers. Called when the
        /// manager closes the tab (its ×, Ctrl+W, the program ending); idempotent.</summary>
        internal void Stop()
        {
            if (_stopped)
            {
                return;
            }
            _stopped = true;
            _tick.Stop();
            _spectrumTick.Stop();
            _spectrum?.Detach();
            _engine.CancelModImport();
            if (_window != null)
            {
                _window.PreviewKeyDown -= OnWindowKey;
                _window = null;
            }
            try
            {
                if (_login != null && _login.IsVisible)
                {
                    _login.Close();
                }
            }
            catch
            {
            }
            try
            {
                _engine.SetVisiblePlaylists(null);
            }
            catch
            {
            }
        }

        /// <summary>A manager before 0.25.0 (no host["tab"]): a window with the manager's frame,
        /// or a plain one when there is no such factory.</summary>
        internal static Window ShowWindow(Window owner, Dictionary<string, object> host, FrameworkElement content, string title)
        {
            Window window;
            if (host != null && host.TryGetValue("window", out object factory)
                && factory is Func<string, FrameworkElement, Window> make)
            {
                window = make(title, content);
            }
            else
            {
                window = new Window
                {
                    Title = title,
                    Content = content,
                    Background = Theme.Ground900,
                    Foreground = Theme.Ink,
                    WindowStartupLocation = (owner != null) ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                    Width = 1180.0,
                    Height = 780.0,
                    MinWidth = 980.0,
                    MinHeight = 640.0
                };
                if (owner != null)
                {
                    window.Owner = owner;
                }
            }
            window.Show();
            window.Activate();
            return window;
        }

        void OnWindowKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _overlay.Visibility == Visibility.Visible)
            {
                CloseSheet();
                e.Handled = true;
            }
        }

        // ---------------------------------------------------------------- command bar

        FrameworkElement BuildTopBar()
        {
            Border bar = new Border
            {
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(0.0, 0.0, 0.0, 1.0)
            };
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel brand = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(18.0, 0.0, 0.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            brand.Children.Add(new Border
            {
                Width = 10.0,
                Height = 10.0,
                Background = Theme.Yellow,
                Margin = new Thickness(0.0, 0.0, 10.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            });
            StackPanel brandWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            brandWords.Children.Add(new TextBlock
            {
                Text = "HD2 MUSIC",
                FontSize = 16.0,
                FontWeight = FontWeights.Bold,
                Foreground = Theme.Ink
            });
            brandWords.Children.Add(new TextBlock
            {
                Text = "NETEASE · MANAGER LINK",
                FontFamily = Theme.Font("Mono"),
                FontSize = 8.5,
                Foreground = Theme.Muted,
                Margin = new Thickness(0.0, 1.0, 0.0, 0.0)
            });
            brand.Children.Add(brandWords);
            grid.Children.Add(brand);

            StackPanel right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0.0, 0.0, 14.0, 0.0)
            };
            _led = new Border
            {
                Width = 7.0,
                Height = 7.0,
                Background = Theme.Muted,
                Margin = new Thickness(0.0, 0.0, 8.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            };
            right.Children.Add(_led);
            _stateText = new TextBlock
            {
                Text = "IDLE",
                FontFamily = Theme.Font("Mono"),
                FontSize = 10.0,
                Foreground = Theme.Muted,
                Width = 58.0,
                VerticalAlignment = VerticalAlignment.Center
            };
            right.Children.Add(_stateText);
            _accountButton = new Button
            {
                Content = "未登录",
                Style = Theme.S("Ghost"),
                BorderThickness = new Thickness(0.0),
                Height = 34.0,
                MinHeight = 34.0,
                Padding = new Thickness(10.0, 0.0, 10.0, 0.0),
                FontSize = 12.0,
                MaxWidth = 170.0,
                ToolTip = "登录 / 切换账号"
            };
            _accountButton.Click += delegate { OpenLogin(); };
            right.Children.Add(_accountButton);
            Button gear = new Button
            {
                Content = "SET",
                Style = Theme.S("Ghost"),
                BorderThickness = new Thickness(0.0),
                Width = 46.0,
                Height = 34.0,
                MinHeight = 34.0,
                Padding = new Thickness(0.0),
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                ToolTip = "设置"
            };
            gear.Click += delegate { OpenSheet(); };
            _settingsButton = gear;
            right.Children.Add(gear);
            _smtcButton = new Button
            {
                Content = "SMTC",
                Style = Theme.S("Smtc"),
                BorderThickness = new Thickness(0.0),
                Width = 52.0,
                Height = 34.0,
                MinHeight = 34.0,
                Padding = new Thickness(0.0),
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Tag = "off",
                ToolTip = I18n.Text("跟随外部播放器（SMTC）")
            };
            _smtcButton.Click += delegate
            {
                _engine.SetSmtcFollow(!_engine.SmtcFollowEnabled);
                Refresh();
            };
            right.Children.Add(_smtcButton);
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            bar.Child = grid;
            return bar;
        }

        FrameworkElement BuildStatusBar()
        {
            Border bar = new Border
            {
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(0.0, 1.0, 0.0, 0.0)
            };
            DockPanel dock = new DockPanel { Margin = new Thickness(14.0, 0.0, 14.0, 0.0), LastChildFill = false };
            TextBlock version = new TextBlock
            {
                Text = "HD2 MOD QUICK DEPLOY · API 2 · v2.8.5",
                FontFamily = Theme.Font("Mono"),
                FontSize = 12.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(version, Dock.Right);
            dock.Children.Add(version);

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 820.0 };
            _statusNotice = StatusPart(left, "STATUS —");
            _statusNotice.MaxWidth = 300.0;
            _statusNotice.FontSize = 12.0;
            _statusNotice.FontWeight = FontWeights.SemiBold;
            _statusNotice.TextTrimming = TextTrimming.CharacterEllipsis;
            _statusAccount = StatusPart(left, "ACCOUNT —");
            _statusAccount.MaxWidth = 180.0;
            _statusQueue = StatusPart(left, "QUEUE 0");
            _statusQuality = StatusPart(left, "QUALITY —");
            _statusFfmpeg = StatusPart(left, "FFMPEG —");
            _statusFfmpeg.MaxWidth = 140.0;
            _statusModVersion = StatusPart(left, "MODVERSION —");
            _statusModVersion.MaxWidth = 220.0;
            foreach (TextBlock part in new[] { _statusAccount, _statusQueue, _statusQuality, _statusFfmpeg, _statusModVersion })
            {
                part.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            _statusModVersion.ToolTip = I18n.Text("Mod版本未知，完整说明见诊断页");
            _statusModVersion.MouseLeftButtonUp += delegate { OnModVersionClick(); };
            dock.Children.Add(left);

            bar.Child = dock;
            return bar;
        }

        internal enum ModStatusAction
        {
            None,
            Import,
            AboutCloudDrive,
            EnableHint,
            DeployHint
        }

        internal static ModStatusAction ModStatusActionFor(UiState state)
        {
            if (!string.IsNullOrEmpty(state.ModImportStage))
            {
                return ModStatusAction.None;
            }
            if (state.ModManagerKnown)
            {
                if (!state.ModInLibrary) return ModStatusAction.AboutCloudDrive;
                if (!state.ModEnabled) return ModStatusAction.EnableHint;
                if (!state.ModDeployed) return ModStatusAction.DeployHint;
            }
            return ModStatusKey(state) == UnknownModKey ? ModStatusAction.Import : ModStatusAction.None;
        }

        void OnModVersionClick()
        {
            switch (ModStatusActionFor(_engine.Snapshot()))
            {
                case ModStatusAction.Import:
                    if (_engine.IsModImportBusy)
                    {
                        return;
                    }
                    Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = I18n.Text("选择新版 HD2 Music 发布 ZIP"),
                        Filter = I18n.Text("发布 ZIP|*.zip")
                    };
                    if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                    {
                        _engine.ImportUnlock(dialog.FileName);
                        Refresh();
                    }
                    break;
                case ModStatusAction.AboutCloudDrive:
                    OpenAboutCloudDrive();
                    break;
                case ModStatusAction.EnableHint:
                    ShowModHint(ModDisabledTip);
                    break;
                case ModStatusAction.DeployHint:
                    ShowModHint(ModUndeployedTip);
                    break;
            }
        }

        void OpenAboutCloudDrive()
        {
            OpenSheet();
            if (_sheetScroll == null || _aboutSection == null)
            {
                return;
            }
            _sheetScroll.UpdateLayout();
            Point at = _aboutSection.TransformToAncestor(_sheetScroll).Transform(new Point(0.0, 0.0));
            _sheetScroll.ScrollToVerticalOffset(_sheetScroll.VerticalOffset + at.Y - 8.0);
            _sheetScroll.UpdateLayout();
            if (_modCloudButton != null)
            {
                _modCloudButton.BeginAnimation(OpacityProperty, ModFlashOpacity());
                Color yellow = ((SolidColorBrush)Theme.Yellow).Color;
                SolidColorBrush border = new SolidColorBrush(yellow);
                _modCloudButton.BorderBrush = border;
                ColorAnimation flash = ModFlashBorder();
                flash.Completed += delegate
                {
                    if (ReferenceEquals(_modCloudButton.BorderBrush, border))
                    {
                        _modCloudButton.ClearValue(Control.BorderBrushProperty);
                    }
                };
                border.BeginAnimation(SolidColorBrush.ColorProperty, flash);
            }
        }

        internal static DoubleAnimation ModFlashOpacity()
        {
            return new DoubleAnimation(1.0, 0.25, TimeSpan.FromSeconds(1.5))
            {
                AutoReverse = true,
                RepeatBehavior = new RepeatBehavior(1.0)
            };
        }

        internal static ColorAnimation ModFlashBorder()
        {
            return new ColorAnimation(((SolidColorBrush)Theme.Yellow).Color,
                ((SolidColorBrush)Theme.Grid).Color, TimeSpan.FromSeconds(1.5))
            {
                AutoReverse = true,
                RepeatBehavior = new RepeatBehavior(1.0)
            };
        }

        void ShowModHint(string key)
        {
            string text = I18n.Text(key);
            if (_host != null && _host.TryGetValue("tell", out object tell) && tell is Action<string> action)
            {
                action(text);
                return;
            }
            MessageBox.Show(Window.GetWindow(this), text, "HD2 Music", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        static TextBlock StatusPart(StackPanel row, string text)
        {
            if (row.Children.Count > 0)
            {
                row.Children.Add(new Border
                {
                    Width = 1.0,
                    Height = 10.0,
                    Background = Theme.Grid,
                    Margin = new Thickness(12.0, 0.0, 12.0, 0.0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            TextBlock block = new TextBlock
            {
                Text = text,
                FontFamily = Theme.Font("Mono"),
                FontSize = 12.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(block);
            return block;
        }

        // ---------------------------------------------------------------- pages

        Grid BuildPages()
        {
            Grid pages = new Grid { Margin = new Thickness(18.0, 16.0, 18.0, 104.0) };
            pages.Children.Add(ConsolePage());
            pages.Children.Add(LibraryPage());
            pages.Children.Add(QueuePage());
            pages.Children.Add(SearchPage());
            pages.Children.Add(RadioPage());
            pages.Children.Add(ManiaPage());
            pages.Children.Add(TogetherPage());
            return pages;
        }

        FrameworkElement ConsolePage()
        {
            Grid page = new Grid();
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16.0) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(344.0) });
            Border heroCard = Card(BuildHero());
            heroCard.Padding = new Thickness(18.0);
            page.Children.Add(heroCard);

            _queueCard = BuildQueueCard();
            _queueCard.Height = 300.0;
            _recentCard = BuildRecentCard();
            // Two fixed cards, no rail scroll: the queue keeps its 300px box and the recent
            // card takes the rest; each list scrolls inside its own card.
            Grid rail = new Grid();
            rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(300.0) });
            rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16.0) });
            rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            rail.Children.Add(_queueCard);
            Grid.SetRow(_recentCard, 2);
            rail.Children.Add(_recentCard);
            Grid.SetColumn(rail, 2);
            page.Children.Add(rail);
            return page;
        }

        FrameworkElement BuildHero()
        {
            Grid hero = new Grid();
            hero.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            // two columns: cover and track facts on the left, the whole lyric sheet on the right
            Grid main = new Grid();
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(326.0) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            Grid left = new Grid();
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid coverHost = new Grid { Background = Theme.Ground900, ClipToBounds = true };
            coverHost.Children.Add(new TextBlock
            {
                Text = "♪",
                FontSize = 64.0,
                Foreground = Theme.Grid,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            _cover = new Image { Stretch = Stretch.UniformToFill };
            coverHost.Children.Add(_cover);
            Border coverCard = new Border
            {
                Width = 302.0,
                Height = 302.0,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0),
                Child = coverHost,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            left.Children.Add(coverCard);

            StackPanel info = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                Width = 302.0,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0.0, 16.0, 0.0, 0.0)
            };
            info.Children.Add(SectionLabel("NOW PLAYING"));
            _title = new TextBlock
            {
                Text = "未选歌曲",
                FontSize = 26.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Ink,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 76.0,
                Margin = new Thickness(0.0, 8.0, 0.0, 4.0),
                Tag = "raw"
            };
            info.Children.Add(_title);
            _artist = new TextBlock
            {
                Text = "",
                FontSize = 14.0,
                Foreground = Theme.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Tag = "raw"
            };
            info.Children.Add(_artist);
            _album = new TextBlock
            {
                Text = "",
                FontSize = 12.0,
                Foreground = Theme.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0.0, 4.0, 0.0, 0.0),
                Tag = "raw"
            };
            info.Children.Add(_album);
            _meta = new TextBlock
            {
                Text = "",
                FontFamily = Theme.Font("Mono"),
                FontSize = 12.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(0.0, 10.0, 0.0, 0.0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            info.Children.Add(_meta);
            info.Children.Add(new Border
            {
                Height = 1.0,
                Background = Theme.Grid,
                Margin = new Thickness(0.0, 14.0, 0.0, 12.0)
            });
            _notice = new TextBlock
            {
                Text = "",
                FontSize = 11.0,
                Foreground = Theme.Yellow,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 52.0
            };
            info.Children.Add(_notice);
            Grid.SetRow(info, 1);
            left.Children.Add(info);
            main.Children.Add(left);

            FrameworkElement sheet = BuildLyricSheet();
            Grid.SetColumn(sheet, 1);
            main.Children.Add(sheet);
            hero.Children.Add(main);

            Grid spectrumRow = new Grid
            {
                Width = 302.0,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0.0, 6.0, 0.0, 0.0)
            };
            _spectrum = new SpectrumBars { Height = 32.0, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
            spectrumRow.Children.Add(_spectrum);
            Grid.SetRow(spectrumRow, 2);
            left.Children.Add(spectrumRow);

            return hero;
        }

        static Button IconButton(Geometry icon, Action action, string tip, bool primary = false)
        {
            System.Windows.Shapes.Path glyph = new System.Windows.Shapes.Path
            {
                Data = icon,
                Fill = primary ? Theme.TapeInk : Theme.Ink,
                Width = 15.0,
                Height = 15.0,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false
            };
            Button button = new Button
            {
                Content = glyph,
                Style = Theme.S(primary ? "Primary" : "Ghost"),
                Width = 32.0,
                Height = 28.0,
                MinHeight = 28.0,
                Padding = new Thickness(0.0),
                Margin = new Thickness(0.0, 0.0, 6.0, 0.0),
                ToolTip = tip
            };
            button.Click += delegate
            {
                try
                {
                    action();
                }
                catch
                {
                }
            };
            return button;
        }

        /// <summary>The transport floats above the page area, so every tab keeps the same
        /// controls in the same place. RemixIcon glyphs replace all button labels.</summary>
        Border BuildDock()
        {
            Border card = new Border
            {
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(12.0, 8.0, 12.0, 8.0),
                Margin = new Thickness(12.0, 0.0, 12.0, 10.0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300.0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _dockCover = new Image { Width = 40.0, Height = 40.0, Stretch = Stretch.UniformToFill };
            left.Children.Add(new Border { Width = 40.0, Height = 40.0, Background = Theme.Grid, Child = _dockCover });
            StackPanel trackWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10.0, 0.0, 0.0, 0.0) };
            _dockTitle = Theme.Words("", 13.0, Theme.Ink);
            _dockTitle.Tag = "raw";
            _dockArtist = Theme.Words("", 11.0, Theme.Muted);
            _dockArtist.Tag = "raw";
            _dockSource = Mono("", 9.0, Theme.Muted);
            _dockSource.Tag = "raw";
            _dockTitle.MaxWidth = _dockArtist.MaxWidth = _dockSource.MaxWidth = 300.0;
            _dockTitle.TextTrimming = _dockArtist.TextTrimming = _dockSource.TextTrimming = TextTrimming.CharacterEllipsis;
            trackWords.Children.Add(_dockTitle);
            trackWords.Children.Add(_dockArtist);
            trackWords.Children.Add(_dockSource);
            left.Children.Add(trackWords);
            grid.Children.Add(left);

            StackPanel centre = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _progress = new Slider
            {
                Minimum = 0.0,
                Maximum = 1.0,
                Height = 14.0,
                VerticalAlignment = VerticalAlignment.Center,
                Style = Theme.S("Range")
            };
            _progress.PreviewMouseDown += delegate { _draggingProgress = true; };
            _progress.PreviewMouseUp += delegate
            {
                _draggingProgress = false;
                _engine.Seek(_progress.Value);
            };
            centre.Children.Add(_progress);

            Grid times = new Grid { Height = 16.0 };
            _time = Mono("0:00", 11.0, Theme.Muted);
            _duration = Mono("0:00", 11.0, Theme.Muted);
            _duration.HorizontalAlignment = HorizontalAlignment.Right;
            times.Children.Add(_time);
            times.Children.Add(_duration);
            centre.Children.Add(times);

            StackPanel controls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0.0, 3.0, 0.0, 0.0)
            };
            _prevButton = IconButton(Icon.Previous, delegate { _engine.Previous(); }, "上一首");
            controls.Children.Add(_prevButton);
            _playButton = IconButton(Icon.Play, delegate
            {
                _engine.Toggle();
                UpdatePlayButton();
            }, "播放", primary: true);
            _playIcon = (System.Windows.Shapes.Path)_playButton.Content;
            controls.Children.Add(_playButton);
            _nextButton = IconButton(Icon.Next, delegate { _engine.Next(); }, "下一首");
            controls.Children.Add(_nextButton);
            centre.Children.Add(controls);
            Grid.SetColumn(centre, 1);
            grid.Children.Add(centre);

            StackPanel right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            _volumeButton = IconButton(Icon.Volume, ToggleMute, "静音");
            _volumeIcon = (System.Windows.Shapes.Path)_volumeButton.Content;
            _volumeButton.MouseEnter += delegate { ShowVolumePopup(); };
            _volumeButton.MouseLeave += delegate { HideVolumePopupSoon(); };
            right.Children.Add(_volumeButton);
            _qualityButton = new Button
            {
                Content = "标准",
                Style = Theme.S("Ghost"),
                Width = 44.0,
                Height = 28.0,
                MinHeight = 28.0,
                Padding = new Thickness(0.0),
                Margin = new Thickness(0.0, 0.0, 6.0, 0.0),
                ToolTip = "音质 · 点击切换"
            };
            _qualityButton.Click += delegate
            {
                try
                {
                    CycleQuality();
                }
                catch
                {
                }
            };
            right.Children.Add(_qualityButton);
            _orderButton = IconButton(Icon.Order, CycleOrder, "顺序播放");
            _orderIcon = (System.Windows.Shapes.Path)_orderButton.Content;
            right.Children.Add(_orderButton);
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            card.Child = grid;
            BuildVolumePopup();
            return card;
        }

        // ---------------------------------------------------------------- SMTC overlay

        Grid BuildSmtcOverlay()
        {
            Grid overlay = new Grid
            {
                Background = Theme.B("Scrim"),
                Visibility = Visibility.Collapsed
            };

            // The banner is a sibling of the card in one centred group, not a top-anchored
            // overlay child: its gap to the card is the same at every window size.
            _smtcBanner = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false,
                Margin = new Thickness(0.0, 0.0, 0.0, 16.0)
            };
            StackPanel modeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            modeRow.Children.Add(new Border
            {
                Width = 6.0,
                Height = 6.0,
                Background = Theme.Yellow,
                Margin = new Thickness(0.0, 1.0, 8.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            });
            modeRow.Children.Add(new TextBlock
            {
                Text = "SMTC 模式 · 跟随外部播放器",
                FontFamily = Theme.Font("Mono"),
                FontSize = 13.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Ink,
                VerticalAlignment = VerticalAlignment.Center
            });
            _smtcBanner.Children.Add(modeRow);
            _smtcBanner.Children.Add(new TextBlock
            {
                Text = "播放控制作用于外部播放器；游戏内显示歌曲、歌词与封面",
                FontSize = 12.0,
                Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
            });
            _smtcCard = BuildSmtcCard();
            StackPanel group = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            group.Children.Add(_smtcBanner);
            group.Children.Add(_smtcCard);
            overlay.Children.Add(group);
            return overlay;
        }

        Border BuildSmtcCard()
        {
            StackPanel stack = new StackPanel();

            // The header keeps the source label and the card's own exit: follow/play state lives
            // once, in the title bar, instead of a second badge on the card. The × is the local
            // way out; it does not replace the title-bar switch that turns follow on. The header
            // stays as tall as the label line and the 32px hit box overhangs into the card
            // padding, so the glyph sits on the same row as the label instead of pushing it down.
            DockPanel header = new DockPanel { Height = 16.0, LastChildFill = false };
            StackPanel headerLabel = SectionLabel("外部播放器");
            // Top-align the label with the ×'s ink line; centring it in the 16px band left the
            // label visibly lower than the corner control. The 3px lift puts both inks on the
            // card's 16px top inset.
            headerLabel.VerticalAlignment = VerticalAlignment.Top;
            headerLabel.Margin = new Thickness(0.0, -3.0, 0.0, 0.0);
            header.Children.Add(headerLabel);
            _smtcExit = new Button
            {
                Content = "×",
                Style = Theme.S("Ghost"),
                // Ghost's hover only recolours the glyph: no frame appears under the pointer.
                BorderThickness = new Thickness(0.0),
                Width = 32.0,
                Height = 32.0,
                MinHeight = 32.0,
                Padding = new Thickness(0.0),
                FontSize = 18.0,
                VerticalAlignment = VerticalAlignment.Center,
                // The 18px glyph leaves slack inside its hit box; pulling the box right puts the
                // visible × on the card's content edge, like the slider below. The ink also sits
                // high in Bahnschrift's line box; -11.5px makes the top and right insets equal.
                Margin = new Thickness(0.0, -11.5, -14.0, 0.0),
                ToolTip = I18n.Text("退出 SMTC · 外部播放器继续播放")
            };
            AutomationProperties.SetName(_smtcExit, I18n.Text("退出 SMTC"));
            _smtcExit.Click += delegate
            {
                try
                {
                    _engine.SetSmtcFollow(false);
                    Refresh();
                }
                catch
                {
                }
            };
            DockPanel.SetDock(_smtcExit, Dock.Right);
            header.Children.Add(_smtcExit);
            stack.Children.Add(header);

            Grid info = new Grid { Margin = new Thickness(0.0, 14.0, 0.0, 0.0) };
            info.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16.0) });
            info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            _smtcCover = new Image { Width = 120.0, Height = 120.0, Stretch = Stretch.UniformToFill };
            Grid coverBox = new Grid { Background = Theme.Ground900 };
            coverBox.Children.Add(new TextBlock
            {
                Text = "♪",
                FontSize = 44.0,
                Foreground = Theme.Grid,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            });
            coverBox.Children.Add(_smtcCover);
            info.Children.Add(new Border
            {
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = coverBox
            });

            StackPanel facts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _smtcTitle = new TextBlock
            {
                Text = "",
                FontSize = 24.0,
                FontWeight = FontWeights.Bold,
                Foreground = Theme.Ink,
                // Two lines, then an ellipsis: a long title must not grow the card forever.
                // LayoutSmtcOverlay sets the matching LineHeight/MaxHeight per font size.
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            facts.Children.Add(_smtcTitle);
            _smtcArtist = new TextBlock
            {
                Text = "",
                FontSize = 15.0,
                Foreground = Theme.Ink,
                Margin = new Thickness(0.0, 10.0, 0.0, 0.0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            facts.Children.Add(_smtcArtist);
            // the album sits between the artist and the source row; a player that publishes
            // none collapses it, so the block keeps one rhythm instead of an empty gap
            _smtcAlbum = new TextBlock
            {
                Text = "",
                FontSize = 13.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(0.0, 6.0, 0.0, 0.0),
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = Visibility.Collapsed
            };
            facts.Children.Add(_smtcAlbum);
            // Auto label + Star value: a Star column is what hands the value a finite width, so a
            // long window title ellipsizes inside the card instead of running past its border
            Grid sourceRow = new Grid { Margin = new Thickness(0.0, 20.0, 0.0, 0.0) };
            sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            sourceRow.Children.Add(new TextBlock
            {
                Text = "来源",
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0.0, 0.0, 8.0, 0.0)
            });
            _smtcSource = Mono("", 12.0, Theme.Muted);
            _smtcSource.TextWrapping = TextWrapping.NoWrap;
            _smtcSource.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(_smtcSource, 1);
            sourceRow.Children.Add(_smtcSource);
            facts.Children.Add(sourceRow);
            Grid.SetColumn(facts, 2);
            info.Children.Add(facts);
            stack.Children.Add(info);

            _smtcLyricStatus = Mono("", 11.0, Theme.Muted);
            _smtcLyricStatus.TextWrapping = TextWrapping.NoWrap;
            _smtcLyricStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            _smtcLyricStatus.HorizontalAlignment = HorizontalAlignment.Left;
            _smtcLyricStatus.Margin = new Thickness(0.0, 10.0, 0.0, 0.0);
            _smtcLyricStatus.Visibility = Visibility.Collapsed;
            stack.Children.Add(_smtcLyricStatus);

            stack.Children.Add(new Border
            {
                Height = 1.0,
                Background = Theme.Grid,
                Margin = new Thickness(0.0, 20.0, 0.0, 18.0)
            });

            _smtcProgress = new Slider
            {
                Minimum = 0.0,
                Maximum = 1.0,
                Height = 14.0,
                VerticalAlignment = VerticalAlignment.Center,
                Style = Theme.S("Range")
            };
            _smtcProgress.PreviewMouseDown += delegate { _smtcDragging = true; };
            _smtcProgress.PreviewMouseUp += delegate
            {
                _smtcDragging = false;
                _engine.SmtcSeek(_smtcProgress.Value);
            };
            stack.Children.Add(_smtcProgress);

            Grid times = new Grid { Height = 16.0, Margin = new Thickness(0.0, 6.0, 0.0, 0.0) };
            _smtcTime = Mono("0:00", 11.0, Theme.Muted);
            _smtcTotal = Mono("--:--", 11.0, Theme.Muted);
            _smtcTotal.HorizontalAlignment = HorizontalAlignment.Right;
            times.Children.Add(_smtcTime);
            times.Children.Add(_smtcTotal);
            stack.Children.Add(times);

            StackPanel controls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0.0, 14.0, 0.0, 0.0)
            };
            _smtcPrev = SmtcTransportButton(Icon.Previous, delegate { _engine.SmtcPrevious(); }, "上一首", false);
            _smtcPlay = SmtcTransportButton(Icon.Play, delegate { _engine.SmtcToggle(); }, "播放", true);
            _smtcPlayIcon = (System.Windows.Shapes.Path)_smtcPlay.Content;
            _smtcNext = SmtcTransportButton(Icon.Next, delegate { _engine.SmtcNext(); }, "下一首", false);
            controls.Children.Add(_smtcPrev);
            controls.Children.Add(new Border { Width = 8.0 });
            controls.Children.Add(_smtcPlay);
            controls.Children.Add(new Border { Width = 8.0 });
            controls.Children.Add(_smtcNext);
            stack.Children.Add(controls);

            return new Border
            {
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(16.0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = stack
            };
        }

        static Button SmtcTransportButton(Geometry icon, Action action, string tip, bool primary)
        {
            System.Windows.Shapes.Path glyph = new System.Windows.Shapes.Path
            {
                Data = icon,
                Fill = primary ? Theme.TapeInk : Theme.Ink,
                Width = 16.0,
                Height = 16.0,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false
            };
            Button button = new Button
            {
                Content = glyph,
                Style = Theme.S(primary ? "Primary" : "Ghost"),
                Width = 34.0,
                Height = 34.0,
                MinWidth = 34.0,
                MinHeight = 34.0,
                Padding = new Thickness(0.0),
                ToolTip = I18n.Text(tip)
            };
            button.Click += delegate
            {
                try
                {
                    action();
                }
                catch
                {
                }
            };
            return button;
        }

        /// <summary>The card is the one responsive surface: it scales with the window, so a big
        /// cover never pushes the transport off the bottom.</summary>
        internal void LayoutSmtcOverlay()
        {
            if (_smtcOverlay == null)
            {
                return;
            }
            LayoutSmtcOverlay(ActualWidth, ActualHeight);
        }

        internal void LayoutSmtcOverlay(double width, double height)
        {
            if (_smtcCard == null || width <= 0.0 || height <= 0.0)
            {
                return;
            }
            double cardWidth = Math.Max(520.0, Math.Min(width * 0.62, Math.Min(760.0, width - 96.0)));
            double cover = Math.Max(120.0, Math.Min(Math.Min(cardWidth * 0.30, height * 0.26), 200.0));
            _smtcCard.Width = cardWidth;
            _smtcCover.Width = cover;
            _smtcCover.Height = cover;
            double titleSize = Math.Max(20.0, Math.Min(cardWidth / 26.0, 28.0));
            _smtcTitle.FontSize = titleSize;
            _smtcTitle.LineHeight = titleSize * 1.3;
            _smtcTitle.MaxHeight = _smtcTitle.LineHeight * 2.0;
        }

        /// <summary>The overlay is a mode, not a page: it is visible exactly while follow is on,
        /// and every control in it is gated by what the session says it can do.</summary>
        void RefreshSmtc(UiState state)
        {
            if (_smtcOverlay == null)
            {
                return;
            }
            if (state == null || !state.SmtcFollow)
            {
                _smtcOverlay.Visibility = Visibility.Collapsed;
                // hiding mid-drag means no mouse-up ever arrives; the next follow must not
                // start with a stuck thumb that ignores every refresh
                _smtcDragging = false;
                return;
            }
            if (_smtcOverlay.Visibility != Visibility.Visible)
            {
                _smtcOverlay.Visibility = Visibility.Visible;
                LayoutSmtcOverlay();
            }
            // The card exit shares the title-bar switch's one gate; when the helper owns SMTC
            // there is nothing here to turn off.
            _smtcExit.IsEnabled = !_engine.IsLockedOut;
            _smtcExit.ToolTip = I18n.Text(_engine.IsLockedOut
                ? "在线助手已在运行，SMTC 由助手接管"
                : "退出 SMTC · 外部播放器继续播放");
            AutomationProperties.SetName(_smtcExit, I18n.Text("退出 SMTC"));
            string title = state.SmtcTitle ?? "";
            _smtcTitle.Text = string.IsNullOrEmpty(title)
                ? I18n.Text("未检测到正在播放的外部播放器") : title;
            _smtcArtist.Text = state.SmtcArtist ?? "";
            string album = (state.SmtcAlbum ?? "").Trim();
            _smtcAlbum.Text = album;
            _smtcAlbum.Visibility = album.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _smtcSource.Text = string.IsNullOrEmpty(state.SmtcSource) ? "—" : state.SmtcSource;
            string lyricStatus = state.SmtcLyricStatus ?? "";
            _smtcLyricStatus.Text = lyricStatus.Length == 0 ? "" : I18n.Text(lyricStatus);
            _smtcLyricStatus.Visibility = lyricStatus.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            bool playing = string.Equals(state.SmtcState, "playing", StringComparison.OrdinalIgnoreCase);
            _smtcPlayIcon.Data = playing ? Icon.Pause : Icon.Play;
            // I18n.Walk only reaches a Button's ToolTip when its Content is a string, and these
            // three hold Paths, so the refresh is the only place their tips get a language.
            _smtcPrev.ToolTip = I18n.Text("上一首");
            _smtcPlay.ToolTip = I18n.Text(playing ? "暂停" : "播放");
            _smtcNext.ToolTip = I18n.Text("下一首");
            _smtcPrev.IsEnabled = state.SmtcCanPrevious;
            _smtcPlay.IsEnabled = state.SmtcCanToggle;
            // Primary has no border and a Ground700 disabled ground, which vanishes against the
            // Ground700 card. Fall back to Ghost's 1px frame while the play action is dead, and
            // swap the TapeInk glyph (dark on yellow) for Ink so it stays visible on Ground700.
            _smtcPlay.Style = Theme.S(state.SmtcCanToggle ? "Primary" : "Ghost");
            _smtcPlayIcon.Fill = state.SmtcCanToggle ? Theme.TapeInk : Theme.Ink;
            _smtcNext.IsEnabled = state.SmtcCanNext;
            double duration = state.SmtcDuration;
            if (double.IsNaN(duration) || double.IsInfinity(duration) || duration < 0.0)
            {
                duration = 0.0;
            }
            _smtcProgress.IsEnabled = state.SmtcCanSeek && duration > 0.0;
            // The Range style has no disabled trigger and keeps Cursor=Hand, so a dead slider
            // would still look and feel live; paint the shared 0.4 disabled opacity and drop
            // the hand cursor here instead.
            _smtcProgress.Opacity = _smtcProgress.IsEnabled ? 1.0 : 0.4;
            _smtcProgress.Cursor = _smtcProgress.IsEnabled ? Cursors.Hand : Cursors.Arrow;
            _smtcTotal.Text = duration > 0.0 ? Util.FormatTime(duration) : "--:--";
            // A zero duration means the player published no timeline; 0:00 would claim a real
            // position, so the current-time label disappears until the duration arrives.
            _smtcTime.Visibility = duration > 0.0 ? Visibility.Visible : Visibility.Collapsed;
            // A drag owns the thumb until the button is released; a refresh that wrote the last
            // polled position back would make the slider fight the pointer.
            if (!_smtcDragging)
            {
                _smtcProgress.Maximum = Math.Max(1.0, duration);
                double position = state.SmtcPosition;
                if (double.IsNaN(position) || double.IsInfinity(position) || position < 0.0)
                {
                    position = 0.0;
                }
                _smtcProgress.Value = Math.Min(position, _smtcProgress.Maximum);
            }
            _smtcTime.Text = Util.FormatTime(_smtcProgress.Value);
            RefreshSmtcCover(state.SmtcCoverBytes);
        }

        /// <summary>The raw thumbnail stays the same array instance while the song does not
        /// change, so reference identity is the decode trigger; decoding on every 300 ms tick
        /// would rebuild the bitmap for a still picture.</summary>
        void RefreshSmtcCover(byte[] bytes)
        {
            if (ReferenceEquals(bytes, _smtcCoverBytes))
            {
                return;
            }
            _smtcCoverBytes = bytes;
            _smtcCover.Source = null;
            if (bytes == null || bytes.Length == 0)
            {
                return;
            }
            try
            {
                BitmapImage image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 200;
                image.StreamSource = new MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                _smtcCover.Source = image;
            }
            catch
            {
                _smtcCover.Source = null;
            }
        }

        void ToggleMute()
        {
            int volume = _engine.Snapshot().Volume;
            if (volume > 0)
            {
                _lastVolume = volume;
                _engine.SetVolume(0);
            }
            else
            {
                _engine.SetVolume(_lastVolume > 0 ? _lastVolume : 65);
            }
            // the throttle may have swallowed this change; a mute is a final value
            _engine.FlushVolume();
            Refresh();
        }

        void CycleQuality()
        {
            UiState state = _engine.Snapshot();
            // while the helper owns playback its state file lags a click: cycle from the
            // value we last asked for, otherwise repeated clicks keep showing the same level
            string current = _qualityRequested ?? state.Quality;
            int i = Array.IndexOf(Engine.Qualities, current);
            string next = Engine.Qualities[(i + 1) % Engine.Qualities.Length];
            Util.Log("quality click -> " + next + " from=" + current);
            // SetQuality only forwards the command when locked out, so paint the request now.
            _qualityRequested = next;
            _qualityRequestedAt = DateTime.UtcNow;
            _qualityShown = I18n.Text(QualityName(next));
            _qualityButton.Content = _qualityShown;
            _engine.SetQuality(next);
            Refresh();
        }

        void CycleOrder()
        {
            string current = _engine.Snapshot().Order;
            int i = Array.IndexOf(Engine.Orders, current);
            _engine.SetOrder(Engine.Orders[(i + 1) % Engine.Orders.Length]);
            Refresh();
        }

        void BuildVolumePopup()
        {
            Border box = new Border
            {
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(8.0)
            };
            _volumeTrack = new Border
            {
                Width = 8.0,
                Height = 110.0,
                Background = Theme.Grid,
                Cursor = Cursors.Hand
            };
            _volumeFill = new Border
            {
                Background = Theme.Yellow,
                VerticalAlignment = VerticalAlignment.Bottom,
                Height = 65.0,
                IsHitTestVisible = false
            };
            _volumeTrack.Child = _volumeFill;
            _volumeTrack.PreviewMouseDown += delegate(object sender, MouseButtonEventArgs e)
            {
                _volumeDragging = true;
                _volumeTrack.CaptureMouse();
                DragVolume(e);
            };
            _volumeTrack.PreviewMouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (_volumeDragging)
                {
                    DragVolume(e);
                }
            };
            _volumeTrack.PreviewMouseUp += delegate
            {
                _volumeDragging = false;
                _volumeTrack.ReleaseMouseCapture();
                // releasing between throttle windows must persist the level the user stopped on
                _engine.FlushVolume();
                HideVolumePopupSoon();
            };
            box.Child = _volumeTrack;
            _volumePopup = new Popup
            {
                Child = box,
                Placement = PlacementMode.Top,
                PlacementTarget = _volumeButton,
                HorizontalOffset = 4.0,
                StaysOpen = true
            };
            box.MouseEnter += delegate { CancelVolumeHide(); };
            box.MouseLeave += delegate { HideVolumePopupSoon(); };
            box.PreviewMouseDown += delegate { CancelVolumeHide(); };
        }

        DispatcherTimer _volumeHide;

        void ShowVolumePopup()
        {
            CancelVolumeHide();
            _volumePopup.IsOpen = true;
        }

        void HideVolumePopupSoon()
        {
            CancelVolumeHide();
            _volumeHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500.0) };
            _volumeHide.Tick += delegate
            {
                _volumeHide.Stop();
                if (!_volumeDragging)
                {
                    _volumePopup.IsOpen = false;
                }
            };
            _volumeHide.Start();
        }

        void CancelVolumeHide()
        {
            if (_volumeHide != null)
            {
                _volumeHide.Stop();
                _volumeHide = null;
            }
        }

        void DragVolume(MouseEventArgs e)
        {
            if (_volumeTrack.ActualHeight <= 0.0)
            {
                return;
            }
            double ratio = 1.0 - Math.Max(0.0, Math.Min(_volumeTrack.ActualHeight, e.GetPosition(_volumeTrack).Y)) / _volumeTrack.ActualHeight;
            int value = (int)Math.Round(ratio * 100.0);
            _lastVolume = value;
            _engine.SetVolume(value);
            Refresh();
        }

        FrameworkElement BuildQueueCard()
        {
            Border card = Card(null);
            Grid inner = new Grid();
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38.0) });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38.0) });
            Border header = new Border { Padding = new Thickness(14.0, 0.0, 14.0, 0.0), BorderBrush = Theme.Grid, BorderThickness = new Thickness(0.0, 0.0, 0.0, 1.0) };
            DockPanel head = new DockPanel { LastChildFill = false };
            head.Children.Add(SectionLabel("UP NEXT"));
            _peekCount = Mono("0", 9.0, Theme.Muted);
            _peekCount.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
            DockPanel.SetDock(_peekCount, Dock.Right);
            head.Children.Add(_peekCount);
            _fmButton = GhostButton("私人 FM", delegate { _engine.Fm(); });
            _fmButton.Height = 20.0;
            _fmButton.MinHeight = 20.0;
            _fmButton.FontSize = 9.0;
            _fmButton.Padding = new Thickness(5.0, 0.0, 5.0, 0.0);
            _fmButton.Margin = new Thickness(0.0, 0.0, 6.0, 0.0);
            DockPanel.SetDock(_fmButton, Dock.Right);
            head.Children.Add(_fmButton);
            _dailyButton = GhostButton("每日推荐", delegate { _engine.Daily(); });
            _dailyButton.Height = 20.0;
            _dailyButton.MinHeight = 20.0;
            _dailyButton.FontSize = 9.0;
            _dailyButton.Padding = new Thickness(5.0, 0.0, 5.0, 0.0);
            _dailyButton.Margin = new Thickness(0.0, 0.0, 6.0, 0.0);
            DockPanel.SetDock(_dailyButton, Dock.Right);
            head.Children.Add(_dailyButton);
            header.Child = head;
            inner.Children.Add(header);

            _peek = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row"),
                Margin = new Thickness(0.0, 4.0, 0.0, 0.0)
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_peek, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(_peek, ScrollBarVisibility.Disabled);
            Grid.SetRow(_peek, 1);
            inner.Children.Add(_peek);

            Border footer = new Border { Padding = new Thickness(8.0, 0.0, 8.0, 0.0), BorderBrush = Theme.Grid, BorderThickness = new Thickness(0.0, 1.0, 0.0, 0.0) };
            Button all = new Button
            {
                Content = "打开播放队列 →",
                Style = Theme.S("Ghost"),
                BorderThickness = new Thickness(0.0),
                Height = 28.0,
                MinHeight = 28.0,
                FontSize = 11.0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            all.Click += delegate { ShowPage("queue"); };
            footer.Child = all;
            Grid.SetRow(footer, 2);
            inner.Children.Add(footer);
            card.Child = inner;
            return card;
        }

        /// <summary>The console rail keeps only queue and recent; the system panel now lives at
        /// the top of the settings sheet, as plain sheet rows rather than a card inside a card.</summary>
        FrameworkElement BuildSystemSection(UiState initial)
        {
            StackPanel body = new StackPanel();
            _systemCard = body;
            body.Children.Add(SheetSection("SYSTEM"));
            _sysState = SysRow(body, "STATE");
            body.Children.Add(SysSegmentRow("QUALITY", SegmentRow(Engine.Qualities, QualityName, _qualitySegments, delegate(string value)
            {
                Util.Log("quality sheet -> " + value);
                _engine.SetQuality(value);
            }, compact: true)));
            body.Children.Add(SysSegmentRow("ORDER", SegmentRow(Engine.Orders, OrderName, _orderSegments, delegate(string value)
            {
                _engine.SetOrder(value);
            }, compact: true)));
            _sysLyrics = SysRow(body, "LYRICS");
            _sysQueue = SysRow(body, "QUEUE");
            _sysPlaylist = SysRow(body, "PLAYLIST");
            _sysTrack = SysRow(body, "TRACK");
            _sysFfmpeg = SysRow(body, "FFMPEG");
            _sysHelper = SysRow(body, "HELPER");
            _lyricsTick = new CheckBox
            {
                Content = "显示歌词",
                Style = Theme.S("Tick"),
                Foreground = Theme.Ink,
                IsChecked = initial.LyricsEnabled,
                Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
            };
            // Click, not Checked/Unchecked: RefreshCore syncs IsChecked from the engine, and a
            // sync must not be mistaken for a player choice (it overwrote the pick file).
            _lyricsTick.Click += delegate { _engine.SetLyrics(_lyricsTick.IsChecked == true); };
            body.Children.Add(SettingRow("歌词", _lyricsTick));
            _stopOnGameExitTick = new CheckBox
            {
                Content = "退出游戏时停止播放",
                Style = Theme.S("Tick"),
                Foreground = Theme.Ink,
                IsChecked = initial.StopOnGameExit,
                Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
            };
            _stopOnGameExitTick.Click += delegate { _engine.SetStopOnGameExit(_stopOnGameExitTick.IsChecked == true); };
            body.Children.Add(SettingRow("退出播放", _stopOnGameExitTick));

            body.Children.Add(new Border
            {
                Height = 1.0,
                Background = Theme.Grid,
                Margin = new Thickness(0.0, 10.0, 0.0, 10.0)
            });
            StackPanel audioHeader = SectionLabel("音频输出");
            audioHeader.Margin = new Thickness(0.0, 0.0, 0.0, 6.0);
            body.Children.Add(audioHeader);
            _audioPanel = new StackPanel();
            body.Children.Add(_audioPanel);

            return body;
        }

        Border BuildRecentCard()
        {
            Border recentCard = Card(null);
            _recentCard = recentCard;
            Grid recent = new Grid { Margin = new Thickness(14.0, 12.0, 14.0, 12.0) };
            recent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            recent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            recent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            recent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            recent.Children.Add(SectionLabel("最近播放"));
            _continueButton = GhostButton("继续上次播放", delegate { LocalCmd("history_continue"); });
            _continueButton.Margin = new Thickness(0.0, 8.0, 0.0, 6.0);
            Grid.SetRow(_continueButton, 1);
            recent.Children.Add(_continueButton);
            StackPanel fault = new StackPanel();
            _faultBar = new TextBlock
            {
                Text = "", FontSize = 10.0, Foreground = Theme.Yellow,
                Margin = new Thickness(0.0, 0.0, 0.0, 6.0), Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap
            };
            fault.Children.Add(_faultBar);
            _faultRetry = GhostButton("重试播放", delegate { LocalCmd("play_retry"); });
            _faultRetry.Visibility = Visibility.Collapsed;
            fault.Children.Add(_faultRetry);
            Grid.SetRow(fault, 2);
            recent.Children.Add(fault);
            // A list row, not a button: the recent tracks read like the queue, and a click
            // anywhere on the row plays that track. The list owns the card's free height and
            // scrolls inside it.
            _recentList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row"),
                Margin = new Thickness(0.0, 4.0, 0.0, 0.0)
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_recentList, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(_recentList, ScrollBarVisibility.Disabled);
            _recentList.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (_recentList.SelectedItem is ListBoxItem item && item.Tag is string id)
                {
                    if (e.Key == Key.Enter || e.Key == Key.Space)
                    {
                        LocalCmd("history_play " + id);
                        e.Handled = true;
                    }
                    else if (e.Key == Key.Delete)
                    {
                        LocalCmd("history_remove " + id);
                        e.Handled = true;
                    }
                }
            };
            Grid.SetRow(_recentList, 3);
            recent.Children.Add(_recentList);
            recentCard.Child = recent;
            return recentCard;
        }

        /// <summary>The chart catalog is its own page, not a card under the console. Local and
        /// online charts sit in two equal columns; each list scrolls inside its card.</summary>
        FrameworkElement ManiaPage()
        {
            Grid page = new Grid();
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16.0) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            _maniaPage = page;

            Border localCard = Card(null);
            Grid local = new Grid { Margin = new Thickness(14.0, 12.0, 14.0, 12.0) };
            local.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            local.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            local.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            local.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            StackPanel localHeader = SectionLabel("Mania 谱面");
            localHeader.Margin = new Thickness(0.0, 0.0, 0.0, 6.0);
            local.Children.Add(localHeader);
            _maniaNotice = Mono("", 8.5, Theme.Muted);
            _maniaNotice.Margin = new Thickness(0.0, 0.0, 0.0, 6.0);
            Grid.SetRow(_maniaNotice, 1);
            local.Children.Add(_maniaNotice);
            StackPanel maniaActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0.0, 0.0, 0.0, 6.0)
            };
            maniaActions.Children.Add(MiniAction("扫描", "扫描本地谱面", delegate { LocalCmd("mania scan"); }));
            maniaActions.Children.Add(MiniAction("打开目录", "打开谱面目录", delegate { LocalCmd("mania folder"); }));
            Grid.SetRow(maniaActions, 2);
            local.Children.Add(maniaActions);
            _maniaList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row")
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_maniaList, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(_maniaList, ScrollBarVisibility.Disabled);
            _maniaList.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && _maniaList.SelectedItem != null)
                {
                    LocalCmd("mania info");
                    e.Handled = true;
                }
            };
            Grid.SetRow(_maniaList, 3);
            local.Children.Add(_maniaList);
            localCard.Child = local;
            page.Children.Add(localCard);

            Border onlineCard = Card(null);
            Grid online = new Grid { Margin = new Thickness(14.0, 12.0, 14.0, 12.0) };
            online.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            online.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            online.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            online.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            StackPanel onlineHeader = SectionLabel("在线谱面");
            onlineHeader.Margin = new Thickness(0.0, 0.0, 0.0, 6.0);
            online.Children.Add(onlineHeader);
            _maniaSearch = new TextBox
            {
                Style = Theme.S("Input"), FontSize = 11.0,
                Tag = "歌名、歌手或谱师", ToolTip = "歌名、歌手或谱师",
                Height = 28.0, MinHeight = 28.0,
                Margin = new Thickness(0.0, 0.0, 0.0, 6.0)
            };
            Action maniaSearch = delegate { LocalCmd("mania search " + HexText(_maniaSearch.Text ?? "")); };
            _maniaSearch.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    maniaSearch();
                }
            };
            Grid.SetRow(_maniaSearch, 1);
            online.Children.Add(_maniaSearch);
            StackPanel searchActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0.0, 0.0, 0.0, 6.0)
            };
            searchActions.Children.Add(UiComponents.ActionButton("搜索", maniaSearch, "Ghost", 24.0));
            searchActions.Children.Add(UiComponents.ActionButton("粘贴", delegate { LocalCmd("mania paste"); }, "Ghost", 24.0));
            searchActions.Children.Add(UiComponents.ActionButton("更多结果", delegate { LocalCmd("mania more"); }, "Ghost", 24.0));
            Grid.SetRow(searchActions, 2);
            online.Children.Add(searchActions);
            _maniaOnlinePanel = new StackPanel();
            ScrollViewer onlineList = new ScrollViewer
            {
                Content = _maniaOnlinePanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(onlineList, 3);
            online.Children.Add(onlineList);
            onlineCard.Child = online;
            Grid.SetColumn(onlineCard, 2);
            page.Children.Add(onlineCard);
            return page;
        }

        void RefreshRecent(UiState state)
        {
            string signature = state.ResumeTitle + "|" + state.PlaybackFault + "|" + string.Join("|", state.RecentRows)
                + "|" + I18n.CurrentLang;
            if (signature == _recentSignature)
            {
                return;
            }
            _recentSignature = signature;
            bool fault = !string.IsNullOrEmpty(state.PlaybackFault);
            _faultBar.Visibility = fault ? Visibility.Visible : Visibility.Collapsed;
            _faultBar.Text = fault ? I18n.Text("播放失败") + "：" + I18n.Text(state.PlaybackFault) : "";
            _faultRetry.Visibility = fault ? Visibility.Visible : Visibility.Collapsed;
            _continueButton.IsEnabled = !string.IsNullOrEmpty(state.ResumeTitle);
            // A fixed label: a long track title painted into the button ran past the card.
            // The title belongs in the tooltip.
            _continueButton.Content = I18n.Text("继续上次播放");
            _continueButton.ToolTip = string.IsNullOrEmpty(state.ResumeTitle) ? null : state.ResumeTitle;
            _recentList.Items.Clear();
            foreach (string row in state.RecentRows)
            {
                string[] parts = row.Split('\t');
                string id = parts.Length > 0 ? parts[0] : "";
                string text = parts.Length > 1 ? parts[1] : id;
                string artist = parts.Length > 2 ? parts[2] : "";
                StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(new TextBlock
                {
                    Text = text,
                    FontSize = I18n.Size(text, 11.5),
                    Foreground = Theme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                if (artist.Length > 0)
                {
                    words.Children.Add(new TextBlock
                    {
                        Text = artist,
                        FontSize = I18n.Size(artist, 9.5),
                        Foreground = Theme.Muted,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Tag = "raw"
                    });
                }
                Grid rowBox = new Grid { VerticalAlignment = VerticalAlignment.Center };
                rowBox.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                rowBox.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowBox.Children.Add(words);
                Button remove = new Button
                {
                    Content = "✕",
                    Style = Theme.S("Ghost"),
                    Width = 22.0,
                    MinWidth = 22.0,
                    Height = 22.0,
                    MinHeight = 22.0,
                    Padding = new Thickness(0.0),
                    FontSize = 10.0,
                    // the tooltip is composed from an I18n.Text key on every refresh; the
                    // walk must not translate the visible result as if it were a new key
                    Tag = "raw",
                    ToolTip = I18n.Text("从最近播放中移除"),
                    Margin = new Thickness(8.0, 0.0, 0.0, 0.0)
                };
                remove.Click += delegate { LocalCmd("history_remove " + id); };
                // the button's mouse-up must not also bubble into the row's play action.
                // A bubbling handler runs after ButtonBase has raised Click, so the remove
                // command fires; a Preview handler marking Handled would cancel that Click.
                remove.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) { e.Handled = true; };
                Grid.SetColumn(remove, 1);
                rowBox.Children.Add(remove);
                ListBoxItem item = new ListBoxItem
                {
                    Tag = id,
                    Content = rowBox,
                    Height = 38.0,
                    MinHeight = 38.0
                };
                item.MouseLeftButtonUp += delegate { LocalCmd("history_play " + id); };
                _recentList.Items.Add(item);
            }
        }

        void RefreshAudio(UiState state)
        {
            string signature = state.AudioPreference + "|" + state.AudioTest + "|" + state.SpatialAudio
                + "|" + string.Join("|", state.AudioDeviceRows) + "|" + I18n.CurrentLang;
            if (signature == _audioSignature)
            {
                return;
            }
            _audioSignature = signature;
            _audioPanel.Children.Clear();

            // Output device: a right-side option that cycles through the mixer and every
            // device, like the other sheet rows (label left, choice right).
            List<KeyValuePair<string, string>> options = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("default", I18n.Text("跟随系统默认"))
            };
            foreach (string row in state.AudioDeviceRows)
            {
                string[] parts = row.Split('	');
                string key = parts.Length > 0 ? parts[0] : "";
                string name = parts.Length > 1 ? parts[1] : key;
                if (!string.IsNullOrEmpty(key))
                {
                    options.Add(new KeyValuePair<string, string>(key, name));
                }
            }
            string current = string.IsNullOrEmpty(state.AudioPreference) ? "default" : state.AudioPreference;
            int index = options.FindIndex(x => x.Key == current);
            if (index < 0)
            {
                index = 0;
            }
            int chosen = index;
            Button device = new Button
            {
                Content = new TextBlock
                {
                    Text = options[chosen].Value,
                    // A fixed 12px keeps the label from jumping between an English device name
                    // (11px) and the CJK default (raised to 12 by the readability floor).
                    FontSize = 12.0,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 220.0
                },
                Style = Theme.S("Ghost"),
                Height = 28.0,
                MinHeight = 28.0,
                Padding = new Thickness(10.0, 0.0, 10.0, 0.0),
                FontSize = 11.0,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = I18n.Text("点击切换输出设备")
            };
            device.Click += delegate
            {
                int next = (chosen + 1) % options.Count;
                LocalCmd("audio_device " + (options[next].Key == "default" ? "default" : options[next].Key));
            };
            _audioPanel.Children.Add(SettingRow(I18n.Text("输出设备"), device));

            string[] labels = { "左", "右", "前", "后" };
            string[] tips = { "左声道测试", "右声道测试", "前方测试", "后方测试" };
            string[] commands = { "left", "right", "front", "back" };
            StackPanel tests = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < labels.Length; i++)
            {
                string command = commands[i];
                Button direction = new Button
                {
                    // the panel is rebuilt when the language changes (the signature carries it),
                    // so this row has to resolve its own label instead of keeping the literal
                    Content = I18n.Text(labels[i]),
                    Style = Theme.S("Ghost"),
                    Height = 26.0,
                    MinHeight = 26.0,
                    Padding = new Thickness(10.0, 0.0, 10.0, 0.0),
                    FontSize = 11.0,
                    Margin = new Thickness(0.0, 0.0, i < labels.Length - 1 ? 6.0 : 0.0, 0.0),
                    ToolTip = I18n.Text(tips[i])
                };
                direction.Click += delegate { LocalCmd("audio_test " + command); };
                tests.Children.Add(direction);
            }
            _audioPanel.Children.Add(SettingRow(I18n.Text("声道测试"), tests));

            CheckBox spatial = new CheckBox
            {
                Content = I18n.Text("启用"),
                Style = Theme.S("Tick"),
                Foreground = Theme.Ink,
                IsChecked = state.SpatialAudio != "off",
                VerticalAlignment = VerticalAlignment.Center
            };
            spatial.Click += delegate { LocalCmd("spatial " + (spatial.IsChecked == true ? "1" : "0")); };
            _audioPanel.Children.Add(SettingRow(I18n.Text("空间音频"), spatial));

            TextBlock status = Mono(I18n.Text(state.AudioTest), 11.0, Theme.Muted);
            status.VerticalAlignment = VerticalAlignment.Center;
            _audioPanel.Children.Add(SettingRow(I18n.Text("状态"), status));
        }

        void RefreshMania(UiState state)
        {
            string signature = state.ManiaNotice + "|" + state.ManiaRun + "|" + string.Join("|", state.ManiaRows)
                + "|" + string.Join("|", state.ManiaOnlineRows) + "|" + state.ManiaQuery;
            if (signature == _maniaSignature)
            {
                return;
            }
            _maniaSignature = signature;
            _maniaNotice.Text = string.IsNullOrEmpty(state.ManiaNotice)
                ? I18n.Text(state.ManiaRun) : I18n.Text(state.ManiaNotice);
            if (!string.IsNullOrEmpty(state.ManiaQuery) && _maniaSearch != null
                && _maniaSearch.Text != state.ManiaQuery && !_maniaSearch.IsFocused)
            {
                _maniaSearch.Text = state.ManiaQuery;
            }
            _maniaList.Items.Clear();
            foreach (string row in state.ManiaRows)
            {
                string[] parts = row.Split('	');
                string id = parts.Length > 0 ? parts[0] : "";
                string title = parts.Length > 1 ? parts[1] : id;
                string artist = parts.Length > 2 ? parts[2] : "";
                string difficulty = parts.Length > 3 ? parts[3] : "";
                string keys = parts.Length > 4 ? parts[4] : "";
                string notes = parts.Length > 5 ? parts[5] : "";
                StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = I18n.Size(title, 12.0),
                    Foreground = Theme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                string detail = artist
                    + (difficulty.Length > 0 ? " · " + difficulty : "")
                    + (keys.Length > 0 ? " · " + keys : "")
                    + (notes.Length > 0 ? " · " + notes : "");
                words.Children.Add(new TextBlock
                {
                    Text = detail,
                    FontSize = I18n.Size(detail, 9.5),
                    Foreground = Theme.Muted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                ListBoxItem item = new ListBoxItem
                {
                    Tag = id,
                    Content = words,
                    Height = 44.0,
                    MinHeight = 44.0,
                    ToolTip = title + " - " + detail
                };
                item.MouseLeftButtonUp += delegate { LocalCmd("mania info"); };
                _maniaList.Items.Add(item);
            }
            if (_maniaList.Items.Count == 0)
            {
                _maniaList.Items.Add(new ListBoxItem
                {
                    Content = Mono(I18n.Text("暂无结果"), 8.5, Theme.Muted),
                    IsHitTestVisible = false
                });
            }
            _maniaOnlinePanel.Children.Clear();
            foreach (string row in state.ManiaOnlineRows)
            {
                string[] parts = row.Split('\t');
                string sid = parts.Length > 0 ? parts[0] : "";
                string title = parts.Length > 1 ? parts[1] : sid;
                string artist = parts.Length > 2 ? parts[2] : "";
                string creator = parts.Length > 3 ? parts[3] : "";
                // A star cell plus the download action: the title is width-bounded, so the
                // ellipsis actually engages instead of running under the button.
                Grid line = new Grid { Margin = new Thickness(0.0, 0.0, 0.0, 4.0) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                string detail = (artist.Length > 0 ? artist : "") + (creator.Length > 0 ? " · " + creator : "");
                words.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = I18n.Size(title, 12.0),
                    Foreground = Theme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                words.Children.Add(new TextBlock
                {
                    Text = detail,
                    FontSize = I18n.Size(detail, 9.5),
                    Foreground = Theme.Muted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                words.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
                line.Children.Add(words);
                Button download = MiniAction("下载", "下载", delegate { LocalCmd("mania download " + sid); });
                // the row is rebuilt at runtime, so translate here or an English view shows 下载
                I18n.Apply(download);
                download.Margin = new Thickness(0.0);
                Grid.SetColumn(download, 1);
                line.Children.Add(download);
                _maniaOnlinePanel.Children.Add(line);
            }
            if (_maniaOnlinePanel.Children.Count == 0)
            {
                _maniaOnlinePanel.Children.Add(Mono(I18n.Text("暂无结果"), 8.5, Theme.Muted));
            }
        }

        static FrameworkElement SysSegmentRow(string label, UIElement control)
        {
            Grid row = new Grid { Margin = new Thickness(0.0, 6.0, 0.0, 0.0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92.0) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
            return row;
        }

        static TextBlock SysRow(StackPanel body, string label)
        {
            Grid row = new Grid { Margin = new Thickness(0.0, 5.0, 0.0, 0.0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92.0) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            });
            TextBlock value = new TextBlock
            {
                Text = "—",
                FontFamily = Theme.Font("Mono"),
                FontSize = 11.0,
                Foreground = Theme.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            body.Children.Add(row);
            return value;
        }

        FrameworkElement LibraryPage()
        {
            Grid page = new Grid();
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            DockPanel header = new DockPanel { Margin = new Thickness(0.0, 0.0, 0.0, 12.0), LastChildFill = false };
            StackPanel title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(SectionLabel("LIBRARY"));
            _libraryCount = Mono("0", 9.0, Theme.Muted);
            _libraryCount.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
            title.Children.Add(_libraryCount);
            TextBlock libraryHint = new TextBlock
            {
                Text = "单击歌单查看曲目",
                FontFamily = Theme.Font("Mono"),
                FontSize = 8.5,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12.0, 0.0, 0.0, 0.0),
                MaxWidth = 180.0,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            title.Children.Add(libraryHint);
            header.Children.Add(title);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal };
            _localMusicButton = GhostButton("本地音乐", delegate { SelectLibraryView("local"); });
            actions.Children.Add(_localMusicButton);
            // a two-state switch, not a button that shows the *other* state as its label
            _recommendedButton = GhostButton("推荐歌单", delegate { SelectLibraryView("recommended"); });
            actions.Children.Add(_recommendedButton);
            _myPlaylistsButton = GhostButton("我的歌单", delegate { SelectLibraryView("mine"); });
            actions.Children.Add(_myPlaylistsButton);
            actions.Children.Add(GhostButton("刷新", delegate
            {
                _engine.RefreshAccount();
                if (_showRecommended)
                {
                    _engine.LoadRecommendations();
                }
            }));
            DockPanel.SetDock(actions, Dock.Right);
            header.Children.Add(actions);
            page.Children.Add(header);

            Grid body = new Grid();
            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            // centre the grid of cards in the page, but keep each row's cards packed from
            // its left edge: WrapPanel wraps within the viewport, then centres the block
            _cards = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            scroll.Content = _cards;
            body.Children.Add(scroll);
            _libraryEmpty = new TextBlock
            {
                Text = "暂无歌单。登录后点「刷新」读取。",
                FontSize = 12.0,
                Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            body.Children.Add(_libraryEmpty);

            // browsing a playlist shows its songs here; neither the queue nor the song changes
            _libraryDetail = new Grid { Visibility = Visibility.Collapsed, Background = Theme.Ground900 };
            _libraryDetail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46.0) });
            _libraryDetail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            // one tool row: back + name on the left, search centred, action on the right,
            // with the same bottom rule the other table headers use
            Grid detailHead = new Grid
            {
                Margin = new Thickness(14.0, 0.0, 14.0, 0.0),
                Background = Theme.Ground700,
                Tag = "detailHead"
            };
            detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Button back = GhostButton("← 返回歌单", delegate
            {
                _libraryDetail.Visibility = Visibility.Collapsed;
                _libraryBrowse.Visibility = Visibility.Visible;
            });
            // the manager's Ghost style has its own padding; make the inset explicit so the
            // button never sits against the band edge
            back.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
            back.Padding = new Thickness(12.0, 0.0, 12.0, 0.0);
            StackPanel identity = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            identity.Children.Add(back);
            _detailTitle = Theme.Words("", 10.0, Theme.Muted);
            _detailTitle.Margin = new Thickness(12.0, 0.0, 0.0, 0.0);
            _detailTitle.MaxWidth = 180.0;
            _detailTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            identity.Children.Add(_detailTitle);
            detailHead.Children.Add(identity);

            // the manager's Input/Primary pair: dark field, mono placeholder, yellow action,
            // not a stock white Windows textbox with a ghost button
            StackPanel search = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _detailSearch = new TextBox
            {
                Style = Theme.S("Input"),
                Width = 220.0,
                Height = 28.0,
                MinHeight = 28.0,
                FontSize = 11.0,
                Tag = "搜索歌名或歌手",
                ToolTip = "搜索歌名或歌手"
            };
            _detailSearch.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    _detailFilter = (_detailSearch.Text ?? "").Trim();
                    _detailSignature = "";
                    Refresh();
                }
            };
            search.Children.Add(_detailSearch);
            Button searchButton = new Button
            {
                Content = "SEARCH",
                Style = Theme.S("Primary"),
                Height = 28.0,
                MinHeight = 28.0,
                FontSize = 10.0,
                Padding = new Thickness(14.0, 0.0, 14.0, 0.0),
                Margin = new Thickness(8.0, 0.0, 0.0, 0.0)
            };
            searchButton.Click += delegate
            {
                _detailFilter = (_detailSearch.Text ?? "").Trim();
                _detailSignature = "";
                Refresh();
            };
            search.Children.Add(searchButton);
            Grid.SetColumn(search, 1);
            detailHead.Children.Add(search);

            Button playAll = GhostButton("全部播放", delegate { _engine.PlayPreview(); });
            Grid.SetColumn(playAll, 2);
            detailHead.Children.Add(playAll);
            detailHead.Margin = new Thickness(0.0);
            _libraryDetail.Children.Add(new Border
            {
                Child = detailHead,
                Padding = new Thickness(14.0, 0.0, 14.0, 0.0),
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(0.0, 0.0, 0.0, 1.0)
            });

            _detailTracks = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row"),
                Margin = new Thickness(14.0, 0.0, 14.0, 10.0)
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_detailTracks, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(_detailTracks, ScrollBarVisibility.Disabled);
            Grid.SetRow(_detailTracks, 1);
            _libraryDetail.Children.Add(_detailTracks);
            body.Children.Add(_libraryDetail);

            // 本地音乐：同一 LIBRARY 页内的第三个视图。左侧文件夹列表，右侧歌曲卡片。
            _localView = new Grid { Visibility = Visibility.Collapsed, Background = Theme.Ground900 };
            _localView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220.0) });
            _localView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            // 左列：文件夹列表。首项「全部文件夹」回到聚合视图，其余项由 RefreshLocal 补齐。
            // The left card uses the same vertical inset and full outline as the right card;
            // a half-border here made the top and bottom edges disappear against the ground.
            Border folderPane = new Border
            {
                Margin = new Thickness(14.0, 10.0, 0.0, 10.0),
                Padding = new Thickness(0.0, 2.0, 0.0, 2.0),
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0)
            };
            Grid folderPaneBody = new Grid();
            folderPaneBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            folderPaneBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            DockPanel folderHead = new DockPanel
            {
                Margin = new Thickness(12.0, 12.0, 12.0, 6.0), LastChildFill = false
            };
            _localFolderText = UiComponents.MonoText("全部文件夹", 12.0);
            _localFolderCount = UiComponents.MonoText("（0）", 9.0);
            _localFolderCount.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
            folderHead.Children.Add(_localFolderText);
            folderHead.Children.Add(_localFolderCount);
            Grid.SetRow(folderHead, 0);
            folderPaneBody.Children.Add(folderHead);
            var folderScroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _localRootsPanel = new StackPanel();
            folderScroller.Content = _localRootsPanel;
            Grid.SetRow(folderScroller, 1);
            folderPaneBody.Children.Add(folderScroller);
            folderPane.Child = folderPaneBody;
            Grid.SetColumn(folderPane, 0);
            _localView.Children.Add(folderPane);

            // 右列：卡片页头承载与列表同属的操作，搜索、浏览模式、表格与翻页各占一行。
            StackPanel cardHeader = new StackPanel();
            DockPanel headLine = new DockPanel { LastChildFill = false };
            headLine.Children.Add(UiComponents.SectionLabel("本地音乐"));
            StackPanel localActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            // 一个悬停下拉：默认「选择目录」走目录选择，悬停展开「粘贴目录」，不再多占一行。
            localActions.Children.Add(UiComponents.SplitActionButton("选择目录",
                delegate { _engine.PickLocalDirectory(); }, "粘贴目录",
                delegate { LocalCmd("local_music paste_folder"); }));
            localActions.Children.Add(UiComponents.ActionButton("扫描", delegate { LocalCmd("local_music scan"); }));
            localActions.Children.Add(UiComponents.ActionButton("打开目录", delegate { LocalCmd("local_music open"); }));
            localActions.Children.Add(UiComponents.ActionButton("移除当前",
                delegate { LocalCmd("local_music remove_folder " + HexText(_engine.LocalSelectedRoot)); }));
            DockPanel.SetDock(localActions, Dock.Right);
            headLine.Children.Add(localActions);
            cardHeader.Children.Add(headLine);

            _localSearch = new TextBox
            {
                Style = Theme.S("Input"), FontSize = 11.0,
                Tag = "搜索歌名 / 歌手 / 专辑", ToolTip = "搜索歌名 / 歌手 / 专辑"
            };
            _localSearch.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    LocalCmd("local_music search " + HexText(_localSearch.Text ?? ""));
                }
            };
            FrameworkElement localSearchRow = UiComponents.InputActionRow(_localSearch,
                UiComponents.ActionButton("SEARCH",
                    delegate { LocalCmd("local_music search " + HexText(_localSearch.Text ?? "")); }, "Primary"));
            localSearchRow.Margin = new Thickness(0.0, 10.0, 0.0, 10.0);
            cardHeader.Children.Add(localSearchRow);

            StackPanel modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _localModeButtons = new[]
            {
                UiComponents.ActionButton("曲目", delegate { LocalCmd("local_music browse tracks"); }),
                UiComponents.ActionButton("歌手", delegate { LocalCmd("local_music browse artist"); }),
                UiComponents.ActionButton("专辑", delegate { LocalCmd("local_music browse album"); })
            };
            foreach (Button mode in _localModeButtons)
            {
                modes.Children.Add(mode);
            }
            cardHeader.Children.Add(modes);

            Grid list = new Grid();
            list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            list.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            Grid tableHeader = UiComponents.TableHeader("#", "TRACK", "LENGTH");
            Grid.SetRow(tableHeader, 0);
            list.Children.Add(tableHeader);
            _localTracks = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row")
            };
            ScrollViewer.SetVerticalScrollBarVisibility(_localTracks, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(_localTracks, ScrollBarVisibility.Disabled);
            Grid.SetRow(_localTracks, 1);
            list.Children.Add(_localTracks);
            _localEmpty = UiComponents.EmptyState("未找到本地音乐。\n点「扫描」建立索引，或「选择文件」添加目录。");
            Grid.SetRow(_localEmpty, 1);
            list.Children.Add(_localEmpty);

            DockPanel footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0.0, 8.0, 0.0, 0.0) };
            _localCount = UiComponents.MonoText("0 / 0", 9.0);
            _localNotice = UiComponents.MonoText("", 9.0);
            _localNotice.MaxWidth = 320.0;
            _localNotice.TextTrimming = TextTrimming.CharacterEllipsis;
            footer.Children.Add(_localCount);
            footer.Children.Add(_localNotice);

            Border localCard = UiComponents.CardWithHeaderListFooter(cardHeader, list, footer);
            localCard.Margin = new Thickness(14.0, 10.0, 14.0, 10.0);
            Grid.SetColumn(localCard, 1);
            _localView.Children.Add(localCard);
            body.Children.Add(_localView);

            _libraryBrowse = scroll;
            Grid.SetRow(body, 1);
            page.Children.Add(body);
            return page;
        }

        FrameworkElement QueuePage()
        {
            Grid page = new Grid();
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30.0) });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            DockPanel header = new DockPanel { Margin = new Thickness(0.0, 0.0, 0.0, 8.0), LastChildFill = false };
            StackPanel title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(SectionLabel("QUEUE"));
            _queueCount = Mono("0", 9.0, Theme.Muted);
            _queueCount.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
            title.Children.Add(_queueCount);
            // The match label mixes CJK with a count: use the UI font (Bahnschrift + YaHei) at a
            // legible size instead of 9px Mono, keeping the adjacent count's vertical baseline.
            _queueMatch = new TextBlock
            {
                FontFamily = Theme.Font("Ui"),
                FontSize = 10.0,
                Foreground = Theme.Yellow,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10.0, 0.0, 0.0, 0.0)
            };
            title.Children.Add(_queueMatch);
            _queueClear = TinyButton("✕", "清除筛选", delegate
            {
                _queueFilter.Text = "";
                LocalCmd("queue_filter local ");
            });
            _queueClear.Visibility = Visibility.Collapsed;
            title.Children.Add(_queueClear);
            header.Children.Add(title);
            StackPanel queueActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _queueFilter = new TextBox
            {
                Style = Theme.S("Input"), Width = 140.0, Height = 28.0, MinHeight = 28.0,
                FontSize = 11.0, Tag = "筛选队列", ToolTip = "筛选队列", Margin = new Thickness(0.0, 0.0, 6.0, 0.0)
            };
            _queueFilter.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    LocalCmd("queue_filter local " + HexText(_queueFilter.Text ?? ""));
                }
            };
            queueActions.Children.Add(_queueFilter);
            Button locate = GhostButton("定位当前", delegate
            {
                LocalCmd("queue_locate local");
                LocateQueue();
            });
            locate.Height = 28.0;
            locate.MinHeight = 28.0;
            locate.Margin = new Thickness(0.0, 0.0, 6.0, 0.0);
            queueActions.Children.Add(locate);
            Button playAll = GhostButton("播放全部", delegate { _engine.Play(0); });
            playAll.Height = 28.0;
            playAll.MinHeight = 28.0;
            playAll.Margin = new Thickness(0.0);
            queueActions.Children.Add(playAll);
            _stopButton = GhostButton("STOP", delegate { _engine.StopPlayback(); });
            // translate from the literal once, keeping it as the element's raw key
            I18n.Apply(_stopButton);
            _stopButton.Height = 28.0;
            _stopButton.MinHeight = 28.0;
            _stopButton.Margin = new Thickness(6.0, 0.0, 0.0, 0.0);
            queueActions.Children.Add(_stopButton);
            DockPanel.SetDock(queueActions, Dock.Right);
            header.Children.Add(queueActions);
            page.Children.Add(header);

            Grid tableHeader = UiComponents.TableHeader("#", "TRACK", "LENGTH", "EDIT");
            Grid.SetRow(tableHeader, 1);
            page.Children.Add(tableHeader);

            Grid body = new Grid();
            _queue = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row")
            };
            body.Children.Add(_queue);
            _queueEmpty = new TextBlock
            {
                Text = "队列为空。从音乐库选一张歌单，或搜索一首歌。",
                FontSize = 12.0,
                Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            body.Children.Add(_queueEmpty);
            Grid.SetRow(body, 2);
            page.Children.Add(body);
            return page;
        }

        FrameworkElement SearchPage()
        {
            Grid page = new Grid();
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24.0) });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30.0) });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            Grid bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _search = new TextBox
            {
                Style = Theme.S("Input"),
                Height = 40.0,
                MinHeight = 40.0,
                FontSize = 14.0,
                Tag = "输入歌名或歌手，回车搜索",
                Margin = new Thickness(0.0, 0.0, 10.0, 0.0)
            };
            _search.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    _engine.Search(_search.Text);
                }
            };
            bar.Children.Add(_search);
            // 搜索源切换：两个同高按钮，高亮取自 Snapshot.SearchSource，与本地音乐的模式按钮同一套样式。
            StackPanel sourcePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0.0, 0.0, 10.0, 0.0) };
            _searchSourceButtons = new[]
            {
                UiComponents.ActionButton("网易云", delegate { _engine.SetSearchSource("netease"); }, "Ghost", 40.0),
                UiComponents.ActionButton("酷狗", delegate { _engine.SetSearchSource("kugou"); }, "Ghost", 40.0)
            };
            foreach (Button sourceButton in _searchSourceButtons)
            {
                sourceButton.ToolTip = "切换搜索源（网易云 / 酷狗）";
                sourcePanel.Children.Add(sourceButton);
            }
            Grid.SetColumn(sourcePanel, 1);
            bar.Children.Add(sourcePanel);
            // 搜索与「粘贴并搜索」共用一个悬停分裂按钮，回车仍走同一处搜索入口。
            FrameworkElement go = UiComponents.SplitActionButton("SEARCH", delegate { _engine.Search(_search.Text); }, "粘贴并搜索", delegate { _engine.SearchClipboard(); }, 40.0);
            Grid.SetColumn(go, 2);
            bar.Children.Add(go);
            page.Children.Add(bar);

            _searchHint = new TextBlock
            {
                Text = "输入关键词后回车；结果会按歌曲列出。",
                FontSize = I18n.Size("输入关键词后回车；结果会按歌曲列出。", 11.0),
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(_searchHint, 1);
            page.Children.Add(_searchHint);

            Grid tableHeader = UiComponents.TableHeader("#", "TRACK", "LENGTH", "QUEUE");
            Grid.SetRow(tableHeader, 2);
            page.Children.Add(tableHeader);

            Grid body = new Grid();
            _results = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row")
            };
            _results.AddHandler(ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(SearchScrollChanged));
            body.Children.Add(_results);
            _searchEmpty = new TextBlock
            {
                Text = "输入关键词，结果会按歌曲列出。",
                FontSize = 12.0,
                Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            body.Children.Add(_searchEmpty);
            Grid.SetRow(body, 3);
            page.Children.Add(body);
            return page;
        }

        FrameworkElement RadioPage()
        {
            Grid page = new Grid();
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            DockPanel header = new DockPanel { Margin = new Thickness(0.0, 0.0, 0.0, 16.0), LastChildFill = false };
            header.Children.Add(SectionLabel("RADIO / PODCAST"));

            // Two explicit 28px rows instead of one WrapPanel: every input and button keeps the
            // same height, baseline and 8px gap, and the head can never reflow into three lines.
            StackPanel actions = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center
            };

            _radioSearch = new TextBox
            {
                Style = Theme.S("Input"),
                Tag = "搜索电台",
                ToolTip = "按名称搜索电台，回车执行",
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _radioSearch.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    _engine.RadioSearch(_radioSearch.Text);
                }
            };
            _radioSearchButton = UiComponents.SplitActionButton("搜索电台",
                delegate { _engine.RadioSearch(_radioSearch.Text); }, "粘贴电台",
                delegate { _engine.RadioClipboard(); });
            Button refresh = GhostButton("刷新电台", delegate { _engine.RadioDirectory(); });
            FrameworkElement radioRow = UiComponents.InputActionRow(_radioSearch, _radioSearchButton, refresh);
            radioRow.Width = 520.0;
            radioRow.Margin = new Thickness(0.0, 0.0, 0.0, 8.0);
            actions.Children.Add(radioRow);

            _podcastFilter = new TextBox
            {
                Style = Theme.S("Input"),
                Tag = "筛选播客节目",
                ToolTip = "筛选当前播客节目，回车执行",
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _podcastFilter.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    _engine.PodcastFilter(_podcastFilter.Text);
                }
            };
            _podcastFilterButton = UiComponents.SplitActionButton("筛选",
                delegate { _engine.PodcastFilter(_podcastFilter.Text); }, "粘贴筛选",
                delegate { _engine.PodcastFilterClipboard(); });
            FrameworkElement filterRow = UiComponents.InputActionRow(_podcastFilter, _podcastFilterButton);
            filterRow.Width = 520.0;
            actions.Children.Add(filterRow);

            DockPanel.SetDock(actions, Dock.Right);
            header.Children.Add(actions);
            page.Children.Add(header);

            Grid body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300.0) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16.0) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            Border channelsCard = Card(null);
            Grid channelsInner = new Grid();
            channelsInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32.0) });
            channelsInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            channelsInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28.0) });
            Border channelsHead = new Border { Padding = new Thickness(14.0, 0.0, 14.0, 0.0), BorderBrush = Theme.Grid, BorderThickness = new Thickness(0.0, 0.0, 0.0, 1.0) };
            var channelsLabel = new TextBlock
            {
                Text = "CHANNELS",
                FontFamily = Theme.Font("Mono"),
                FontSize = I18n.Size(I18n.Text("CHANNELS"), 8.5),
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            I18n.Apply(channelsLabel);
            channelsHead.Child = channelsLabel;
            channelsInner.Children.Add(channelsHead);

            Grid channelsBody = new Grid();
            _channels = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row"),
                Margin = new Thickness(2.0, 4.0, 2.0, 4.0)
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_channels, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(_channels, ScrollBarVisibility.Auto);
            _channels.SelectionChanged += delegate
            {
                if (_suppressRadio || _channels.SelectedItem is not ListBoxItem item || item.Tag is not int index)
                {
                    return;
                }
                UiState state = _engine.Snapshot();
                if (index >= 0 && index < state.Radios.Count)
                {
                    RadioChannel channel = state.Radios[index];
                    if (channel.Id != _podcastId)
                    {
                        _podcastId = channel.Id;
                        _engine.Podcast(channel.Id);
                    }
                }
            };
            _channels.MouseDoubleClick += delegate
            {
                if (_channels.SelectedItem is ListBoxItem item && item.Tag is int index)
                {
                    UiState state = _engine.Snapshot();
                    if (index >= 0 && index < state.Radios.Count)
                    {
                        _engine.RadioPlay(state.Radios[index]);
                    }
                }
            };
            channelsBody.Children.Add(_channels);
            _channelEmpty = new TextBlock
            {
                Text = "点「刷新电台」获取频道。",
                FontSize = 11.0,
                Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false
            };
            channelsBody.Children.Add(_channelEmpty);
            Grid.SetRow(channelsBody, 1);
            channelsInner.Children.Add(channelsBody);
            _channelMore = MoreButton("更多频道", delegate { _engine.RadioMore(null); });
            Grid.SetRow(_channelMore, 2);
            channelsInner.Children.Add(_channelMore);
            channelsCard.Child = channelsInner;
            body.Children.Add(channelsCard);

            Border episodesCard = Card(null);
            Grid episodesInner = new Grid();
            episodesInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32.0) });
            episodesInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            episodesInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28.0) });
            Border episodesHead = new Border { Padding = new Thickness(14.0, 0.0, 14.0, 0.0), BorderBrush = Theme.Grid, BorderThickness = new Thickness(0.0, 0.0, 0.0, 1.0) };
            DockPanel episodesBar = new DockPanel { LastChildFill = false };
            // Sort intent lives in the card head it reorders. ActionButton's 28px height and
            // 8px right margin keep this line on the same baseline as the other action bars.
            StackPanel sortActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(sortActions, Dock.Right);
            _radioTimeSort = UiComponents.ActionButton("时间 ↑", delegate { _engine.SetPodcastSort("time"); });
            _radioTimeSort.Padding = new Thickness(10.0, 0.0, 10.0, 0.0);
            _radioTimeSort.FontSize = I18n.Size("时间 ↑", 10.0);
            _radioTimeSort.MinWidth = 52.0;
            sortActions.Children.Add(_radioTimeSort);
            _radioTitleSort = UiComponents.ActionButton("标题 ↑", delegate { _engine.SetPodcastSort("title"); });
            _radioTitleSort.Padding = new Thickness(10.0, 0.0, 10.0, 0.0);
            _radioTitleSort.FontSize = I18n.Size("标题 ↑", 10.0);
            _radioTitleSort.MinWidth = 52.0;
            sortActions.Children.Add(_radioTitleSort);
            episodesBar.Children.Add(sortActions);
            var episodesLabel = new TextBlock
            {
                Text = "EPISODES",
                FontFamily = Theme.Font("Mono"),
                FontSize = I18n.Size(I18n.Text("EPISODES"), 8.5),
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            I18n.Apply(episodesLabel);
            episodesBar.Children.Add(episodesLabel);
            _episodeTitle = new TextBlock
            {
                Text = "",
                FontSize = I18n.Size("期", 10.0),
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(12.0, 0.0, 0.0, 0.0)
            };
            episodesBar.Children.Add(_episodeTitle);
            episodesHead.Child = episodesBar;
            episodesInner.Children.Add(episodesHead);

            Grid episodesBody = new Grid();
            _episodes = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row"),
                Margin = new Thickness(2.0, 4.0, 2.0, 4.0)
            };
            _episodes.AddHandler(ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(EpisodeScrollChanged));
            episodesBody.Children.Add(_episodes);
            _episodeEmpty = new TextBlock
            {
                Text = "选择左侧频道查看节目。",
                FontSize = 12.0,
                Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            episodesBody.Children.Add(_episodeEmpty);
            Grid.SetRow(episodesBody, 1);
            episodesInner.Children.Add(episodesBody);
            // Row 2 stays empty: the Engine loads and sorts the full list, so there is no
            // further page to offer through a more-episodes control.
            episodesCard.Child = episodesInner;
            Grid.SetColumn(episodesCard, 2);
            body.Children.Add(episodesCard);

            Grid.SetRow(body, 1);
            page.Children.Add(body);
            return page;
        }

        /// <summary>The whole lyric sheet beside the current line: click a row to seek there, and
        /// the button repeats the line being sung so it can be heard again.</summary>
        FrameworkElement BuildLyricSheet()
        {
            Border card = Card(null);
            // column gap on the left, breathing room on all four sides of the sheet
            card.Margin = new Thickness(16.0, 0.0, 0.0, 0.0);
            card.Padding = new Thickness(12.0, 10.0, 12.0, 10.0);
            card.VerticalAlignment = VerticalAlignment.Stretch;
            Grid inner = new Grid();
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26.0) });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            // no heading: the in-game sheet already owns the title, and the rows speak for themselves
            DockPanel head = new DockPanel { LastChildFill = false, Margin = new Thickness(0.0) };
            Button bigger = new Button
            {
                Content = "+",
                Style = Theme.S("Ghost"),
                Width = 22.0,
                Height = 20.0,
                MinHeight = 20.0,
                Padding = new Thickness(0.0),
                FontSize = 12.0,
                Margin = new Thickness(0.0, 0.0, 6.0, 0.0),
                ToolTip = "放大歌词"
            };
            bigger.Click += delegate { ChangeLyricFont(0.15); };
            DockPanel.SetDock(bigger, Dock.Right);
            head.Children.Add(bigger);

            Button smaller = new Button
            {
                Content = "−",
                Style = Theme.S("Ghost"),
                Width = 22.0,
                Height = 20.0,
                MinHeight = 20.0,
                Padding = new Thickness(0.0),
                FontSize = 12.0,
                Margin = new Thickness(0.0, 0.0, 4.0, 0.0),
                ToolTip = "缩小歌词"
            };
            smaller.Click += delegate { ChangeLyricFont(-0.15); };
            DockPanel.SetDock(smaller, Dock.Right);
            head.Children.Add(smaller);
            inner.Children.Add(head);

            _lyricSheet = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row"),
                Margin = new Thickness(0.0, 6.0, 0.0, 0.0)
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_lyricSheet, ScrollBarVisibility.Disabled);
            _lyricSheet.MouseLeftButtonUp += delegate
            {
                if (_lyricSheet.SelectedItem is ListBoxItem item && item.Tag is double at)
                {
                    _engine.Seek(at);
                }
            };
            Grid.SetRow(_lyricSheet, 1);
            inner.Children.Add(_lyricSheet);
            card.Child = inner;
            return card;
        }

        void RefreshLyricSheet(UiState state)
        {
            string signature = state.LyricRows.Count + "|" + state.Title
                + "|" + (state.LyricRows.Count > 0 ? state.LyricRows[0].Text : "");
            bool switched = !string.Equals(_lyricSheetTitle, state.Title, StringComparison.Ordinal);
            if (signature != _lyricSheetSignature)
            {
                _lyricSheetSignature = signature;
                _lyricSheetTitle = state.Title;
                _lyricSheet.Items.Clear();
                foreach (LyricLine line in state.LyricRows)
                {
                    Grid row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46.0) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                    TextBlock at = Mono(Util.FormatTime(line.At), 10.0, Theme.Muted);
                    at.VerticalAlignment = VerticalAlignment.Top;
                    at.Margin = new Thickness(0.0, 5.0, 0.0, 0.0);
                    row.Children.Add(at);

                    StackPanel words = new StackPanel();
                    TextBlock text = new TextBlock
                    {
                        Text = line.Text,
                        FontSize = 15.0 * _lyricFontScale,
                        Foreground = Theme.Muted,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Margin = new Thickness(0.0, 2.0, 0.0, 0.0)
                    };
                    words.Children.Add(text);
                    TextBlock translation = new TextBlock
                    {
                        Text = line.Translation ?? "",
                        FontSize = 12.5 * _lyricFontScale,
                        Foreground = Theme.Muted,
                        Opacity = 0.78,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Visibility = string.IsNullOrEmpty(line.Translation) ? Visibility.Collapsed : Visibility.Visible,
                        Margin = new Thickness(0.0, 4.0, 0.0, 2.0)
                    };
                    words.Children.Add(translation);
                    Grid.SetColumn(words, 1);
                    row.Children.Add(words);
                    row.Background = Brushes.Transparent;
                    row.Tag = new TextBlock[] { at, text, translation };
                    _lyricSheet.Items.Add(ReadyRow(new ListBoxItem
                    {
                        Tag = line.At,
                        Content = row,
                        Padding = new Thickness(0.0, 5.0, 0.0, 5.0)
                    }));
                }
                for (int i = 0; i < LyricPad; i++)
                {
                    _lyricSheet.Items.Add(BlankLyricRow());
                }
                _lyricShown = -1;
                _lyricRebuilt = true;
            }
            int current = state.LyricIndex;
            if (current != _lyricShown || _lyricRebuilt)
            {
                _lyricShown = current;
                _lyricRebuilt = false;
                for (int i = 0; i < _lyricSheet.Items.Count; i++)
                {
                    if (_lyricSheet.Items[i] is not ListBoxItem item || item.Content is not Grid row)
                    {
                        continue;
                    }
                    bool active = i == current;
                    row.Background = active ? Theme.Ground900 : Brushes.Transparent;
                    if (row.Tag is TextBlock[] blocks)
                    {
                        blocks[0].Foreground = active ? Theme.Yellow : Theme.Muted;
                        blocks[0].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                        blocks[1].Foreground = active ? Theme.Yellow : Theme.Muted;
                        blocks[1].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                        blocks[1].FontSize = (active ? 20.0 : 15.0) * _lyricFontScale;
                        blocks[2].Foreground = active ? Theme.Yellow : Theme.Muted;
                        blocks[2].FontSize = (active ? 14.0 : 12.5) * _lyricFontScale;
                    }
                }
                // A new song opens at its first line. The position the plugin publishes just
                // after a skip is still the outgoing stream's, so the first index of the new
                // sheet can already be its last line; centring on it parked the panel at the
                // bottom. From the next line on the sheet follows the sung one as usual.
                CenterLyric(switched ? -1 : current);
            }
        }

        static readonly string LyricFontFile = Path.Combine(Util.Root, "ncm_lyric_fontsize.txt");

        static double LoadLyricFontScale()
        {
            double value;
            string text = Util.ReadText(LyricFontFile);
            return (text != null && double.TryParse(text.Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out value) && value >= 0.7 && value <= 2.0) ? value : 1.0;
        }

        void ChangeLyricFont(double delta)
        {
            _lyricFontScale = Math.Max(0.7, Math.Min(2.0, Math.Round(_lyricFontScale + delta, 2)));
            Util.AtomicWrite(LyricFontFile, _lyricFontScale.ToString("0.00", CultureInfo.InvariantCulture));
            // force a rebuild so every row picks up the new size immediately
            _lyricSheetSignature = "";
            _lyricShown = -1;
        }

        static ListBoxItem BlankLyricRow()
        {
            return new ListBoxItem
            {
                Content = new TextBlock { Text = "", Height = 26.0 },
                IsHitTestVisible = false,
                Focusable = false
            };
        }

        /// <summary>Keep the sung line at the middle of the viewport instead of letting
        /// ScrollIntoView park it against the bottom edge.</summary>
        /// <summary>
        /// The ListBox scrolls in logical units: ExtentHeight is the number of rows and
        /// ViewportHeight the number of visible rows, not pixels. Scrolling to the current
        /// row minus half a viewport keeps it in the middle even at the start or end of a
        /// song, because there are blank rows on both sides.
        /// </summary>
        void CenterLyric(int index)
        {
            ScrollViewer viewer = FindScrollViewer(_lyricSheet);
            if (viewer == null)
            {
                return;
            }
            // no sung line yet: park the sheet at the top, never inherit the previous
            // song's scroll offset (which used to leave the first lines below the fold)
            if (index < 0)
            {
                viewer.ScrollToVerticalOffset(0.0);
                return;
            }
            if (index >= _lyricSheet.Items.Count)
            {
                // an index from a longer sheet: park at the top instead of leaving whatever
                // depth the previous song had, which the shorter sheet would clamp to its end
                viewer.ScrollToVerticalOffset(0.0);
                return;
            }
            double rows = viewer.ViewportHeight > 0.0 ? viewer.ViewportHeight : 11.0;
            viewer.ScrollToVerticalOffset(Math.Max(0.0, index - rows / 2.0 + 0.5));
        }

        static ScrollViewer FindScrollViewer(DependencyObject node)
        {
            if (node is ScrollViewer viewer)
            {
                return viewer;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                ScrollViewer found = FindScrollViewer(VisualTreeHelper.GetChild(node, i));
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        // ---------------------------------------------------------------- settings sheet

        Grid BuildSettingsSheet()
        {
            Grid overlay = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(0xA8, 0, 0, 0)),
                Visibility = Visibility.Collapsed
            };
            overlay.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.OriginalSource == overlay)
                {
                    CloseSheet();
                }
            };

            _sheet = new Border
            {
                Width = 480.0,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0, 0.0, 0.0, 0.0)
            };
            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _sheetScroll = scroll;
            StackPanel body = new StackPanel { Margin = new Thickness(22.0, 18.0, 22.0, 22.0) };

            DockPanel header = new DockPanel { LastChildFill = false, Margin = new Thickness(0.0, 0.0, 0.0, 4.0) };
            header.Children.Add(SectionLabel("SETTINGS"));
            Button close = new Button
            {
                Content = "×",
                Style = Theme.S("Ghost"),
                BorderThickness = new Thickness(0.0),
                Width = 32.0,
                Height = 32.0,
                MinHeight = 32.0,
                Padding = new Thickness(0.0),
                FontSize = 18.0,
                ToolTip = "关闭"
            };
            close.Click += delegate { CloseSheet(); };
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
            body.Children.Add(header);
            body.Children.Add(new TextBlock
            {
                Text = "设置",
                FontSize = 22.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Ink,
                Margin = new Thickness(0.0, 2.0, 0.0, 4.0)
            });

            UiState initial = _engine.Snapshot();
            body.Children.Add(BuildSystemSection(initial));
            body.Children.Add(SheetSection("LYRICS"));
            _automixTick = new CheckBox { Content = "无缝顺播", Style = Theme.S("Tick"), Foreground = Theme.Ink, IsChecked = initial.Automix };
            _automixTick.Click += delegate { _engine.SetAutomix(_automixTick.IsChecked == true); };
            body.Children.Add(SettingRow("顺播", _automixTick));
            _lyricOffsetText = new TextBlock
            {
                FontFamily = Theme.Font("Mono"),
                FontSize = 11.0,
                Foreground = Theme.Ink,
                VerticalAlignment = VerticalAlignment.Center
            };
            StackPanel offsetRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            offsetRow.Children.Add(UiComponents.ActionButton("−100", delegate { SetLyricOffset(-100); }));
            offsetRow.Children.Add(UiComponents.ActionButton("+100", delegate { SetLyricOffset(100); }));
            offsetRow.Children.Add(UiComponents.ActionButton("重置偏移", delegate { SetLyricOffset(0); }));
            body.Children.Add(SettingRow("歌词同步", offsetRow));
            StackPanel auditionRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            auditionRow.Children.Add(UiComponents.ActionButton("试听本句", delegate { AuditionCurrentLyric(); }));
            auditionRow.Children.Add(UiComponents.ActionButton("停止试听", delegate { _engine.StopAudition(); }));
            body.Children.Add(SettingRow("试听", auditionRow));
            body.Children.Add(new TextBlock
            {
                // the raw key, not I18n.Text: pre-translating makes the visible value the
                // element's recorded source, and a later switch can never find the key again
                Text = "偏移说明",
                FontSize = 10.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(92.0, 0.0, 0.0, 6.0)
            });
            body.Children.Add(SettingRow("当前偏移", _lyricOffsetText));
            // F7's translation switch lives in the game's appearance file, not in the plugin's
            // own lyrics state. The label says it plainly: the mod only reads it when re-enabled.
            _translationTick = new CheckBox
            {
                Content = "游戏内译文（重新启用模组后生效）",
                Style = Theme.S("Tick"),
                Foreground = Theme.Ink,
                IsChecked = _engine.TranslationEnabled
            };
            _translationTick.Click += delegate { _engine.SetTranslation(_translationTick.IsChecked == true); };
            body.Children.Add(SettingRow("译文", _translationTick));

            // Opt-in online lyric matching for the plugin's own playback and for SMTC follow
            // when the external player publishes no lyric text. Raw literals are bilingual keys, not pre-translated text.
            _onlineLyricTick = new CheckBox
            {
                Content = "开启联网补词（QQ 音乐 / LRCLIB）",
                Style = Theme.S("Tick"),
                Foreground = Theme.Ink,
                IsChecked = _engine.OnlineLyricMatch
            };
            _onlineLyricTick.Click += delegate { _engine.SetOnlineLyricMatch(_onlineLyricTick.IsChecked == true); };
            body.Children.Add(SettingRow("联网补词", _onlineLyricTick));
            body.Children.Add(new TextBlock
            {
                Text = "联网补词说明",
                FontSize = 10.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(92.0, 0.0, 0.0, 6.0)
            });

            _languageMode = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (string mode in new[] { I18n.Follow, I18n.Chinese, I18n.English })
            {
                string captured = mode;
                Button option = GhostButton(
                    mode == I18n.Follow ? "跟随 HD2QD" : (mode == I18n.Chinese ? "强制中文" : "强制 English"),
                    delegate
                    {
                        I18n.Mode = captured;
                        MarkLanguageMode();
                        ApplyLanguage();
                        Refresh();
                    });
                option.Tag = mode;
                _languageMode.Children.Add(option);
            }
            MarkLanguageMode();
            body.Children.Add(SettingRow("语言", _languageMode));

            body.Children.Add(SheetSection("DECODER"));
            // Two rows with explicit meaning: the first says which decoder actually decodes,
            // the second only configures the ffmpeg fallback. Previously one row was labelled
            // "FFmpeg" while showing "系统 · Media Foundation" with a picker — unreadable.
            _decoderActive = new TextBlock
            {
                FontSize = 12.0,
                Foreground = Theme.Ink,
                VerticalAlignment = VerticalAlignment.Center
            };
            body.Children.Add(SettingRow("当前解码器", _decoderActive));
            StackPanel ffmpegRow = new StackPanel { Orientation = Orientation.Horizontal };
            _ffmpeg = new TextBlock
            {
                FontFamily = Theme.Font("Mono"),
                FontSize = 10.0,
                Foreground = Theme.Muted,
                // A fixed width keeps the picker button inside the sheet; long paths wrap
                // and grow the row instead of pushing the button out of the container.
                Width = 250.0,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0.0, 0.0, 10.0, 0.0)
            };
            ffmpegRow.Children.Add(_ffmpeg);
            Button pick = GhostButton("选择…", delegate
            {
                Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "选择 ffmpeg.exe",
                    Filter = "ffmpeg.exe|ffmpeg.exe|可执行文件|*.exe"
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                {
                    _engine.SetFfmpeg(dialog.FileName);
                    Refresh();
                }
            });
            pick.MinHeight = 30.0;
            pick.Height = 30.0;
            pick.Width = 72.0;
            ffmpegRow.Children.Add(pick);
            Grid ffmpegSetting = (Grid)SettingRow("FFmpeg 备用", ffmpegRow);
            _ffmpegLabel = (TextBlock)ffmpegSetting.Children[0];
            body.Children.Add(ffmpegSetting);

            body.Children.Add(SheetSection("ACCOUNT"));
            _sheetAccount = new TextBlock
            {
                Text = "未登录",
                FontSize = 13.0,
                Foreground = Theme.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0.0, 0.0, 0.0, 8.0)
            };
            body.Children.Add(_sheetAccount);
            StackPanel accountActions = new StackPanel { Orientation = Orientation.Horizontal };
            accountActions.Children.Add(GhostButton("登录 / 切换", delegate { OpenLogin(); }));
            accountActions.Children.Add(GhostButton("刷新账号", delegate { _engine.RefreshAccount(); }));
            body.Children.Add(accountActions);
            _sheetLock = new TextBlock
            {
                Text = "",
                FontSize = 11.0,
                Foreground = Theme.Yellow,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
            };
            body.Children.Add(_sheetLock);

            body.Children.Add(SheetSection("DIAGNOSTICS"));
            _diagnosticsText = new TextBlock
            {
                FontFamily = Theme.Font("Mono"),
                FontSize = 10.0,
                Foreground = Theme.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0.0, 4.0, 0.0, 8.0)
            };
            StackPanel diagnosticsRow = new StackPanel { Orientation = Orientation.Horizontal };
            diagnosticsRow.Children.Add(UiComponents.ActionButton("连接诊断", delegate { RefreshDiagnostics(); }));
            diagnosticsRow.Children.Add(UiComponents.ActionButton("导出诊断", delegate
            {
                _engine.ExportDiagnostics();
                RefreshDiagnostics();
            }));
            body.Children.Add(diagnosticsRow);
            body.Children.Add(_diagnosticsText);

            _aboutSection = SheetSection("ABOUT");
            body.Children.Add(_aboutSection);
            body.Children.Add(new TextBlock
            {
                Text = "原版作者：127_MU@BiliBili。本项目仅是对其 HD2 Music Mod 与网易云在线助手的移植与优化，不包含模组文件。游戏内显示歌词需要同作者的 HD2 Music Mod，请到 127_MU@BiliBili 个人主页或原模块网盘获取。",
                FontSize = 11.5,
                Foreground = Theme.Muted,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18.0
            });
            StackPanel links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0.0, 10.0, 0.0, 0.0) };
            links.Children.Add(GhostButton("原作者主页", delegate { OpenUrl("https://space.bilibili.com/283469182"); }));
            _modCloudButton = GhostButton("原模块网盘", delegate { OpenUrl("https://yun.139.com/shareweb/#/w/i/2yA8K4Bpnhqck"); });
            links.Children.Add(_modCloudButton);
            links.Children.Add(GhostButton("本项目仓库", delegate { OpenUrl("https://github.com/ahe-meow/hd2qd-hd2music"); }));
            body.Children.Add(links);
            // Three parts, each with its own key: the composed string was not a dictionary
            // entry, so a language switch left the decoder name in the construction language.
            StackPanel footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0.0, 12.0, 0.0, 0.0)
            };
            footer.Children.Add(FooterPart("HD2QD.HD2Music " + typeof(Plugin).Assembly.GetName().Version.ToString(3) + " · "));
            footer.Children.Add(FooterPart(PcmSource.MfAvailable ? "系统解码器 Media Foundation" : "外置解码器"));
            footer.Children.Add(FooterPart(" · MIT"));
            body.Children.Add(footer);

            scroll.Content = body;
            _sheet.Child = scroll;
            overlay.Children.Add(_sheet);
            return overlay;
        }

        /// <summary>One part of the sheet footer. Kept apart so each part is its own
        /// dictionary key instead of a composed string no language file can map.</summary>
        static TextBlock FooterPart(string text) => new TextBlock
        {
            Text = text,
            FontFamily = Theme.Font("Mono"),
            FontSize = 9.0,
            Foreground = Theme.Muted,
            VerticalAlignment = VerticalAlignment.Center
        };

        static FrameworkElement SheetSection(string text)
        {
            StackPanel section = new StackPanel { Margin = new Thickness(0.0, 20.0, 0.0, 6.0) };
            section.Children.Add(new Border
            {
                Height = 1.0,
                Background = Theme.Grid,
                Margin = new Thickness(0.0, 0.0, 0.0, 8.0)
            });
            section.Children.Add(SectionLabel(text));
            return section;
        }

        static FrameworkElement SettingRow(string label, UIElement control)
        {
            Grid row = new Grid { Margin = new Thickness(0.0, 5.0, 0.0, 5.0), MinHeight = 28.0 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92.0) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (control is FrameworkElement element)
            {
                element.VerticalAlignment = VerticalAlignment.Center;
            }
            if (control is CheckBox check)
            {
                // The Tick template draws a 20px box; stretch it to the row so the box and its
                // label share one centre with the 12px row label.
                check.Height = 28.0;
                check.VerticalContentAlignment = VerticalAlignment.Center;
            }
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
            return row;
        }

        sealed class Segment
        {
            public string Value;
            public string Raw;
            public Button Button;
            public TextBlock Label;
        }

        FrameworkElement SegmentRow(string[] values, Func<string, string> label, List<Segment> store, Action<string> choose, bool compact = false)
        {
            Panel row;
            Grid grid = null;
            if (compact)
            {
                grid = new Grid();
                for (int i = 0; i < values.Length; i++)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                }
                row = grid;
            }
            else
            {
                row = new StackPanel { Orientation = Orientation.Horizontal };
            }
            for (int i = 0; i < values.Length; i++)
            {
                string raw = label(values[i]);
                // One stable size that also satisfies the 12px CJK floor: the same chip shows
                // Chinese after a language switch, so sizing from "Hi-Res" (ASCII) and then
                // rendering "高解析" would resize it. The Viewbox scales a long English label
                // down instead; the chip's font size never changes with the language.
                double chipSize = I18n.Size(I18n.Text(raw), 12.0);
                TextBlock caption = new TextBlock
                {
                    Text = raw,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center,
                    ToolTip = new ToolTip { Style = Theme.TipStyle, Content = raw },
                    FontSize = chipSize
                };
                Button button = new Button
                {
                    // A Viewbox keeps a longer translation (LOSSLESS, 单曲循环) inside its
                    // equal column instead of painting past the card edge.
                    Content = compact
                        ? (object)new Viewbox
                        {
                            Child = caption,
                            Stretch = Stretch.Uniform,
                            StretchDirection = StretchDirection.DownOnly,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                        : caption,
                    Style = Theme.S("Ghost"),
                    Height = compact ? 26.0 : 30.0,
                    MinHeight = compact ? 26.0 : 30.0,
                    Padding = new Thickness(compact ? 4.0 : 8.0, 0.0, compact ? 4.0 : 8.0, 0.0),
                    FontSize = chipSize,
                    Margin = new Thickness(0.0, 0.0,
                        compact ? (i == values.Length - 1 ? 0.0 : 2.0) : 6.0, 0.0),
                    HorizontalAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Left
                };
                string chosen = values[i];
                button.Click += delegate
                {
                    try
                    {
                        choose(chosen);
                        Refresh();
                    }
                    catch
                    {
                    }
                };
                if (compact)
                {
                    Grid.SetColumn(button, i);
                }
                store.Add(new Segment { Value = chosen, Raw = raw, Button = button, Label = caption });
                row.Children.Add(button);
            }
            return row;
        }

        static void MarkSegments(List<Segment> segments, string value)
        {
            foreach (Segment segment in segments)
            {
                if (segment.Label != null)
                {
                    segment.Label.Text = I18n.Text(segment.Raw);
                    if (segment.Label.ToolTip is ToolTip tip)
                    {
                        tip.Content = segment.Label.Text;
                    }
                }
                if (segment.Value == value)
                {
                    segment.Button.Background = Theme.Yellow;
                    segment.Button.Foreground = Theme.TapeInk;
                    segment.Button.BorderBrush = Theme.Yellow;
                }
                else
                {
                    segment.Button.ClearValue(Control.BackgroundProperty);
                    segment.Button.ClearValue(Control.ForegroundProperty);
                    segment.Button.ClearValue(Control.BorderBrushProperty);
                }
            }
        }

        void OpenSheet()
        {
            _overlay.Visibility = Visibility.Visible;
            Refresh();
            TranslateWhenLaidOut(_overlay);
        }

        void CloseSheet()
        {
            _overlay.Visibility = Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- page switching

        void ShowPage(string page)
        {
            _page = page;
            NavRail.Select(page);
            for (int i = 0; i < _tabs.Count && i < _pages.Children.Count; i++)
            {
                _pages.Children[i].Visibility = _tabs[i] == page ? Visibility.Visible : Visibility.Collapsed;
            }
            if (page == "library")
            {
                UiState state = _engine.Snapshot();
                if (state.Lists.Count == 0 && _engine.Api != null)
                {
                    _engine.RefreshAccount();
                }
                _engine.SetVisiblePlaylists(state.Lists.Take(12).Select(p => p.Id).ToList());
            }
            else
            {
                _engine.SetVisiblePlaylists(null);
            }
            if (page == "search")
            {
                _search.Focus();
            }
            if (page == "radio")
            {
                UiState state = _engine.Snapshot();
                if (state.Radios.Count == 0 && _engine.Api != null)
                {
                    _engine.RadioDirectory();
                }
            }
            Refresh();
            int shown = _tabs.IndexOf(page);
            if (shown >= 0 && shown < _pages.Children.Count)
            {
                TranslateWhenLaidOut(_pages.Children[shown] as FrameworkElement);
            }
        }

        /// <summary>A collapsed page has no visual children until it is measured, so a tree
        /// walk done while it is hidden leaves its literals in the source language. Apply the
        /// dictionary once the layout pass has materialised it.</summary>
        void TranslateWhenLaidOut(FrameworkElement target)
        {
            if (target == null)
            {
                return;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                if (target.IsVisible)
                {
                    I18n.Apply(target);
                }
            }));
        }

        // ---------------------------------------------------------------- refresh

        void RefreshDiagnostics()
        {
            if (_diagnosticsText == null)
            {
                return;
            }
            string log = Engine.ReadHelperLog(_engine.Root);
            _diagnosticsText.Text = string.IsNullOrEmpty(log) ? "—" : log;
        }

        void SetLyricOffset(int delta)
        {
            UiState current = _engine.Snapshot();
            int target = delta == 0 ? 0 : current.LyricOffsetMs + delta;
            _engine.SetLyricOffsetMs(target);
            Refresh();
        }

        void AuditionCurrentLyric()
        {
            UiState current = _engine.Snapshot();
            List<LyricLine> rows = current.LyricRows;
            if (rows == null || rows.Count == 0)
            {
                return;
            }
            double offset = current.LyricOffsetMs / 1000.0;
            double at = current.Position + offset;
            LyricLine row = rows.LastOrDefault(x => x != null && !string.IsNullOrWhiteSpace(x.Text) && x.At <= at + 0.05);
            if (row == null)
            {
                row = rows.FirstOrDefault(x => x != null && !string.IsNullOrWhiteSpace(x.Text));
            }
            if (row == null)
            {
                return;
            }
            double end = rows.SkipWhile(x => x != row).Skip(1)
                .Where(x => x != null && x.At > row.At).Select(x => x.At).DefaultIfEmpty(row.At + 3.0).First();
            double start = Math.Max(0.0, row.At - offset);
            _engine.Audition(start, Math.Max(start + 0.45, end - offset));
        }

        void Refresh()
        {
            // The dock owns the quality button. Paint it in its own guarded step: earlier
            // rounds put it after language/host work or inside RefreshCore, and any throw
            // there froze the label until the tab was closed and rebuilt.
            try
            {
                if (_host != null)
                {
                    I18n.SetHostLang(Words.Lang(_host));
                }
            }
            catch (Exception e)
            {
                Util.Log("ui lang error: " + e.Message);
            }
            UiState state = null;
            try
            {
                state = _engine.Snapshot();
                RefreshDock(state);
            }
            catch (Exception e)
            {
                Util.Log("ui dock error: " + e.Message);
            }
            // a refresh timer must never take the manager down: a half-started engine, a
            // network reply already gone, an item list changed under it
            // Translation runs in its own guarded step: a page refresh that throws must never
            // leave the window half translated. The walk itself only runs on the first tick and
            // on a real language change, so the 300 ms heartbeat stays cheap.
            try
            {
                string currentLang = I18n.CurrentLang;
                if (!_langWalked || !string.Equals(currentLang, _appliedLang, StringComparison.Ordinal))
                {
                    I18n.Apply(this);
                    _appliedLang = currentLang;
                    _langWalked = true;
                }
            }
            catch (Exception e)
            {
                Util.Log("ui lang walk error: " + e.Message);
            }
            try
            {
                RefreshCore(state);
                // Every part keeps the size it was built with (I18n.Size at the creation site);
                // the old per-tick loop that forced status/segment labels back to 10/12 made
                // the sheet and the pages oscillate on every navigation.
                _appliedLang = I18n.CurrentLang;
                // I18n.Apply walks every Button.Content, including the quality label. Paint it
                // one last time so no later pass can leave the old level on screen.
                if (state != null)
                {
                    RefreshQualityLabel(state);
                }
            }
            catch (Exception e)
            {
                Util.Log("ui core error: " + e.Message);
            }
            // Diagnostic heartbeat: the quality label only logs on change, so a stopped timer
            // and a stale Snapshot both looked like "no log after startup". This line proves
            // which stage is alive without flooding the log.
            DateTime now = DateTime.UtcNow;
            if (now - _uiHeartbeatAt > TimeSpan.FromSeconds(5.0))
            {
                _uiHeartbeatAt = now;
                TextBlock visual = (_qualityButton == null) ? null : FindText(_qualityButton);
                Util.Log("ui tick q=" + ((state == null) ? "-" : state.Quality)
                    + " shown=" + _qualityShown
                    + " btn=" + Util.Clean((_qualityButton == null) ? null : _qualityButton.Content)
                    + " txt=" + ((visual == null) ? "-" : Util.Clean(visual.Text))
                    + " loaded=" + IsLoaded + " visible=" + IsVisible
                    + " thread=" + System.Threading.Thread.CurrentThread.ManagedThreadId);
            }
        }

        /// <summary>The one place that decides what the dock quality button says. Called both
        /// from RefreshDock and after the translation pass.</summary>
        void RefreshQualityLabel(UiState state)
        {
            if (_qualityRequested != null && (_engine.IsLockedOut == false
                || string.Equals(_qualityRequested, state.Quality, StringComparison.Ordinal)
                || DateTime.UtcNow - _qualityRequestedAt > TimeSpan.FromSeconds(5.0)))
            {
                _qualityRequested = null;
            }
            string raw = QualityName(_qualityRequested ?? state.Quality);
            string shown = I18n.Text(raw);
            if (!string.Equals(shown, _qualityShown, StringComparison.Ordinal))
            {
                Util.Log("quality label -> " + shown + " raw=" + (state.Quality ?? "-")
                    + " requested=" + (_qualityRequested ?? "-"));
                _qualityShown = shown;
            }
            // Always assign: another pass may have replaced the label with an older value.
            _qualityButton.Content = shown;
            // The Ghost template renders a string through a cached ContentPresenter/TextBlock.
            // I18n.Walk rewrites that TextBlock every pass, so the presenter no longer pushes
            // a changed Content into it. Paint the visual text as well or the screen keeps
            // showing the previous level even though Content is already correct.
            TextBlock visual = FindText(_qualityButton);
            if (visual != null && !string.Equals(visual.Text, shown, StringComparison.Ordinal))
            {
                visual.Text = shown;
            }
            _qualityButton.ToolTip = I18n.Text("音质 · ") + I18n.Text(raw) + I18n.Text("（点击切换）");
        }

        static TextBlock FindText(DependencyObject node)
        {
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(node, i);
                if (child is TextBlock text) return text;
                TextBlock nested = FindText(child);
                if (nested != null) return nested;
            }
            return null;
        }

        /// <summary>Virtualised rows are created after the gated full-tree pass, so each new
        /// row is translated when it is handed to the list.</summary>
        static ListBoxItem ReadyRow(ListBoxItem row)
        {
            I18n.Apply(row);
            return row;
        }

        void UpdatePlayButton()
        {
            UiState state = _engine.Snapshot();
            // loading and buffering are still "playing" to the listener: a Next click
            // must not flash the icon back to play between tracks
            bool playing = state.State == "playing" || state.State == "loading" || state.State == "buffering";
            if (_playingShown != playing)
            {
                _playingShown = playing;
                _playIcon.Data = playing ? Icon.Pause : Icon.Play;
                Util.Log("transport icon -> " + (playing ? "pause" : "play") + " (state=" + state.State + ")");
            }
            // Content is a Path, so I18n.Walk never reaches this tooltip: translate it here on
            // every refresh, which also makes an en→zh switch land correctly.
            _playButton.ToolTip = I18n.Text(playing ? "暂停" : "播放");
        }

        void RefreshDock(UiState state)
        {
            if (state.SmtcFollow)
            {
                _dockTitle.Text = string.IsNullOrEmpty(state.SmtcTitle) ? I18n.Text("未检测到正在播放的外部播放器") : state.SmtcTitle;
                _dockArtist.Text = state.SmtcArtist ?? "";
                _dockSource.Text = I18n.Text("SMTC 跟随中");
            }
            else
            {
                _dockTitle.Text = string.IsNullOrEmpty(state.Title) ? I18n.Text("未选歌曲") : state.Title;
                _dockArtist.Text = state.Artist ?? "";
                _dockSource.Text = string.IsNullOrEmpty(state.PlaylistName) ? "—" : state.PlaylistName;
            }
            if (!_draggingProgress)
            {
                _progress.Maximum = Math.Max(1.0, state.Duration);
                _progress.Value = Math.Max(0.0, Math.Min(state.Pos, _progress.Maximum));
            }
            _time.Text = Util.FormatTime(_progress.Value);
            _duration.Text = Util.FormatTime(state.Duration);

            if (state.Volume > 0)
            {
                _lastVolume = state.Volume;
            }
            _volumeFill.Height = 110.0 * Math.Max(0.0, Math.Min(100.0, state.Volume)) / 100.0;
            _volumeIcon.Data = state.Volume > 0 ? Icon.Volume : Icon.Mute;
            _volumeButton.ToolTip = state.Volume > 0
                ? I18n.Text("静音")
                : I18n.Text("取消静音 (") + _lastVolume + "%)";
            _prevButton.ToolTip = I18n.Text("上一首");
            _nextButton.ToolTip = I18n.Text("下一首");

            RefreshQualityLabel(state);
            string order = OrderName(state.Order);
            _orderIcon.Data = state.Order switch
            {
                "shuffle" => Icon.Shuffle,
                "loop" => Icon.Repeat,
                "repeat" => Icon.RepeatOne,
                _ => Icon.Order
            };
            _orderButton.ToolTip = I18n.Text("播放顺序 · ") + I18n.Text(order);
        }

        /// <summary>The single source of truth for the status bar's mod column. Returns the raw
        /// localisation key — or the composed "Mod &lt;version&gt;" text, which I18n.Text leaves
        /// alone — so Verify can assert the exact state without building a window. The order is
        /// the priority order: an import in flight hides every other signal.</summary>
        internal static string ModStatusKey(UiState state)
        {
            if (!string.IsNullOrEmpty(state.ModImportStage)) return state.ModImportStage;
            if (state.ModManagerKnown)
            {
                if (!state.ModInLibrary) return "Mod未安装";
                if (!state.ModEnabled) return "Mod未启用";
                if (!state.ModDeployed) return "Mod未部署";
            }
            if (!state.GameRunning) return "游戏未启动";
            if (!state.ModInstalled) return "Mod未安装";
            if (!state.GameBeat && !state.ModHandshaked) return "游戏启动中";
            if (!string.IsNullOrEmpty(state.ModVersion)) return I18n.Text("MODVERSION ") + state.ModVersion;
            return UnknownModKey;
        }

        /// <summary>The sixth column's paint attributes, derived from the same key as its text.
        /// Kept pure so Verify can assert the accent/affordance/tooltip without a window; the
        /// Theme tokens are applied here, not duplicated in the refresh path.</summary>
        internal sealed class ModStatusAppearance
        {
            public Brush Foreground;
            public Cursor Cursor;
            public string ToolTipKey;
        }

        internal static ModStatusAppearance ModStatusVisual(UiState state)
        {
            string key = ModStatusKey(state);
            bool importing = !string.IsNullOrEmpty(state.ModImportStage);
            bool unknown = key == UnknownModKey;
            bool missing = state.ModManagerKnown && !state.ModInLibrary;
            bool disabled = state.ModManagerKnown && state.ModInLibrary && !state.ModEnabled;
            bool undeployed = state.ModManagerKnown && state.ModInLibrary && state.ModEnabled && !state.ModDeployed;
            bool actionable = missing || disabled || undeployed;
            return new ModStatusAppearance
            {
                Foreground = (importing || unknown || actionable) ? Theme.Yellow : Theme.Muted,
                Cursor = (unknown || actionable) ? Cursors.Hand : Cursors.Arrow,
                ToolTipKey = unknown ? "Mod版本未知，完整说明见诊断页"
                    : missing ? ModMissingTip
                    : disabled ? ModDisabledTip
                    : undeployed ? ModUndeployedTip
                    : null
            };
        }

        void RefreshCore(UiState state = null)
        {
            state = state ?? _engine.Snapshot();
            // set before the lib/search refreshes: one bad row must not leave the transport
            // showing yesterday's action
            UpdatePlayButton();
            // The dock owns the transport and the quality label. Paint it before any page
            // specific work: one bad row or cover must not leave yesterday's quality visible.
            RefreshDock(state);
            if (_smtcButton != null)
            {
                _smtcButton.IsEnabled = !_engine.IsLockedOut;
                _smtcButton.Tag = state.SmtcFollow ? "on" : "off";
                _smtcButton.ToolTip = _engine.IsLockedOut
                    ? I18n.Text("在线助手已在运行，SMTC 由助手接管")
                    : I18n.Text("跟随外部播放器（SMTC）");
            }
            RefreshSmtc(state);
            string stateName = (state.State ?? "idle").ToUpperInvariant();
            // In follow mode the plugin's own player is idle by design; the header has to report
            // the external session's state instead, or the title bar says PAUSED through a whole
            // song. The card no longer carries a separate "following" badge.
            string tone = state.SmtcFollow
                ? (string.IsNullOrEmpty(state.SmtcState) ? "idle" : state.SmtcState)
                : (state.State ?? "idle");
            // STATE-style tone keys (IDLE, PLAYING, ...) are dictionary entries; painting the
            // uppercase literal left "IDLE" on screen in Chinese mode on every tick.
            _stateText.Text = I18n.Text(tone.ToUpperInvariant());
            // The command bar is built before layout, so the language walk never reaches it.
            // Repaint its compact label from the dictionary on every tick like the state text;
            // the literal stays on the element so an I18n.Apply pass cannot poison the key.
            _settingsButton.Content = I18n.Text("SET");
            bool playing = tone == "playing";
            bool paused = tone == "paused" || tone == "buffering";
            _stateText.Foreground = playing ? Theme.Yellow : (paused ? Theme.Blue : Theme.Muted);
            _led.Background = playing ? Theme.Yellow : (paused ? Theme.Blue : Theme.Muted);

            string account = string.IsNullOrEmpty(state.Account) ? I18n.Text("未登录") : state.Account;
            _accountButton.Content = account;
            _accountButton.ToolTip = string.IsNullOrEmpty(state.Account)
                ? I18n.Text("登录网易云")
                : I18n.Text("账号：") + state.Account + I18n.Text("（点击切换）");

            _title.Text = string.IsNullOrEmpty(state.Title) ? I18n.Text("未选歌曲") : state.Title;
            _artist.Text = state.Artist ?? "";
            _album.Text = string.IsNullOrEmpty(state.Album) ? "" : state.Album;
            // The queue can mix libraries after a single-track append, so name the queue
            // itself instead of the list that happened to populate it first.
            _meta.Text = I18n.Text("当前队列") + "   ·   " + Math.Max(0, state.Index + 1) + "/" + state.Count;

            // the console no longer has a separate current-line block: the lyric sheet is
            // clickable and highlights the line, so one lyric surface is enough
            _notice.Text = I18n.Text(state.Notice ?? "");

            // following means the dock shows the external player's title, so the previous song's
            // NetEase art must go with it; SetImage("") clears both images and the same call
            // restores them when follow ends
            SetImage(state.SmtcFollow ? "" : state.CoverUrl);

            MarkSegments(_qualitySegments, state.Quality);
            MarkSegments(_orderSegments, state.Order);
            _lyricsTick.IsChecked = state.LyricsEnabled;
            _stopOnGameExitTick.IsChecked = state.StopOnGameExit;
            _automixTick.IsChecked = state.Automix;
            if (_lyricOffsetText != null)
            {
                int ms = state.LyricOffsetMs;
                _lyricOffsetText.Text = ms.ToString(CultureInfo.InvariantCulture) + " ms";
            }
            bool mf = PcmSource.MfAvailable;
            bool ffmpegFile = File.Exists(_engine.FfmpegPath);
            bool decoderReady = mf || ffmpegFile;
            // MF is tried first; ffmpeg is only a fallback and only used when MF cannot open
            // the stream. Say which one is actually active, then label the ffmpeg row by its
            // real role instead of showing an MF value under a "FFmpeg" heading.
            _decoderActive.Text = mf ? I18n.Text("系统 · Media Foundation") : I18n.Text("外置 FFmpeg");
            _decoderActive.Foreground = decoderReady ? Theme.Ink : Theme.Yellow;
            _ffmpegLabel.Text = I18n.Text(mf ? "FFmpeg 备用" : "FFmpeg 必需");
            _ffmpeg.Text = string.IsNullOrEmpty(_engine.FfmpegPath)
                ? I18n.Text("未设置") : _engine.FfmpegPath;
            _ffmpeg.Foreground = mf ? Theme.Muted : (ffmpegFile ? Theme.Muted : Theme.Yellow);
            _sheetAccount.Text = string.IsNullOrEmpty(state.Account) ? I18n.Text("未登录") : state.Account;
            _sheetLock.Text = _engine.IsLockedOut ? I18n.Text("网易云在线助手已在运行：点击播放会转交助手；本插件不写状态文件。") : "";

            _sysState.Text = I18n.Text(stateName);
            _sysState.Foreground = state.State == "playing" ? Theme.Yellow : Theme.Ink;
            _sysLyrics.Text = state.LyricsEnabled ? "ON" : "OFF";
            _sysQueue.Text = state.Count + I18n.Text(" TRACKS");
            _sysPlaylist.Text = string.IsNullOrEmpty(state.PlaylistName) ? "—" : state.PlaylistName;
            _sysTrack.Text = Math.Max(0, state.Index + 1) + " / " + state.Count;
            _sysFfmpeg.Text = PcmSource.MfAvailable ? "MF" : File.Exists(_engine.FfmpegPath) ? "READY" : "MISSING";
            _sysFfmpeg.Foreground = decoderReady ? Theme.Ink : Theme.Yellow;
            _sysHelper.Text = _engine.IsLockedOut ? "LOCKED" : "READY";
            _sysHelper.Foreground = _engine.IsLockedOut ? Theme.Yellow : Theme.Ink;

            if (_page == "library")
            {
                _engine.SetVisiblePlaylists(state.Lists.Take(12).Select(p => p.Id).ToList());
            }

            RefreshPeek(state);
            RefreshRecent(state);
            RefreshAudio(state);
            RefreshMania(state);
            RefreshLibrary(state);
            RefreshQueue(state);
            RefreshSearch(state);
            RefreshRadio(state);
            RefreshTogether(state);
            RefreshLyricSheet(state);

            _statusAccount.Text = I18n.Text("ACCOUNT ") + (string.IsNullOrEmpty(state.Account) ? "—" : state.Account);
            string reason = state.Notice;
            if (string.IsNullOrWhiteSpace(reason))
            {
                // The status bar is visible again under the SMTC scrim; describe the external
                // session there too, or it contradicts the title bar for the whole song.
                reason = state.SmtcFollow
                    ? (state.SmtcState == "playing" ? "播放中"
                        : state.SmtcState == "paused" ? "已暂停" : "空闲")
                    : state.State == "loading" ? "正在读取…"
                    : state.State == "buffering" ? "缓冲中…"
                    : state.State == "playing" ? "播放中"
                    : state.State == "paused" ? "已暂停"
                    : state.State == "finished" ? "播放结束"
                    : "空闲";
            }
            _statusNotice.Text = I18n.Text("STATUS ") + I18n.Text(reason);
            bool busy = state.State == "loading" || state.State == "buffering" || reason.Contains("正在");
            bool blocked = NoticeTakesPrecedence(reason);
            _statusNotice.Foreground = (busy || blocked) ? Theme.Yellow : Theme.Muted;
            _statusQueue.Text = I18n.Text("QUEUE ") + state.Count;
            _statusQuality.Text = I18n.Text("QUALITY ") + I18n.Text(state.Quality.ToUpperInvariant());
            _statusFfmpeg.Text = PcmSource.MfAvailable
                ? I18n.Text("DECODER") + " MF"
                : I18n.Text("FFMPEG ") + I18n.Text(decoderReady ? "OK" : "MISSING");
            _statusFfmpeg.Foreground = decoderReady ? Theme.Muted : Theme.Yellow;
            string modKey = ModStatusKey(state);
            bool importing = !string.IsNullOrEmpty(state.ModImportStage);
            ModStatusAppearance visual = ModStatusVisual(state);
            _statusModVersion.Text = I18n.Text(modKey) + (importing ? " " + state.ModImportPercent + "%" : "");
            _statusModVersion.Foreground = visual.Foreground;
            _statusModVersion.Cursor = visual.Cursor;
            _statusModVersion.ToolTip = visual.ToolTipKey == null ? null : I18n.Text(visual.ToolTipKey);
        }

        void RefreshPeek(UiState state)
        {
            _peekCount.Text = state.Count.ToString();
            string signature = string.Join(",", state.Upcoming) + "|" + state.Index + "|" + state.QueueRevision
                + "|" + string.Join(",", state.Upcoming.Select(i => (i >= 0 && i < state.Queue.Count) ? state.Queue[i].Id : ""))
                + "|" + I18n.CurrentLang;
            if (_peek.Tag as string == signature)
            {
                return;
            }
            _peek.Tag = signature;
            _peek.Items.Clear();
            foreach (int i in state.Upcoming)
            {
                if (i < 0 || i >= state.Queue.Count)
                {
                    continue;
                }
                Track track = state.Queue[i];
                StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(new TextBlock
                {
                    Text = track.Title,
                    FontSize = I18n.Size(track.Title, 12.0),
                    Foreground = Theme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                words.Children.Add(new TextBlock
                {
                    Text = track.Artist,
                    FontSize = I18n.Size(track.Artist, 9.5),
                    Foreground = Theme.Muted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                Grid row = new Grid { VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(words);
                int at = i;
                row.MouseLeftButtonUp += delegate { PlayQueueAt(at); };
                _peek.Items.Add(ReadyRow(new ListBoxItem
                {
                    Tag = i,
                    Content = row,
                    Height = 38.0,
                    MinHeight = 38.0
                }));
            }
            if (_peek.Items.Count == 0)
            {
                _peek.Items.Add(ReadyRow(new ListBoxItem
                {
                    Content = new TextBlock
                    {
                        Text = I18n.Text(state.Count > 0 ? "已是最后一首" : "队列为空"),
                        FontSize = 11.0,
                        Foreground = Theme.Muted
                    }
                }));
            }
        }

        void LocalCmd(string text)
        {
            _engine.Command(text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        }

        static string HexText(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? "");
            var builder = new StringBuilder(bytes.Length * 2);
            foreach (byte value in bytes)
            {
                builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        void SelectLibraryView(string view)
        {
            if (_libraryView == view)
            {
                return;
            }
            _libraryView = view;
            _showRecommended = view == "recommended";
            _libraryDetail.Visibility = Visibility.Collapsed;
            _librarySignature = "";
            if (_showRecommended)
            {
                _engine.LoadRecommendations();
            }
            Refresh();
        }

        void SelectPlaylists(bool recommended)
        {
            SelectLibraryView(recommended ? "recommended" : "mine");
        }

        void RefreshLibrary(UiState state)
        {
            bool local = _libraryView == "local";
            _localView.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
            _libraryBrowse.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
            _localMusicButton.Style = Theme.S(local ? "Primary" : "Ghost");
            _recommendedButton.Style = Theme.S(_libraryView == "recommended" ? "Primary" : "Ghost");
            _myPlaylistsButton.Style = Theme.S(_libraryView == "mine" ? "Primary" : "Ghost");
            if (local)
            {
                _libraryCount.Text = state.LocalTotal.ToString();
                RefreshLocal(state);
                return;
            }
            List<Playlist> source = _showRecommended ? state.Recommended : state.Lists;
            _libraryCount.Text = source.Count.ToString();
            // the detail pane has its own signature: refreshing the card grid early must not
            // starve it of the fetched tracks
            if (_libraryDetail.Visibility == Visibility.Visible)
            {
                RefreshDetail(state);
            }
            string signature = (_showRecommended ? "r:" : "p:") + string.Join("|", source.Select(p => p.Id + p.Name));
            if (signature == _librarySignature)
            {
                return;
            }
            _librarySignature = signature;
            _cards.Children.Clear();
            for (int i = 0; i < source.Count; i++)
            {
                _cards.Children.Add(PlaylistCard(i, source[i]));
            }
            _libraryEmpty.Visibility = source.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void RefreshLocal(UiState state)
        {
            _localFolderText.Text = string.IsNullOrEmpty(state.LocalFolder)
                ? I18n.Text("全部文件夹")
                : I18n.Text("已选目录");
            _localFolderCount.Text = string.IsNullOrEmpty(state.LocalFolder)
                ? I18n.Text("（") + state.LocalFolders.Count + I18n.Text("）")
                : "";
            string folderSignature = string.Join("|", state.LocalFolders) + "|" + state.LocalFolder + "|" + state.LocalFolders.Count;
            if (folderSignature != _localFolderSignature)
            {
                _localFolderSignature = folderSignature;
                _localRootsPanel.Children.Clear();
                // 首项不传目录：引擎把 LocalFolder 清空，回到全部文件夹的聚合视图。
                _localRootsPanel.Children.Add(UiComponents.FolderListItem("全部文件夹", "",
                    string.IsNullOrEmpty(state.LocalFolder),
                    delegate { LocalCmd("local_music folder "); }));
                foreach (string root in state.LocalFolders)
                {
                    string name = Directory.Exists(root) ? Path.GetFileName(root.TrimEnd('\\', '/')) : Path.GetFileName(root);
                    if (string.IsNullOrEmpty(name))
                    {
                        name = root;
                    }
                    string folder = root;
                    _localRootsPanel.Children.Add(UiComponents.FolderListItem(name, folder,
                        string.Equals(folder, state.LocalFolder, StringComparison.OrdinalIgnoreCase),
                        delegate { LocalCmd("local_music folder " + HexText(folder)); }));
                }
            }
            // 浏览模式高亮取自 LocalMode，切换后不会留下两个 Primary。
            if (_localModeButtons != null)
            {
                string[] modes = { "tracks", "artist", "album" };
                for (int i = 0; i < _localModeButtons.Length; i++)
                {
                    _localModeButtons[i].Style = Theme.S(string.Equals(modes[i], state.LocalMode,
                        StringComparison.OrdinalIgnoreCase) ? "Primary" : "Ghost");
                }
            }
            _localCount.Text = state.LocalRows.Count + " / " + state.LocalTotal;
            _localNotice.Text = string.IsNullOrEmpty(state.LocalNotice)
                ? state.LocalBusy ? I18n.Text("正在扫描本地音乐…") : ""
                : state.LocalNotice;
            // A join of Id+Title+Artist over every row ran on the UI thread on every 300 ms
            // tick (5000 rows at the cap). The engine hands out the same list instance until the
            // visible set changes, so the serial, the filters and the first/last row id are
            // enough to tell a new list from the one already shown.
            string signature = state.LocalSerial + "|" + state.LocalTotal + "|" + state.LocalMode + "|"
                + state.LocalGroup + "|" + state.LocalQuery + "|" + state.LocalRows.Count + "|"
                + (state.LocalRows.Count == 0 ? ""
                    : state.LocalRows[0].Id + "|" + state.LocalRows[state.LocalRows.Count - 1].Id);
            if (signature == _localSignature && ReferenceEquals(state.LocalRows, _localShownRows))
            {
                return;
            }
            _localSignature = signature;
            _localShownRows = state.LocalRows;
            // Bump the serial first: any batch still queued for the previous snapshot stops on
            // its next tick instead of appending stale rows to the new list.
            _localBatchSerial++;
            _localTracks.Items.Clear();
            _localPending = state.LocalRows;
            _localPendingAt = 0;
            _localEmpty.Visibility = state.LocalRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AddLocalRows(_localBatchSerial);
        }

        /// <summary>Add one bounded batch of the pending local rows, then post itself again at
        /// Background priority until the snapshot is fully shown. Order and row visuals are the
        /// same as the old single-pass loop; only the work is split so the window keeps painting.</summary>
        void AddLocalRows(int serial)
        {
            List<LocalTrackView> rows = _localPending;
            if (serial != _localBatchSerial || rows == null)
            {
                return;
            }
            int end = Math.Min(rows.Count, _localPendingAt + LocalRowBatch);
            for (; _localPendingAt < end; _localPendingAt++)
            {
                LocalTrackView item = rows[_localPendingAt];
                string id = item.Id;
                Track track = new Track
                {
                    Id = item.Id, Title = item.Title, Artist = item.Artist,
                    Album = item.Album, Duration = item.Duration, LocalPath = item.Path
                };
                _localTracks.Items.Add(TrackRow(_localPendingAt, track, false,
                    delegate { LocalCmd("local_music play " + id); }));
            }
            if (_localPendingAt < rows.Count)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background,
                    new Action(delegate { AddLocalRows(serial); }));
            }
            else
            {
                _localPending = null;
            }
        }

        void RefreshDetail(UiState state)
        {
            List<Track> shown = state.PlaylistTracks;
            if (!string.IsNullOrEmpty(_detailFilter))
            {
                string needle = _detailFilter.ToLowerInvariant();
                shown = shown.Where(t => (t.Title ?? "").ToLowerInvariant().Contains(needle)
                    || (t.Artist ?? "").ToLowerInvariant().Contains(needle)).ToList();
            }
            string signature = state.PreviewListId + "|" + _detailFilter + "|" + string.Join("|", shown.Select(t => t.Id));
            if (signature == _detailSignature)
            {
                return;
            }
            _detailSignature = signature;
            _detailTracks.Items.Clear();
            // An id-only placeholder is dropped before it gets here, so a short list means the
            // playlist really has no usable tracks. Centre the empty state in the detail cell
            // instead of painting blank rows to hold the height.
            bool empty = shown.Count == 0;
            if (_detailEmpty == null)
            {
                _detailEmpty = UiComponents.EmptyState("歌单中没有可播放的歌曲");
                Grid.SetRow(_detailEmpty, 1);
                _libraryDetail.Children.Add(_detailEmpty);
            }
            _detailEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            _detailTracks.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            if (empty)
            {
                return;
            }
            foreach (Track track in shown)
            {
                Grid row = new Grid { Cursor = Cursors.Hand };
                row.MouseLeftButtonUp += delegate { _engine.PlayPreviewTrack(track); };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92.0) });
                TextBlock number = Mono((_detailTracks.Items.Count + 1).ToString("00"), 9.0, Theme.Muted);
                row.Children.Add(number);

                StackPanel words = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10.0, 0.0, 8.0, 0.0)
                };
                words.Children.Add(new TextBlock
                {
                    Text = track.Title,
                    FontSize = 12.5,
                    Foreground = Theme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                words.Children.Add(new TextBlock
                {
                    Text = track.Artist,
                    FontSize = 9.5,
                    Foreground = Theme.Muted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                Grid.SetColumn(words, 1);
                row.Children.Add(words);

                Button add = GhostButton("下一首播放", delegate { _engine.PlayNextTrack(track); });
                add.FontSize = 10.0;
                add.Padding = new Thickness(8.0, 0.0, 8.0, 0.0);
                add.HorizontalAlignment = HorizontalAlignment.Right;
                add.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
                // the button's own action must not also trigger the row's play-on-click
                add.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) { e.Handled = true; };
                Grid.SetColumn(add, 2);
                row.Children.Add(add);
                _detailTracks.Items.Add(ReadyRow(new ListBoxItem { Content = row }));
            }
        }

        FrameworkElement PlaylistCard(int index, Playlist playlist)
        {
            Border card = new Border
            {
                Width = 188.0,
                Height = 96.0,
                Margin = new Thickness(0.0, 0.0, 12.0, 12.0),
                Background = Theme.Ground700,
                BorderBrush = Theme.Grid,
                BorderThickness = new Thickness(1.0),
                Padding = new Thickness(14.0, 10.0, 14.0, 10.0),
                Cursor = Cursors.Hand
            };
            Grid inner = new Grid();
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            DockPanel head = new DockPanel { LastChildFill = false };
            TextBlock number = new TextBlock
            {
                Text = (index + 1).ToString("00"),
                FontFamily = Theme.Font("Mono"),
                FontSize = 9.0,
                Foreground = Theme.Muted
            };
            head.Children.Add(number);
            TextBlock kind = new TextBlock
            {
                Text = "PLAYLIST",
                FontFamily = Theme.Font("Mono"),
                FontSize = 7.5,
                Foreground = Theme.Muted
            };
            DockPanel.SetDock(kind, Dock.Right);
            head.Children.Add(kind);
            inner.Children.Add(head);
            TextBlock name = new TextBlock
            {
                Text = playlist.Name,
                FontSize = 14.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Ink,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 44.0,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = "raw"
            };
            Grid.SetRow(name, 1);
            inner.Children.Add(name);
            card.Child = inner;
            card.MouseEnter += delegate
            {
                card.BorderBrush = Theme.Yellow;
                number.Foreground = Theme.Yellow;
            };
            card.MouseLeave += delegate
            {
                card.BorderBrush = Theme.Grid;
                number.Foreground = Theme.Muted;
            };
            UiComponents.MakeClickable(card, delegate
            {
                _engine.PreviewPlaylist(playlist);
                _detailTitle.Text = playlist.Name;
                _detailSignature = "";
                _libraryBrowse.Visibility = Visibility.Collapsed;
                _libraryDetail.Visibility = Visibility.Visible;
            });
            return card;
        }

        void MarkLanguageMode()
        {
            if (_languageMode == null) return;
            foreach (Button button in _languageMode.Children.OfType<Button>())
            {
                button.Foreground = (string)button.Tag == I18n.Mode ? Theme.Yellow : Theme.Muted;
            }
        }

        void ApplyLanguage()
        {
            string lang = I18n.CurrentLang;
            I18n.Apply(this);
            // leave _langWalked false: the constructor's walk happens before any template is
            // applied, so the first tick must translate the materialised tree
            _appliedLang = lang;
        }

        static bool NoticeTakesPrecedence(string notice)
        {
            // an account or helper problem blocks playback even after the game starts
            return notice.Contains("登录") || notice.Contains("扫码") || notice.Contains("二维码")
                || notice.Contains("COOKIE") || notice.Contains("短信") || notice.Contains("锁")
                || notice.Contains("失败") || notice.Contains("不可用") || notice.Contains("中断")
                || notice.Contains("版权") || notice.Contains("会员") || notice.Contains("助手已经在运行")
                || notice.Contains("转交") || notice.Contains("接管");
        }

        void PlayQueueAt(int index)
        {
            UiState state = _engine.Snapshot();
            if (state.Index == index && (state.State == "playing" || state.State == "paused" || state.State == "loading"))
            {
                return;
            }
            _engine.Play(index);
        }

        void LocateQueue()
        {
            UiState state = _engine.Snapshot();
            int index = state.Index;
            if (index < 0 || index >= _queue.Items.Count)
            {
                return;
            }
            _queue.SelectedIndex = index;
            _queue.UpdateLayout();
            FrameworkElement item = _queue.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            ScrollViewer viewer = FindScrollViewer(_queue);
            if (item == null || viewer == null)
            {
                _queue.ScrollIntoView(_queue.Items[index]);
                return;
            }
            Point at = item.TransformToAncestor(viewer).Transform(new Point(0.0, 0.0));
            double target = viewer.VerticalOffset + at.Y - (viewer.ViewportHeight - item.ActualHeight) / 2.0;
            viewer.ScrollToVerticalOffset(Math.Max(0.0, target));
        }


        void RefreshQueue(UiState state)
        {
            _queueCount.Text = state.Count.ToString();
            bool filtering = !string.IsNullOrEmpty(state.QueueQuery);
            _queueMatch.Text = filtering
                ? I18n.Text("筛选：") + state.QueueMatchCount + I18n.Text(" 首")
                : "";
            _queueClear.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
            // The match/empty labels are composed with I18n.Text, so their values are not keys
            // I18n.Apply can re-translate. Include the language in the signature so a switch
            // rebuilds them; otherwise the early-return freezes them in the first language.
            string signature = state.Count + ":" + state.Index + ":" + state.QueueRevision
                + ":" + state.QueueQuery + ":" + state.QueueMatchCount + ":" + I18n.CurrentLang;
            if (signature == _queueSignature)
            {
                return;
            }
            _queueSignature = signature;
            _queue.Items.Clear();
            for (int i = 0; i < state.Queue.Count; i++)
            {
                // Filter only the view: `at` stays the original queue index so play and edit
                // still address the engine's real row, not a position in the filtered list.
                if (filtering && !Engine.QueueMatch(state.Queue[i], state.QueueQuery)) continue;
                int at = i;
                bool current = i == state.Index;
                // the row being decoded is not editable: moving it would desync the stream
                FrameworkElement[] actions = current ? null : new FrameworkElement[]
                {
                    TinyButton("↑", "上移", delegate { _engine.QueueEdit(at, "up"); }),
                    TinyButton("↓", "下移", delegate { _engine.QueueEdit(at, "down"); }),
                    TinyButton("✕", "移出队列", delegate { _engine.QueueEdit(at, "remove"); }),
                    TinyButton("⇢", "设为下一首", delegate { _engine.QueueEdit(at, "next"); })
                };
                _queue.Items.Add(ReadyRow(TrackRow(i, state.Queue[i], current, delegate { PlayQueueAt(at); }, actions, true)));
            }
            _queueEmpty.Text = I18n.Text(filtering ? "没有匹配的歌曲" : "队列为空。从音乐库选一张歌单，或搜索一首歌。");
            _queueEmpty.Visibility = (filtering ? _queue.Items.Count == 0 : state.Queue.Count == 0)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        void SearchScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!(e.OriginalSource is ScrollViewer viewer)) return;
            if (viewer.VerticalOffset + viewer.ViewportHeight < viewer.ExtentHeight - 24.0) return;
            if (_searchPageRequested) return;
            UiState state = _engine.Snapshot();
            if (state.SearchMore != "ready" && state.SearchMore != "error") return;
            if (state.SearchResults.Count == 0) return;
            _searchPageRequested = true;
            _engine.SearchMore(state.SearchSerial.ToString(CultureInfo.InvariantCulture));
        }

        void RefreshSearch(UiState state)
        {
            _searchHint.Text = string.IsNullOrEmpty(state.SearchKeyword)
                ? I18n.Text("输入关键词后回车；结果会按歌曲列出。")
                : I18n.Text("关键词：") + state.SearchKeyword + "   ·   " + state.SearchResults.Count
                    + I18n.Text(" 首   ·   单击结果开始播放，⇢ 插到当前歌曲之后");
            string signature = state.SearchSerial + ":" + state.SearchOffset
                + ":" + state.SearchResults.Count + ":" + state.SearchState + ":" + state.SearchSource;
            if (signature == _searchSignature)
            {
                return;
            }
            _searchSignature = signature;
            _searchPageRequested = false;
            if (_searchSourceButtons != null)
            {
                string[] sources = { "netease", "kugou" };
                for (int i = 0; i < _searchSourceButtons.Length; i++)
                {
                    _searchSourceButtons[i].Style = Theme.S(string.Equals(sources[i], state.SearchSource,
                        StringComparison.OrdinalIgnoreCase) ? "Primary" : "Ghost");
                }
            }
            _results.Items.Clear();
            for (int i = 0; i < state.SearchResults.Count; i++)
            {
                int at = i;
                Button enqueue = TinyButton("⇢", "加入下一首", delegate { _engine.SearchEnqueue(at); });
                _results.Items.Add(TrackRow(i, state.SearchResults[i], false, delegate { _engine.SearchPlay(at); }, new FrameworkElement[] { enqueue }, true));
            }
            _searchEmpty.Visibility = state.SearchResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchEmpty.Text = I18n.Text(state.SearchState == "loading" ? "正在搜索…" : "输入关键词，结果会按歌曲列出。");
        }

        void EpisodeScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!(e.OriginalSource is ScrollViewer viewer)) return;
            if (viewer.VerticalOffset + viewer.ViewportHeight < viewer.ExtentHeight - 24.0) return;
            if (_episodePageRequested) return;
            UiState state = _engine.Snapshot();
            if (state.PodcastMore != "ready" && state.PodcastMore != "error") return;
            if (string.IsNullOrEmpty(_podcastId) || state.PodcastTracks.Count == 0) return;
            _episodePageRequested = true;
            _engine.PodcastMore(_podcastId, null);
        }

        void RefreshRadio(UiState state)
        {
            _channelEmpty.Visibility = state.Radios.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _episodeEmpty.Visibility = state.PodcastTracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _channelMore.Visibility = state.RadioMore == "ready" || state.RadioMore == "error" ? Visibility.Visible : Visibility.Collapsed;
            _channelMore.Content = I18n.Text(state.RadioMore == "error" ? "重试" : (state.RadioState == "loading" ? "正在加载…" : "更多频道"));
            // The active key owns its real direction; the inactive one keeps its natural
            // default (time ascending, title ascending) so both labels stay readable.
            bool timeActive = state.PodcastSortKey == "time";
            bool titleActive = state.PodcastSortKey == "title";
            _radioTimeSort.Content = I18n.Text(timeActive && state.PodcastSortDesc ? "时间 ↓" : "时间 ↑");
            _radioTitleSort.Content = I18n.Text(titleActive && state.PodcastSortDesc ? "标题 ↓" : "标题 ↑");
            _radioTimeSort.Style = Theme.S(timeActive ? "Primary" : "Ghost");
            _radioTitleSort.Style = Theme.S(titleActive ? "Primary" : "Ghost");
            string channelSignature = string.Join("|", state.Radios.Select(channel => channel.Id));
            if (channelSignature != _radioChannelSignature)
            {
                _radioChannelSignature = channelSignature;
                _suppressRadio = true;
                _channels.Items.Clear();
                for (int i = 0; i < state.Radios.Count; i++)
                {
                    RadioChannel channel = state.Radios[i];
                    Grid words = new Grid { VerticalAlignment = VerticalAlignment.Center };
                    words.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                    words.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var name = new TextBlock
                    {
                        Text = channel.Name,
                        FontSize = 12.5,
                        Foreground = Theme.Ink,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    words.Children.Add(name);
                    if (!string.IsNullOrEmpty(channel.Description))
                    {
                        var description = new TextBlock
                        {
                            Text = channel.Description,
                            FontSize = 9.5,
                            Foreground = Theme.Muted,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        words.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        Grid.SetRow(description, 1);
                        words.Children.Add(description);
                    }
                    var row = ReadyRow(new ListBoxItem { Tag = i, Content = words });
                    if (!string.IsNullOrEmpty(channel.Description))
                    {
                        row.ToolTip = UiComponents.WrappedToolTip(channel.Description);
                    }
                    _channels.Items.Add(row);
                }
                int restore = state.Radios.FindIndex(channel => channel.Id == _podcastId);
                if (restore >= 0 || _channels.Items.Count > 0)
                {
                    _channels.SelectedIndex = restore >= 0 ? restore : 0;
                }
                if (restore < 0)
                {
                    _podcastId = "";
                }
                _suppressRadio = false;
                if (_channels.Items.Count > 0 && string.IsNullOrEmpty(_podcastId) && _engine.Api != null)
                {
                    _podcastId = state.Radios[0].Id;
                    _engine.Podcast(_podcastId);
                }
            }

            // Sorting rewrites the same Track objects in place, so the row order must follow
            // the published sort key/direction as well as the usual count and load state. The
            // fetch serial covers a channel switch whose page lands between two ticks with the
            // same sort/count/state as the previous channel: count and state alone would keep
            // the old channel's rows while row clicks play the new channel's tracks.
            string episodeSignature = state.PodcastSortKey + ":" + state.PodcastSortDesc + ":"
                + state.PodcastSerial + ":" + state.PodcastTracks.Count + ":" + state.PodcastState;
            if (episodeSignature != _radioEpisodeSignature)
            {
                _radioEpisodeSignature = episodeSignature;
                _episodePageRequested = false;
                _episodes.Items.Clear();
                for (int i = 0; i < state.PodcastTracks.Count; i++)
                {
                    Track episode = state.PodcastTracks[i];
                    Grid row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56.0) });
                    row.Children.Add(new TextBlock
                    {
                        Text = episode.Title,
                        FontSize = 12.0,
                        Foreground = Theme.Ink,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    TextBlock length = Mono(Util.FormatTime(episode.Duration), 9.0, Theme.Muted);
                    length.TextAlignment = TextAlignment.Right;
                    length.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(length, 1);
                    row.Children.Add(length);
                    row.Background = Brushes.Transparent;
                    int at = i;
                    ListBoxItem episodeRow = ReadyRow(new ListBoxItem { Tag = at, Content = row });
                    // A ListBoxItem captures the mouse on the first press, so the Up event goes
                    // to the item rather than the Grid inside it. Handle it on the item so the
                    // first click plays instead of only selecting the row.
                    episodeRow.MouseLeftButtonUp += delegate { _engine.PodcastPlay(at); };
                    _episodes.Items.Add(episodeRow);
                }
                _episodeTitle.Text = state.PodcastTracks.Count > 0
                    ? state.PodcastTracks.Count + " " + I18n.Text("期") : "";
            }
        }

        /// <summary>One track line. withEdit reserves the shared 144px EDIT column so the LENGTH
        /// value never shifts when the playing row has no actions; the local list passes false
        /// because its header has only three columns.</summary>
        ListBoxItem TrackRow(int index, Track track, bool current, Action play, FrameworkElement[] trailing = null, bool withEdit = false)
        {
            Grid row = new Grid { Background = Brushes.Transparent };
            // The header and every row must be cut from the same column geometry.
            UiComponents.ApplyTrackColumns(row, withEdit);
            TextBlock number = Mono(current ? "▶" : (index + 1).ToString("00"), 9.0, current ? Theme.Yellow : Theme.Muted);
            number.VerticalAlignment = VerticalAlignment.Center;
            number.TextAlignment = TextAlignment.Right;
            number.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
            number.LineHeight = 16.0;
            row.Children.Add(number);
            StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock
            {
                Text = track.Title,
                FontSize = I18n.Size(track.Title, 12.0),
                LineHeight = 16.0,
                FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = current ? Theme.Yellow : Theme.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Tag = "raw"
            });
            words.Children.Add(new TextBlock
            {
                Text = track.Artist,
                FontSize = I18n.Size(track.Artist, 9.5),
                LineHeight = 16.0,
                Foreground = Theme.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Tag = "raw"
            });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            TextBlock length = Mono(Util.FormatTime(track.Duration), 9.0, Theme.Muted);
            length.TextAlignment = TextAlignment.Right;
            length.VerticalAlignment = VerticalAlignment.Center;
            length.LineHeight = 16.0;
            Grid.SetColumn(length, 2);
            row.Children.Add(length);
            // EDIT stays reserved even for the row being decoded: a missing action column
            // would pull its LENGTH out of line with the header and every other row.
            if (withEdit && trailing != null && trailing.Length > 0)
            {
                StackPanel actions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    // Match the header's 16px EDIT inset.
                    Margin = new Thickness(0.0, 0.0, 16.0, 0.0)
                };
                for (int i = 0; i < trailing.Length; i++)
                {
                    FrameworkElement item = trailing[i];
                    item.Width = 22.0;
                    item.MinWidth = 22.0;
                    item.Height = 22.0;
                    item.MinHeight = 22.0;
                    // 8px between actions, nothing after the last: the panel owns the edge.
                    item.Margin = i == trailing.Length - 1
                        ? new Thickness(0.0)
                        : new Thickness(0.0, 0.0, 8.0, 0.0);
                    actions.Children.Add(item);
                }
                Grid.SetColumn(actions, 3);
                row.Children.Add(actions);
            }
            if (play != null)
            {
                row.MouseLeftButtonUp += delegate { play(); };
            }
            // a fixed row box: switching the current row to SemiBold must not change its
            // height and shift every row below it
            return new ListBoxItem { Tag = index, Content = row, Height = 46.0, MinHeight = 46.0 };
        }

        /// <summary>A footer button that only appears when the service says there is another page:
        /// "更多" over a list that has ended is a promise the list cannot keep.</summary>
        Button MoreButton(string text, Action action)
        {
            Button button = GhostButton(text, action);
            button.Height = 24.0;
            button.MinHeight = 24.0;
            button.FontSize = 10.0;
            button.Margin = new Thickness(8.0, 2.0, 8.0, 2.0);
            button.Padding = new Thickness(0.0);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Visibility = Visibility.Collapsed;
            return button;
        }

        /// <summary>A one-glyph button for the row actions: small enough to sit in a 12 px line,
        /// loud enough on hover to be found.</summary>
        static Button TinyButton(string text, string tip, Action action)
        {
            Button button = new Button
            {
                Content = text,
                Style = Theme.S("Ghost"),
                Width = 22.0,
                Height = 20.0,
                MinHeight = 20.0,
                MinWidth = 22.0,
                Padding = new Thickness(0.0),
                FontSize = 11.0,
                Margin = new Thickness(2.0, 0.0, 0.0, 0.0),
                ToolTip = tip
            };
            button.Click += delegate
            {
                try
                {
                    action();
                }
                catch
                {
                }
            };
            return button;
        }

        /// <summary>A full-width list row for names that can be longer than the card: the text
        /// is a trimmed block, never a string painted out of a centered 22px icon button. The
        /// row is data (a device, a track, a chart), so it stays out of the dictionary.</summary>
        static Button TextRow(string text, string tip, Action action)
        {
            Button button = new Button
            {
                Content = new TextBlock
                {
                    Text = text,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 272.0,
                    HorizontalAlignment = HorizontalAlignment.Left
                },
                Style = Theme.S("Ghost"),
                Height = 24.0,
                MinHeight = 24.0,
                Padding = new Thickness(8.0, 0.0, 8.0, 0.0),
                FontSize = 10.0,
                Margin = new Thickness(0.0, 0.0, 0.0, 4.0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ToolTip = tip,
                Tag = "raw"
            };
            button.Click += delegate
            {
                try
                {
                    action();
                }
                catch
                {
                }
            };
            return button;
        }

        /// <summary>A compact text action beside a list, sized to its label instead of the
        /// 22px icon box the row lists used to borrow.</summary>
        static Button MiniAction(string text, string tip, Action action)
        {
            Button button = new Button
            {
                Content = text,
                Style = Theme.S("Ghost"),
                Height = 22.0,
                MinHeight = 22.0,
                Padding = new Thickness(8.0, 0.0, 8.0, 0.0),
                FontSize = 10.0,
                Margin = new Thickness(0.0, 0.0, 4.0, 0.0),
                ToolTip = tip
            };
            button.Click += delegate
            {
                try
                {
                    action();
                }
                catch
                {
                }
            };
            return button;
        }

        // ---------------------------------------------------------------- small pieces
        static Border Card(UIElement child) => new Border
        {
            Background = Theme.Ground700,
            BorderBrush = Theme.Grid,
            BorderThickness = new Thickness(1.0),
            Child = child
        };

        static StackPanel SectionLabel(string text)
        {
            StackPanel line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(new Border
            {
                Width = 6.0,
                Height = 6.0,
                Background = Theme.Yellow,
                Margin = new Thickness(0.0, 0.0, 8.0, 0.0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var label = new TextBlock
            {
                // keep the literal as the raw key; the construction pass below translates it
                // now and remembers the key, so a later language switch still finds it
                Text = text,
                FontFamily = Theme.Font("Mono"),
                FontSize = I18n.Size(text, 9.0),
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            I18n.Apply(label);
            line.Children.Add(label);
            return line;
        }

        static TextBlock Mono(string text, double size, Brush brush) => new TextBlock
        {
            Text = text,
            FontFamily = Theme.Font("Mono"),
            FontSize = I18n.Size(text, size),
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center
        };

        Button GhostButton(string text, Action action)
        {
            Button button = new Button
            {
                Content = text,
                Style = Theme.S("Ghost"),
                Height = 30.0,
                MinHeight = 30.0,
                Padding = new Thickness(14.0, 0.0, 14.0, 0.0),
                FontSize = 11.0,
                Margin = new Thickness(0.0, 0.0, 8.0, 0.0)
            };
            button.Click += delegate
            {
                try
                {
                    action();
                }
                catch
                {
                }
            };
            return button;
        }

        static string QualityName(string value) => value switch
        {
            "higher" => "较高",
            "exhigh" => "极高",
            "lossless" => "无损",
            "hires" => "Hi-Res",
            _ => "标准",
        };

        static string OrderName(string value) => value switch
        {
            "shuffle" => "随机播放",
            "loop" => "列表循环",
            "repeat" => "单曲循环",
            _ => "顺序播放",
        };

        void PumpSpectrum()
        {
            try
            {
                if (_spectrum == null || _page != "console" || !_spectrum.IsVisible)
                {
                    return;
                }
                Window host = _window ?? Window.GetWindow(this);
                if (host != null && !host.IsActive)
                {
                    return;
                }
                _spectrum.SetSpectrum(_engine.Player?.Spectrum());
            }
            catch
            {
            }
        }

        void SetImage(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                _coverUrl = "";
                _cover.Source = null;
                _dockCover.Source = null;
                return;
            }
            if (url == _coverUrl)
            {
                return;
            }
            _coverUrl = url;
            try
            {
                BitmapImage image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(url, UriKind.Absolute);
                image.CacheOption = BitmapCacheOption.OnDemand;
                image.DecodePixelWidth = 360;
                image.EndInit();
                _cover.Source = image;
                _dockCover.Source = image;
            }
            catch
            {
                // A failed load must not pin the bad URL: the next tick can retry, and the
                // transport must not keep the previous track's art beside a cleared main cover.
                _coverUrl = "";
                _cover.Source = null;
                _dockCover.Source = null;
            }
        }

        void OpenLogin()
        {
            if (_login == null || !_login.IsVisible)
            {
                _login = new LoginWindow(_engine) { Owner = Window.GetWindow(this) };
                _login.Closed += delegate { _login = null; };
                _login.Show();
            }
            else
            {
                _login.Activate();
            }
        }

        static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        /// <summary>Sixteen thin bars of the manager's yellow: the same bands the mod draws in
        /// game, read from the player's own spectrum.</summary>
        sealed class SpectrumBars : FrameworkElement
        {
            readonly double[] _levels = new double[16];
            readonly double[] _shown = new double[16];
            readonly Brush _fill = Theme.Yellow;
            readonly Brush _empty = Theme.Grid;
            bool _attached;

            public SpectrumBars()
            {
                SnapsToDevicePixels = true;
                IsHitTestVisible = false;
                // The PCM bands arrive at 40 Hz; easing them every display frame makes the
                // motion continuous instead of stepping. CompositionTarget fires per frame.
                CompositionTarget.Rendering += OnFrame;
                _attached = true;
            }

            public void Detach()
            {
                if (_attached)
                {
                    CompositionTarget.Rendering -= OnFrame;
                    _attached = false;
                }
            }

            void OnFrame(object sender, EventArgs e)
            {
                if (!IsVisible)
                {
                    return;
                }
                Window host = Window.GetWindow(this);
                if (host != null && !host.IsActive)
                {
                    return;
                }
                bool changed = false;
                for (int i = 0; i < _levels.Length; i++)
                {
                    double target = _levels[i];
                    double current = _shown[i];
                    double next = current + (target - current) * (target > current ? 0.50 : 0.16);
                    if (Math.Abs(next - target) < 0.004)
                    {
                        next = target;
                    }
                    if (Math.Abs(next - current) > 0.001)
                    {
                        _shown[i] = next;
                        changed = true;
                    }
                }
                if (changed)
                {
                    InvalidateVisual();
                }
            }

            public void SetSpectrum(string hex)
            {
                for (int i = 0; i < _levels.Length; i++)
                {
                    double value = 0.0;
                    if (!string.IsNullOrEmpty(hex) && hex.Length >= (i + 1) * 2)
                    {
                        try
                        {
                            value = Convert.ToByte(hex.Substring(i * 2, 2), 16) / 255.0;
                        }
                        catch
                        {
                            value = 0.0;
                        }
                    }
                    _levels[i] = value;
                }
            }

            protected override void OnRender(DrawingContext dc)
            {
                double width = ActualWidth;
                double height = ActualHeight;
                if (width <= 0.0 || height <= 0.0)
                {
                    return;
                }
                double gap = 3.0;
                double barWidth = Math.Max(2.0, (width - gap * (_levels.Length - 1)) / _levels.Length);
                dc.DrawRectangle(_empty, null, new Rect(0.0, height - 1.0, width, 1.0));
                for (int i = 0; i < _levels.Length; i++)
                {
                    double x = i * (barWidth + gap);
                    dc.DrawRectangle(_empty, null, new Rect(x, height - 3.0, barWidth, 1.0));
                    if (_shown[i] > 0.005)
                    {
                        double level = Math.Min(1.0, _shown[i] * 1.35);
                        double barHeight = Math.Max(2.0, level * (height - 2.0));
                        dc.DrawRectangle(_fill, null, new Rect(x, height - barHeight, barWidth, barHeight));
                    }
                }
            }
        }
    }
}

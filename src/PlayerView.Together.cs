using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Hd2Qd.HD2Music
{
    /// <summary>
    /// The sixth tab: the listening room the game draws behind F7, rebuilt in the manager with
    /// the same state and the same commands. The page never talks to the network; it renders
    /// <see cref="RoomView"/> and calls <see cref="Engine.RoomAct"/>, so the in-game UI and this
    /// one stay one implementation.
    /// </summary>
    public sealed partial class PlayerView
    {
        Grid _togetherIdle;
        Grid _togetherRoom;

        TextBlock _roomNotice;
        TextBlock _roomInvite;
        TextBlock _roomChatCount;
        TextBlock _roomMemberHint;
        TextBlock _roomSuggestHint;
        TextBlock _roomLobbyHint;
        TextBlock _roomNickHint;
        StackPanel _roomLobbyEmpty;
        Button _roomRejoin;
        FrameworkElement _roomJoin;
        Button _roomCreate;
        Button _roomRefresh;
        Button _roomSaveNick;

        TextBox _roomInviteInput;
        TextBox _roomNickInput;
        TextBox _roomChatInput;
        TextBox _roomTitleInput;

        ListBox _roomQueueList;
        ListBox _roomChatList;
        ListBox _roomLobbyList;
        int _roomQueueCurrentRow = -1;
        Button _roomChatLatest;
        Button _roomQueueCurrent;

        StackPanel _roomMembers;
        StackPanel _roomSuggestions;

        // A click flips the CheckBox now; the room worker acknowledges it one ntfy round-trip
        // later. Until that ack reaches the snapshot, a 300 ms refresh must leave the clicked
        // value alone, or the box visibly flickers back to the stale state.
        readonly Dictionary<CheckBox, bool?> _togglePending = new Dictionary<CheckBox, bool?>();

        CheckBox _roomAutoTick;
        CheckBox _roomPublicTick;
        CheckBox _roomVoteTick;
        CheckBox _roomRequestTick;
        CheckBox _roomReviewTick;

        Button _roomFollow;
        Button _roomDeny;
        Button _roomSend;
        Button _roomChatPaste;
        Button _roomVote;
        Button _roomConfirm;
        Button _roomCopy;
        Button _roomQueuePrev;
        Button _roomQueueNext;
        Button _roomReconnect;
        Button _roomLeave;
        bool _roomQueueRequested;

        Border _roomReconnectBar;
        FrameworkElement _hostOnly;
        FrameworkElement _roomSettingsCard;
        Border _roomPendingCard;
        TranslateTransform _roomPendingSlide;
        bool _roomPendingShown;

        string _roomSignature = "";
        string _roomQueueSignature = "";
        bool _roomSync;

        const int RoomChatLimit = 120;

        /// <summary>The chat line fits the protocol's own limit (120 characters). Counted the
        /// way the helper counts it — one UTF-16 unit per character — so a paste that passes
        /// here is accepted there.</summary>
        internal static bool RoomChatAllowed(string text)
        {
            return text != null && text.Trim().Length > 0 && text.Trim().Length <= RoomChatLimit;
        }

        FrameworkElement TogetherPage()
        {
            _togetherIdle = BuildRoomIdle();
            _togetherRoom = BuildRoomBody();
            _togetherIdle.Visibility = Visibility.Visible;
            _togetherRoom.Visibility = Visibility.Collapsed;
            Grid page = new Grid();
            page.Children.Add(_togetherIdle);
            page.Children.Add(_togetherRoom);
            return page;
        }

        // ------------------------------------------------------------------ idle

        /// <summary>Every control on the lobby's single row is this tall, so the input, the
        /// split button, create and refresh sit on one baseline.</summary>
        const double RoomBarHeight = 28.0;

        /// <summary>The transport is a floating card in the same grid row as every page, so a
        /// page has to reserve its own bottom space. Without this the chat entry lands under
        /// the dock: it is laid out, but the player can never click it.</summary>
        const double RoomDockReserve = 0.0;

        Grid BuildRoomIdle()
        {
            Grid page = new Grid();

            Grid body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            DockPanel head = new DockPanel { Margin = new Thickness(0.0, 0.0, 0.0, 12.0), LastChildFill = false };
            head.Children.Add(SectionLabel("TOGETHER / LOBBY"));

            _roomInviteInput = new TextBox
            {
                Style = Theme.S("Input"),
                Tag = "粘贴 96 位邀请码",
                ToolTip = "好友码是一串 96 位十六进制字符",
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _roomInviteInput.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    if (_engine.IsLockedOut)
                    {
                        return;
                    }
                    _engine.RoomAct("join", _roomInviteInput.Text);
                }
            };

            FrameworkElement join = BuildJoinButton();
            _roomJoin = join;
            _roomCreate = new Button
            {
                Content = "创建房间",
                Style = Theme.S("Ghost"),
                Foreground = Theme.Yellow,
                BorderBrush = Theme.Yellow,
                Padding = new Thickness(16.0, 0.0, 16.0, 0.0),
                FontSize = 11.0,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _roomCreate.Click += delegate
            {
                if (_engine.IsLockedOut)
                {
                    return;
                }
                _engine.RoomAct("create");
            };
            _roomRefresh = RoomBarButton("刷新", delegate
            {
                if (_engine.IsLockedOut)
                {
                    return;
                }
                _engine.RoomAct("lobby");
            });

            // Invite, both ways in and the page actions share one 28px line, 8px apart.
            FrameworkElement inviteRow = UiComponents.InputActionRow(_roomInviteInput, join, _roomCreate, _roomRefresh);
            inviteRow.Width = 660.0;
            DockPanel.SetDock(inviteRow, Dock.Right);
            head.Children.Add(inviteRow);
            body.Children.Add(head);

            Grid nick = new Grid { Margin = new Thickness(0.0, 0.0, 0.0, 12.0) };
            nick.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nick.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240.0) });
            nick.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nick.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            nick.Children.Add(new TextBlock
            {
                Text = "昵称",
                FontSize = 11.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0.0, 0.0, 16.0, 0.0)
            });
            _roomNickInput = new TextBox
            {
                Height = RoomBarHeight,
                MinHeight = RoomBarHeight,
                Width = 240.0,
                Style = Theme.S("Input"),
                Tag = "填写昵称",
                ToolTip = "房间里的名字会自动加上「（离线插件）」",
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _roomNickInput.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    if (_engine.IsLockedOut)
                    {
                        return;
                    }
                    _engine.SetRoomNickname(_roomNickInput.Text);
                }
            };
            Grid.SetColumn(_roomNickInput, 1);
            nick.Children.Add(_roomNickInput);

            _roomSaveNick = RoomBarButton("保存昵称", delegate
            {
                if (_engine.IsLockedOut)
                {
                    return;
                }
                _engine.SetRoomNickname(_roomNickInput.Text);
            });
            _roomSaveNick.Margin = new Thickness(8.0, 0.0, 12.0, 0.0);
            Grid.SetColumn(_roomSaveNick, 2);
            nick.Children.Add(_roomSaveNick);

            _roomNickHint = new TextBlock
            {
                Text = "显示为：" + _engine.RoomName,
                FontSize = 11.0,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_roomNickHint, 3);
            nick.Children.Add(_roomNickHint);
            Grid.SetRow(nick, 1);
            body.Children.Add(nick);

            _roomLobbyList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row")
            };
            _roomLobbyList.MouseLeftButtonUp += delegate
            {
                if (_roomLobbyList.SelectedItem is ListBoxItem item && item.Tag is string invitation)
                {
                    if (_engine.IsLockedOut)
                    {
                        return;
                    }
                    _engine.RoomAct("lobby_join", invitation);
                }
            };
            _roomLobbyList.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if ((e.Key == Key.Enter || e.Key == Key.Space)
                    && _roomLobbyList.SelectedItem is ListBoxItem item && item.Tag is string invitation)
                {
                    if (_engine.IsLockedOut)
                    {
                        e.Handled = true;
                        return;
                    }
                    _engine.RoomAct("lobby_join", invitation);
                    e.Handled = true;
                }
            };
            Grid listHost = new Grid();
            listHost.Children.Add(_roomLobbyList);
            _roomLobbyEmpty = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 420.0
            };
            _roomLobbyHint = new TextBlock
            {
                Text = "还没有公开房间。也可以让好友把邀请码发给你。",
                FontSize = 12.0,
                Foreground = Theme.Muted,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            };
            _roomLobbyEmpty.Children.Add(_roomLobbyHint);
            foreach (string line in new[]
            {
                "房间只同步“放哪首、到哪了”，不转发音频。",
                "VIP 歌曲需要各自的账号有 VIP。",
                "房主退出后原房间失效，除非房主在本机重新开房。"
            })
            {
                _roomLobbyEmpty.Children.Add(new TextBlock
                {
                    Text = line,
                    FontSize = 11.0,
                    LineHeight = 18.0,
                    Foreground = Theme.Muted,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0.0, 6.0, 0.0, 0.0)
                });
            }
            _roomRejoin = RoomBarButton("重新加入上次房间", delegate
            {
                if (_engine.IsLockedOut)
                {
                    return;
                }
                _engine.RoomAct("rejoin");
            });
            _roomRejoin.Margin = new Thickness(0.0, 14.0, 0.0, 0.0);
            _roomRejoin.Visibility = Visibility.Collapsed;
            _roomLobbyEmpty.Children.Add(_roomRejoin);
            listHost.Children.Add(_roomLobbyEmpty);
            Grid.SetRow(listHost, 2);
            body.Children.Add(listHost);

            Border card = Theme.Card(body, 14);
            page.Children.Add(card);
            return page;
        }

        Button RoomBarButton(string text, Action action)
        {
            Button button = new Button
            {
                Content = text,
                Style = Theme.S("Ghost"),
                Height = RoomBarHeight,
                MinHeight = RoomBarHeight,
                Padding = new Thickness(12.0, 0.0, 12.0, 0.0),
                FontSize = 11.0,
                VerticalAlignment = VerticalAlignment.Center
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

        /// <summary>One button, two ways in: the shared hover split puts 粘贴并加入 behind the
        /// face and keeps the pop-up clickable with its 220ms delayed close.</summary>
        FrameworkElement BuildJoinButton()
        {
            return UiComponents.SplitActionButton("加入房间",
                delegate { if (_engine.IsLockedOut) return; _engine.RoomAct("join", _roomInviteInput.Text); },
                "粘贴并加入",
                delegate { if (_engine.IsLockedOut) return; _engine.RoomAct("join_clipboard"); }, RoomBarHeight);
        }

        // ------------------------------------------------------------------ in a room

        Grid BuildRoomBody()
        {
            Grid page = new Grid { Margin = new Thickness(0.0, 0.0, 0.0, RoomDockReserve) };
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14.0) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320.0) });

            Grid left = new Grid();
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(196.0) });

            DockPanel head = new DockPanel { Margin = new Thickness(0.0, 0.0, 0.0, 12.0), LastChildFill = false };
            head.Children.Add(SectionLabel("TOGETHER / ROOM"));
            StackPanel headActions = new StackPanel { Orientation = Orientation.Horizontal };
            _roomReconnect = GhostButton("重新连接", delegate { _engine.RoomAct("reconnect"); });
            headActions.Children.Add(_roomReconnect);
            _roomLeave = GhostButton("离开房间", delegate { _engine.RoomAct("leave"); });
            headActions.Children.Add(_roomLeave);
            DockPanel.SetDock(headActions, Dock.Right);
            head.Children.Add(headActions);
            left.Children.Add(head);

            _roomNotice = Mono("", 10.0, Theme.Muted);
            _roomNotice.TextTrimming = TextTrimming.CharacterEllipsis;
            _roomNotice.Margin = new Thickness(0.0, 0.0, 0.0, 8.0);
            _roomNotice.Visibility = Visibility.Collapsed;
            Grid.SetRow(_roomNotice, 1);
            left.Children.Add(_roomNotice);

            _roomReconnectBar = new Border
            {
                Background = Theme.Ground700,
                BorderBrush = Theme.Yellow,
                BorderThickness = new Thickness(2.0, 0.0, 0.0, 0.0),
                Padding = new Thickness(10.0, 6.0, 10.0, 6.0),
                Margin = new Thickness(0.0, 0.0, 0.0, 10.0),
                Visibility = Visibility.Collapsed,
                Child = Mono("房间正在重连…", 10.0, Theme.Yellow)
            };
            Grid.SetRow(_roomReconnectBar, 2);
            left.Children.Add(_roomReconnectBar);

            Grid queueHost = BuildQueueHost();
            Grid.SetRow(queueHost, 3);
            left.Children.Add(queueHost);
            Grid chatHost = BuildChatHost();
            Grid.SetRow(chatHost, 4);
            left.Children.Add(chatHost);

            Grid.SetColumn(left, 0);
            page.Children.Add(left);

            ScrollViewer rail = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = BuildRail()
            };
            Grid.SetColumn(rail, 2);
            page.Children.Add(rail);
            return page;
        }

        /// <summary>The room's only interaction that is not in a card of its own: it rides
        /// above the shared transport, right-aligned, and slides in from the right edge when
        /// the host sends a play request. The song and progress already live in the transport,
        /// so this card carries the decision and nothing that duplicates it.</summary>
        const double RoomPendingAboveDock = 100.0;
        const double RoomPendingOffscreen = 360.0;

        Border BuildRoomPendingCard()
        {
            _roomPendingSlide = new TranslateTransform(RoomPendingOffscreen, 0.0);
            StackPanel actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            _roomFollow = GhostButton("跟随播放", delegate { _engine.RoomAct("accept", _lastPending); });
            actions.Children.Add(_roomFollow);
            _roomDeny = GhostButton("拒绝", delegate { _engine.RoomAct("deny", _lastPending); });
            actions.Children.Add(_roomDeny);
            _roomAutoTick = new CheckBox
            {
                Content = "自动接受",
                Style = Theme.S("Chip"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6.0, 0.0, 0.0, 0.0)
            };
            _roomAutoTick.Click += delegate
            {
                if (!_roomSync)
                {
                    if (_engine.IsLockedOut)
                    {
                        // The helper owns the lock: RoomAct refuses the command and the mirror
                        // never acks a local flip, so put the tick back instead of latching it.
                        _roomAutoTick.IsChecked = !(_roomAutoTick.IsChecked == true);
                        return;
                    }
                    _togglePending[_roomAutoTick] = _roomAutoTick.IsChecked == true;
                    _engine.RoomAct("auto", _roomAutoTick.IsChecked == true ? "1" : "0");
                }
            };
            actions.Children.Add(_roomAutoTick);
            return new Border
            {
                Background = Theme.Ground700,
                BorderBrush = Theme.Yellow,
                BorderThickness = new Thickness(2.0, 0.0, 0.0, 0.0),
                Padding = new Thickness(12.0, 8.0, 12.0, 8.0),
                Margin = new Thickness(0.0, 0.0, 12.0, RoomPendingAboveDock),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                RenderTransform = _roomPendingSlide,
                Visibility = Visibility.Collapsed,
                Child = actions
            };
        }

        /// <summary>Only on a state change: a 300 ms refresh that restarted the animation
        /// every tick would leave the card permanently halfway off-screen.</summary>
        void ShowRoomPending(bool show)
        {
            if (show == _roomPendingShown) return;
            _roomPendingShown = show;
            double from = _roomPendingSlide.X;
            _roomPendingSlide.BeginAnimation(TranslateTransform.XProperty, null);
            _roomPendingSlide.X = from;
            double to = show ? 0.0 : RoomPendingOffscreen;
            var slide = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(show ? 220.0 : 160.0))
            {
                EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            if (show)
            {
                _roomPendingCard.Visibility = Visibility.Visible;
            }
            else
            {
                slide.Completed += delegate
                {
                    _roomPendingSlide.X = RoomPendingOffscreen;
                    _roomPendingCard.Visibility = Visibility.Collapsed;
                };
            }
            _roomPendingSlide.BeginAnimation(TranslateTransform.XProperty, slide);
        }

        Grid BuildQueueHost()
        {
            Grid host = new Grid();
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            DockPanel head = new DockPanel { Margin = new Thickness(0.0, 0.0, 0.0, 8.0), LastChildFill = false };
            head.Children.Add(SectionLabel("ROOM QUEUE"));
            StackPanel pager = new StackPanel { Orientation = Orientation.Horizontal };
            _roomQueuePrev = RoomBarButton("上一页", delegate { _engine.RoomAct("queue_page", (-RoomPacket.QueueLimit).ToString()); });
            pager.Children.Add(_roomQueuePrev);
            _roomQueueNext = RoomBarButton("下一页", delegate { _engine.RoomAct("queue_page", RoomPacket.QueueLimit.ToString()); });
            pager.Children.Add(_roomQueueNext);
            _roomQueueCurrent = RoomBarButton("回当前", ScrollRoomQueueToCurrent);
            _roomQueueCurrent.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
            pager.Children.Add(_roomQueueCurrent);
            DockPanel.SetDock(pager, Dock.Right);
            head.Children.Add(pager);
            host.Children.Add(head);

            _roomQueueList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row")
            };
            Grid.SetRow(_roomQueueList, 1);
            host.Children.Add(_roomQueueList);
            return host;
        }

        Grid BuildChatHost()
        {
            Grid host = new Grid();
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            DockPanel head = new DockPanel { LastChildFill = false };
            head.Children.Add(SectionLabel("房间聊天"));
            StackPanel chatHead = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            _roomChatCount = Mono("0/" + RoomChatLimit, 9.0, Theme.Muted);
            _roomChatCount.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
            chatHead.Children.Add(_roomChatCount);
            _roomChatLatest = RoomBarButton("回到最新", ScrollRoomChatToLatest);
            chatHead.Children.Add(_roomChatLatest);
            DockPanel.SetDock(chatHead, Dock.Right);
            head.Children.Add(chatHead);
            host.Children.Add(head);

            _roomChatList = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0.0),
                ItemContainerStyle = Theme.S("Row"),
                Margin = new Thickness(0.0, 6.0, 0.0, 6.0)
            };
            Grid.SetRow(_roomChatList, 1);
            host.Children.Add(_roomChatList);

            Grid entry = new Grid();
            entry.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            entry.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            entry.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _roomChatInput = new TextBox
            {
                Height = RoomBarHeight,
                MinHeight = RoomBarHeight,
                Style = Theme.S("Input"),
                Tag = "说点什么，回车发送",
                Margin = new Thickness(0.0, 0.0, 8.0, 0.0)
            };
            _roomChatInput.TextChanged += delegate { UpdateRoomChatCount(); };
            _roomChatInput.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    SendRoomChat();
                }
            };
            entry.Children.Add(_roomChatInput);
            _roomChatPaste = RoomBarButton("粘贴", delegate { _engine.RoomAct("chat_clipboard"); });
            _roomChatPaste.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
            Grid.SetColumn(_roomChatPaste, 1);
            entry.Children.Add(_roomChatPaste);
            _roomSend = RoomBarButton("发送", SendRoomChat);
            _roomSend.Foreground = Theme.Yellow;
            _roomSend.BorderBrush = Theme.Yellow;
            Grid.SetColumn(_roomSend, 2);
            entry.Children.Add(_roomSend);
            Grid.SetRow(entry, 2);
            host.Children.Add(entry);
            UpdateRoomChatCount();
            return host;
        }

        void SendRoomChat()
        {
            if (_engine.IsLockedOut || !RoomChatAllowed(_roomChatInput.Text))
            {
                return;
            }
            // RoomAct's chat/title arguments are hex-encoded on the game side; encode UI text
            // the same way, or a raw value like "123456" would be decoded as UTF-8 bytes.
            _engine.RoomAct("chat", RoomHex.Lower(Encoding.UTF8.GetBytes(_roomChatInput.Text.Trim())));
            // Only a command the plugin actually accepted may clear the draft: when the helper
            // owns the lock the click is refused and the typed line must survive.
            _roomChatInput.Clear();
        }

        void UpdateRoomChatCount()
        {
            int length = _roomChatInput.Text == null ? 0 : _roomChatInput.Text.Trim().Length;
            _roomChatCount.Text = length + "/" + RoomChatLimit;
            _roomChatCount.Foreground = length > RoomChatLimit ? Theme.Yellow : Theme.Muted;
            if (_roomSend != null)
            {
                _roomSend.IsEnabled = !_engine.IsLockedOut && RoomChatAllowed(_roomChatInput.Text);
            }
        }

        FrameworkElement BuildRail()
        {
            StackPanel rail = new StackPanel();

            StackPanel room = new StackPanel();
            room.Children.Add(SectionLabel("ROOM"));
            Grid title = new Grid { Margin = new Thickness(0.0, 12.0, 0.0, 0.0) };
            title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            TextBlock badge = Mono("HOST", 9.0, Theme.Yellow);
            badge.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
            title.Children.Add(badge);
            _roomInvite = Mono("", 9.0, Theme.Muted);
            _roomInvite.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(_roomInvite, 1);
            title.Children.Add(_roomInvite);
            room.Children.Add(title);

            _roomCopy = GhostButton("复制邀请码", delegate { _engine.RoomAct("copy"); });
            _roomCopy.Margin = new Thickness(0.0, 10.0, 0.0, 0.0);
            room.Children.Add(_roomCopy);

            room.Children.Add(new TextBlock
            {
                Text = "成员",
                FontSize = 11.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(0.0, 14.0, 0.0, 6.0)
            });
            _roomMembers = new StackPanel();
            room.Children.Add(_roomMembers);
            _roomMemberHint = new TextBlock { Text = "", FontSize = 11.0, Foreground = Theme.Muted };
            room.Children.Add(_roomMemberHint);

            Border roomCard = Theme.Card(room, 14);
            roomCard.Margin = new Thickness(0.0, 0.0, 0.0, 12.0);
            rail.Children.Add(roomCard);

            StackPanel host = new StackPanel();
            host.Children.Add(SectionLabel("SUGGESTIONS"));
            _roomSuggestions = new StackPanel { Margin = new Thickness(0.0, 10.0, 0.0, 0.0) };
            host.Children.Add(_roomSuggestions);
            _roomSuggestHint = new TextBlock
            {
                Text = "还没有好友点歌",
                FontSize = 11.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
            };
            host.Children.Add(_roomSuggestHint);
            host.Children.Add(new TextBlock
            {
                Text = "投票跳歌",
                FontSize = 11.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(0.0, 14.0, 0.0, 6.0)
            });
            StackPanel vote = new StackPanel { Orientation = Orientation.Horizontal };
            _roomVote = GhostButton("投票", delegate { _engine.RoomAct("vote"); });
            vote.Children.Add(_roomVote);
            _roomConfirm = GhostButton("确认跳歌", delegate { _engine.RoomAct("confirm_skip"); });
            vote.Children.Add(_roomConfirm);
            host.Children.Add(vote);

            _hostOnly = Theme.Card(host, 14);
            ((Border)_hostOnly).Margin = new Thickness(0.0, 0.0, 0.0, 12.0);
            rail.Children.Add(_hostOnly);

            StackPanel settings = new StackPanel();
            settings.Children.Add(SectionLabel("SETTINGS"));
            _roomVoteTick = RoomToggle(settings, "允许投票跳歌", "vote_setting");
            _roomRequestTick = RoomToggle(settings, "允许好友点歌", "request_setting");
            _roomReviewTick = RoomToggle(settings, "点歌需要审核", "review_setting");
            _roomPublicTick = RoomToggle(settings, "公开房间", "public");
            _roomPublicTick.ToolTip = "公开后其他玩家可以在大厅看到这个房间";

            TextBlock nameLabel = new TextBlock
            {
                Text = "房名",
                FontSize = 11.0,
                Foreground = Theme.Muted,
                Margin = new Thickness(0.0, 10.0, 0.0, 6.0)
            };
            settings.Children.Add(nameLabel);
            _roomTitleInput = new TextBox
            {
                Height = 28.0,
                Style = Theme.S("Input"),
                Tag = "房间名称（最多 32 字）"
            };
            _roomTitleInput.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Return)
                {
                    _engine.RoomAct("title", RoomHex.Lower(Encoding.UTF8.GetBytes(
                        string.IsNullOrEmpty(_roomTitleInput.Text) ? "-" : _roomTitleInput.Text)));
                }
            };
            settings.Children.Add(_roomTitleInput);

            _roomSettingsCard = Theme.Card(settings, 14);
            rail.Children.Add(_roomSettingsCard);
            return rail;
        }

        CheckBox RoomToggle(Panel parent, string label, string action)
        {
            CheckBox tick = new CheckBox
            {
                Content = label,
                Style = Theme.S("Tick"),
                Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
            };
            tick.Click += delegate
            {
                if (!_roomSync)
                {
                    if (_engine.IsLockedOut)
                    {
                        // The helper owns the lock: RoomAct refuses the command and the mirror
                        // never acks a local flip, so put the tick back instead of latching it.
                        tick.IsChecked = !(tick.IsChecked == true);
                        return;
                    }
                    _togglePending[tick] = tick.IsChecked == true;
                    _engine.RoomAct(action, tick.IsChecked == true ? "1" : "0");
                }
            };
            parent.Children.Add(tick);
            return tick;
        }

        // ------------------------------------------------------------------ refresh

        void RefreshTogether(UiState state)
        {
            RoomView room = state.Room ?? new RoomView();
            bool inRoom = room.InRoom;
            // the card is a root-level sibling of the transport, not a child of this tab:
            // hide it when another tab is showing, or it would float over the whole window
            bool pending = inRoom && _page == "together" && !string.IsNullOrEmpty(room.PendingNonce);
            ShowRoomPending(pending);
            _togetherIdle.Visibility = inRoom ? Visibility.Collapsed : Visibility.Visible;
            _togetherRoom.Visibility = inRoom ? Visibility.Visible : Visibility.Collapsed;
            if (!inRoom)
            {
                _roomQueueRequested = false;
                RefreshLobby(room);
                return;
            }
            RefreshRoom(room);
        }

        void RefreshLobby(RoomView room)
        {
            // While the helper owns the lock the lobby is read-only too: RoomAct refuses every
            // lobby command and SetRoomNickname must not write files or queue room work, so the
            // controls must not look live. Only the viewport updates below still run.
            bool locked = _engine.IsLockedOut;
            _roomInviteInput.IsEnabled = !locked;
            _roomJoin.IsEnabled = !locked;
            _roomCreate.IsEnabled = !locked;
            _roomRefresh.IsEnabled = !locked;
            _roomRejoin.IsEnabled = !locked;
            _roomNickInput.IsEnabled = !locked;
            _roomSaveNick.IsEnabled = !locked;
            _roomLobbyList.IsEnabled = !locked;
            if (!_roomNickInput.IsKeyboardFocusWithin && _roomNickInput.Text != _engine.RoomNickname)
            {
                _roomNickInput.Text = _engine.RoomNickname;
            }
            _roomNickHint.Text = I18n.Text("显示为：") + _engine.RoomName;
            // the row text ("N 人", "加入") is composed from I18n.Text, so a language switch
            // must rebuild the list; the signature alone would keep the old language.
            // Invitation ids (and their visible labels) are part of the signature: a refresh that
            // swaps one room for another keeps the count, but every row's tag must change.
            List<LobbyRoom> rooms = room.LobbyRooms ?? new List<LobbyRoom>();
            var rows = new StringBuilder();
            foreach (LobbyRoom entry in rooms)
            {
                rows.Append(entry.Invitation).Append('|').Append(entry.Host)
                    .Append('|').Append(entry.Title).Append('|').Append(entry.Members)
                    .Append('|').Append(entry.Track).Append(';');
            }
            string signature = room.LobbyState + "|" + rooms.Count + "|" + I18n.CurrentLang + "|" + rows.ToString();
            if (signature != _roomSignature)
            {
                _roomSignature = signature;
                _roomLobbyList.Items.Clear();
                foreach (LobbyRoom entry in rooms)
                {
                    _roomLobbyList.Items.Add(ReadyRow(new ListBoxItem
                    {
                        Tag = entry.Invitation,
                        Content = LobbyRow(entry)
                    }));
                }
            }
            _roomLobbyEmpty.Visibility = (room.LobbyRooms == null || room.LobbyRooms.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
            _roomLobbyHint.Text = room.LobbyState == "loading" ? I18n.Text("正在读取大厅…")
                : room.LobbyState == "error"
                    ? ((room.LobbyRooms != null && room.LobbyRooms.Count > 0)
                        ? I18n.Text("大厅暂不可用，显示上次结果。") : I18n.Text("大厅读取失败，请稍后重试。"))
                    : I18n.Text("还没有公开房间。也可以让好友把邀请码发给你。");
            _roomRejoin.Visibility = string.IsNullOrEmpty(room.LastInvitation)
                ? Visibility.Collapsed : Visibility.Visible;
        }

        FrameworkElement LobbyRow(LobbyRoom entry)
        {
            Grid row = new Grid { Height = 44.0 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70.0) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44.0) });
            StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(entry.Title) ? entry.Host : entry.Title,
                FontSize = 12.0,
                Foreground = Theme.Ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Tag = "raw"
            });
            words.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(entry.Track) ? entry.Host : (entry.Host + " · " + entry.Track),
                FontSize = 9.5,
                Foreground = Theme.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Tag = "raw"
            });
            row.Children.Add(words);
            TextBlock people = Mono(entry.Members + I18n.Text(" 人"), 9.0, Theme.Muted);
            people.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(people, 1);
            row.Children.Add(people);
            TextBlock join = Mono(I18n.Text("加入"), 9.0, Theme.Muted);
            join.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(join, 2);
            row.Children.Add(join);
            return row;
        }

        void RefreshRoom(RoomView room)
        {
            // While the helper owns the lock the room page is read-only: RoomAct refuses every
            // command, so controls must not look live, local toggles must not latch, and no
            // command (not even the first queue request) may be issued.
            bool locked = _engine.IsLockedOut;
            if (locked)
            {
                _togglePending.Clear();
            }
            else if (!_roomQueueRequested)
            {
                // First in-room frame: ask once for the queue window (host: the row playing now;
                // guest: the live host window).
                _roomQueueRequested = true;
                _engine.RoomAct("queue", "0");
            }
            _roomReconnectBar.Visibility = room.Reconnecting ? Visibility.Visible : Visibility.Collapsed;
            _roomNotice.Text = room.Notice ?? "";
            _roomNotice.Visibility = string.IsNullOrEmpty(room.Notice) ? Visibility.Collapsed : Visibility.Visible;
            _roomInvite.Text = room.IsHost
                ? (string.IsNullOrEmpty(room.Title) ? I18n.Text("房间未命名") : room.Title)
                : I18n.Text("已加入房间");
            _roomCopy.Visibility = room.IsHost ? Visibility.Visible : Visibility.Collapsed;
            _hostOnly.Visibility = room.IsHost ? Visibility.Visible : Visibility.Collapsed;
            _roomSettingsCard.Visibility = room.IsHost ? Visibility.Visible : Visibility.Collapsed;
            _roomConfirm.Visibility = room.IsHost ? Visibility.Visible : Visibility.Collapsed;

            _roomSync = true;
            SetToggle(_roomAutoTick, room.Auto);
            SetToggle(_roomVoteTick, room.VotingOn);
            SetToggle(_roomRequestTick, room.RequestsOn);
            SetToggle(_roomReviewTick, room.ReviewOn);
            SetToggle(_roomPublicTick, room.Public);
            if (!_roomTitleInput.IsKeyboardFocusWithin)
            {
                _roomTitleInput.Text = room.Title ?? "";
            }
            if (!_roomChatInput.IsKeyboardFocusWithin && !string.IsNullOrEmpty(room.ChatDraft) && _roomChatInput.Text.Length == 0)
            {
                _roomChatInput.Text = room.ChatDraft;
            }
            _roomSync = false;

            _roomFollow.IsEnabled = !locked && !string.IsNullOrEmpty(room.PendingNonce);
            _roomDeny.IsEnabled = !locked && !string.IsNullOrEmpty(room.PendingNonce);
            _roomCopy.IsEnabled = !locked;
            _roomVote.IsEnabled = !locked;
            _roomConfirm.IsEnabled = !locked;
            _roomChatPaste.IsEnabled = !locked;
            _roomSend.IsEnabled = !locked && RoomChatAllowed(_roomChatInput.Text);
            _roomQueuePrev.IsEnabled = !locked;
            _roomQueueNext.IsEnabled = !locked;
            _roomReconnect.IsEnabled = !locked;
            _roomLeave.IsEnabled = !locked;
            _roomChatInput.IsEnabled = !locked;
            _roomTitleInput.IsEnabled = !locked;
            _lastPending = room.PendingNonce ?? "";

            RefreshRoomMembers(room);
            RefreshRoomSuggestions(room);
            RefreshRoomQueue(room);
            RefreshRoomChat(room);
        }

        void SetToggle(CheckBox tick, bool value)
        {
            bool? pending = _togglePending.TryGetValue(tick, out bool? wanted) ? wanted : (bool?)null;
            if (!pending.HasValue || pending.Value == value)
            {
                tick.IsChecked = value;
            }
            if (pending.HasValue && pending.Value == value)
            {
                _togglePending.Remove(tick);
            }
            tick.IsEnabled = !_engine.IsLockedOut;
        }

        string _lastPending = "";

        void RefreshRoomMembers(RoomView room)
        {
            List<RoomMember> members = room.Members ?? new List<RoomMember>();
            string signature = room.Role + "|" + members.Count + "|" + I18n.CurrentLang;
            foreach (RoomMember member in members)
            {
                signature += "|" + member.Role + member.Name + (member.Self ? "1" : "0");
            }
            _roomMemberHint.Text = members.Count == 0 ? I18n.Text("正在等待成员…") : "";
            if (_roomMembers.Tag as string == signature)
            {
                return;
            }
            _roomMembers.Tag = signature;
            _roomMembers.Children.Clear();
            foreach (RoomMember member in members)
            {
                Grid row = new Grid { Height = 24.0 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14.0) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Border dot = new Border
                {
                    Width = 6.0,
                    Height = 6.0,
                    Margin = new Thickness(0.0, 0.0, 8.0, 0.0),
                    Background = member.Role == "host" ? Theme.Yellow : Theme.Grid,
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(dot);
                TextBlock name = new TextBlock
                {
                    // the row is Tag=raw (the name is data), so the "(you)" marker is resolved
                    // here, and the language is part of the signature above
                    Text = member.Name + (member.Self ? I18n.Text("（你）") : ""),
                    FontSize = I18n.Size(member.Name, 11.5),
                    Foreground = member.Role == "host" ? Theme.Ink : Theme.Muted,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                };
                Grid.SetColumn(name, 1);
                row.Children.Add(name);
                if (member.Role == "host")
                {
                    TextBlock badge = Mono(I18n.Text("HOST"), 8.5, Theme.Yellow);
                    badge.Margin = new Thickness(6.0, 0.0, 0.0, 0.0);
                    Grid.SetColumn(badge, 2);
                    row.Children.Add(badge);
                }
                _roomMembers.Children.Add(row);
            }
        }

        void RefreshRoomSuggestions(RoomView room)
        {
            List<RoomSuggestion> items = room.Suggestions ?? new List<RoomSuggestion>();
            bool locked = _engine.IsLockedOut;
            string signature = "s" + items.Count + "|" + (locked ? "1" : "0");
            foreach (RoomSuggestion item in items)
            {
                signature += "|" + item.Nonce;
            }
            if (_roomSuggestions.Tag as string == signature)
            {
                return;
            }
            _roomSuggestions.Tag = signature;
            _roomSuggestions.Children.Clear();
            foreach (RoomSuggestion item in items)
            {
                StackPanel block = new StackPanel { Margin = new Thickness(0.0, 0.0, 0.0, 8.0) };
                block.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    FontSize = I18n.Size(item.Title, 11.5),
                    Foreground = Theme.Ink,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                block.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    FontSize = I18n.Size(item.Name, 9.5),
                    Foreground = Theme.Muted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                });
                StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0.0, 4.0, 0.0, 0.0) };
                string nonce = item.Nonce;
                Button add = SmallAction("队尾", delegate { _engine.RoomAct("suggest_add", nonce); });
                Button next = SmallAction("下一首", delegate { _engine.RoomAct("suggest_next", nonce); });
                Button deny = SmallAction("拒绝", delegate { _engine.RoomAct("suggest_deny", nonce); });
                add.IsEnabled = !locked;
                next.IsEnabled = !locked;
                deny.IsEnabled = !locked;
                actions.Children.Add(add);
                actions.Children.Add(next);
                actions.Children.Add(deny);
                // their content is a key: translate now and keep the raw key for the next pass
                I18n.Apply(actions);
                block.Children.Add(actions);
                _roomSuggestions.Children.Add(block);
            }
            _roomSuggestHint.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        Button SmallAction(string text, Action action)
        {
            Button button = GhostButton(text, action);
            button.Height = 24.0;
            button.MinHeight = 24.0;
            button.FontSize = 10.0;
            button.Padding = new Thickness(8.0, 0.0, 8.0, 0.0);
            button.Margin = new Thickness(0.0, 0.0, 6.0, 0.0);
            return button;
        }

        // UI navigation only: these move the viewport, never RoomAct or a queue command.

        /// <summary>A ListBox scrolls in logical rows while it virtualizes, and in device pixels
        /// once its ScrollViewer scrolls physically. ExtentHeight tells us which: it is the row
        /// count in the first case and count × row height in the second. Scaling a row index
        /// into the viewer's own unit keeps both jumps correct without a magic constant.</summary>
        static double RowInViewerUnits(ListBox list, ScrollViewer viewer, int index)
        {
            double perRow = list.Items.Count > 0 ? viewer.ExtentHeight / list.Items.Count : 1.0;
            if (perRow <= 1.0 + double.Epsilon)
            {
                return 1.0; // virtualized: offsets and viewport are logical rows
            }
            FrameworkElement item = index >= 0 && index < list.Items.Count ? list.Items[index] as FrameworkElement : null;
            if (item != null && item.ActualHeight > 0.0)
            {
                return item.ActualHeight;
            }
            return perRow;
        }

        void ScrollRoomChatToLatest()
        {
            ScrollViewer viewer = FindScrollViewer(_roomChatList);
            if (viewer == null || _roomChatList.Items.Count == 0)
            {
                return;
            }
            // the newest line sits at the end: scale the row count into the viewer's unit
            double row = RowInViewerUnits(_roomChatList, viewer, _roomChatList.Items.Count - 1);
            viewer.ScrollToVerticalOffset(Math.Max(0.0, _roomChatList.Items.Count * row - viewer.ViewportHeight));
        }

        void ScrollRoomQueueToCurrent()
        {
            ScrollViewer viewer = FindScrollViewer(_roomQueueList);
            if (viewer == null)
            {
                return;
            }
            for (int i = 0; i < _roomQueueList.Items.Count; i++)
            {
                if (_roomQueueList.Items[i] is ListBoxItem row && row.Tag is int number && number == _roomQueueCurrentRow)
                {
                    // center the current row in the viewport, in whatever unit the viewer uses
                    double height = RowInViewerUnits(_roomQueueList, viewer, i);
                    viewer.ScrollToVerticalOffset(Math.Max(0.0, i * height + height / 2.0 - viewer.ViewportHeight / 2.0));
                    return;
                }
            }
            // The rendered window is paged away from the current row: ask the room to reopen
            // its window at the current row (host: _queueFirst = 0, guest: drop the page).
            _engine.RoomAct("queue", "0");
        }

        void RefreshRoomQueue(RoomView room)
        {
            List<string> rows = room.QueueRows ?? new List<string>();
            string signature = room.QueueFirst + "|" + room.QueueTotal + "|" + room.QueueCurrent + "|"
                + room.QueuePending + "|" + room.QueueError + "|" + string.Join(",", rows);
            if (signature == _roomQueueSignature)
            {
                return;
            }
            _roomQueueSignature = signature;
            _roomQueueCurrentRow = room.QueueCurrent;
            _roomQueueList.Items.Clear();
            if (rows.Count == 0 && room.QueueError)
            {
                TextBlock failed = new TextBlock
                {
                    Text = "队列读取失败，请稍后重试",
                    FontSize = 11.0,
                    Foreground = Theme.Muted,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                _roomQueueList.Items.Add(ReadyRow(new ListBoxItem
                {
                    Content = failed, Height = 34.0, MinHeight = 34.0
                }));
                return;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                int number = room.QueueFirst + i;
                bool current = number == room.QueueCurrent;
                Grid row = new Grid { Height = 34.0 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36.0) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                row.Children.Add(Mono(current ? "▶" : number.ToString("00"), 9.0, current ? Theme.Yellow : Theme.Muted));
                TextBlock title = new TextBlock
                {
                    Text = rows[i],
                    Tag = "raw",
                    FontSize = 12.0,
                    Foreground = current ? Theme.Yellow : Theme.Ink,
                    FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(title, 1);
                row.Children.Add(title);
                _roomQueueList.Items.Add(ReadyRow(new ListBoxItem
                {
                    Tag = number,
                    Content = row,
                    Height = 34.0,
                    MinHeight = 34.0
                }));
            }
        }

        void RefreshRoomChat(RoomView room)
        {
            List<RoomChatLine> lines = room.Chat ?? new List<RoomChatLine>();
            string signature = "c" + lines.Count;
            foreach (RoomChatLine line in lines)
            {
                signature += "|" + line.Nonce + line.Text.Length;
            }
            if (_roomChatList.Tag as string == signature)
            {
                return;
            }
            _roomChatList.Tag = signature;
            _roomChatList.Items.Clear();
            foreach (RoomChatLine line in lines)
            {
                Grid row = new Grid { MinHeight = 22.0, Margin = new Thickness(0.0, 0.0, 0.0, 4.0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.0) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110.0) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                row.Children.Add(new Border
                {
                    Width = 3.0,
                    Background = line.Mine ? Theme.Yellow : Brushes.Transparent
                });
                TextBlock who = new TextBlock
                {
                    Text = line.Name,
                    FontSize = I18n.Size(line.Name, 10.5),
                    Foreground = line.Mine ? Theme.Yellow : Theme.Muted,
                    Margin = new Thickness(8.0, 0.0, 8.0, 0.0),
                    VerticalAlignment = VerticalAlignment.Top,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Tag = "raw"
                };
                Grid.SetColumn(who, 1);
                row.Children.Add(who);
                TextBlock text = new TextBlock
                {
                    Text = line.Text,
                    FontSize = I18n.Size(line.Text, 11.5),
                    Foreground = Theme.Ink,
                    TextWrapping = TextWrapping.Wrap,
                    Tag = "raw"
                };
                Grid.SetColumn(text, 2);
                row.Children.Add(text);
                _roomChatList.Items.Add(ReadyRow(new ListBoxItem { Content = row, Padding = new Thickness(0.0) }));
            }
            if (_roomChatList.Items.Count > 0)
            {
                _roomChatList.ScrollIntoView(_roomChatList.Items[_roomChatList.Items.Count - 1]);
            }
        }
    }
}

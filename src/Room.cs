using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Hd2Qd.HD2Music;

/// <summary>What the engine is playing right now, in the shape the v=2 play packet needs.
/// <c>Ready</c> is the track-ready gate: until the decoder actually has audio we keep the
/// previous room state rather than broadcasting a song nobody can hear yet.</summary>
internal sealed class RoomCue
{
	public string Song = "";
	public string Title = "";
	public string Artist = "";
	public long Epoch;
	public long PositionMs;
	public long TimeMs;
	public bool Playing;
	public bool Ready;
	public string Sender = "";
	public string Nonce = "";
	public string Kind = "play";
	public string Role = "";
	public string Name = "";
	public bool Enabled;
	public long Count;
	public long Needed;
}

/// <summary>One page of the host's queue, as the wire sees it.</summary>
internal sealed class RoomQueuePage
{
	public string Song = "";
	public int First = 1;
	public int Total;
	public string Order = "order";
	public List<string> Rows = new List<string>();
	public long TimeMs;
}

/// <summary>The playback half of a room, supplied by the engine. The room owns the protocol
/// and the ntfy thread; the engine owns the decoder and the local queue. Keeping that line
/// explicit is what lets the room be tested without a game, a login or a network.</summary>
internal interface IRoomHost
{
	string Name { get; set; }
	RoomCue Cue();
	RoomQueuePage Queue(int first, int limit);
	void Follow(RoomCue cue);
	void Pause(bool paused);
	void Skip();
	void Enqueue(string song, string title, bool next);
	void Notice(string text);
}

/// <summary>The room state machine ported from the helper's 1.3.0 block. Network work happens
/// on one worker thread: ntfy is long-polled, control messages are sent at most one per second,
/// and packets are validated on arrival. The UI only reads <see cref="Publish"/> output.</summary>
internal sealed class RoomSession : IDisposable
{
	const long PresenceMs = 270000L;
	const long ControlMs = 120000L;
	const long RequestMs = 45000L;
	const int QueueLimit = 12;
	const int ChatLimit = 24;
	const int OutboxLimit = 24;

	readonly IRoomHost _host;
	readonly object _gate = new object();
	readonly Queue<KeyValuePair<string, string>> _commands = new Queue<KeyValuePair<string, string>>();
	readonly Queue<KeyValuePair<long, string>> _outbox = new Queue<KeyValuePair<long, string>>();
	readonly Dictionary<string, RoomCue> _members = new Dictionary<string, RoomCue>(StringComparer.Ordinal);
	readonly Dictionary<string, RoomCue> _suggestions = new Dictionary<string, RoomCue>(StringComparer.Ordinal);
	readonly Dictionary<string, string> _sentSuggestions = new Dictionary<string, string>(StringComparer.Ordinal);
	readonly Dictionary<string, long> _chatSenders = new Dictionary<string, long>(StringComparer.Ordinal);
	readonly HashSet<string> _votes = new HashSet<string>(StringComparer.Ordinal);
	readonly List<RoomChatLine> _chat = new List<RoomChatLine>();
	readonly List<RoomListing> _lobby = new List<RoomListing>();
	readonly Stopwatch _clock = Stopwatch.StartNew();

	Thread _worker;
	volatile bool _stop;
	RoomIdentity _id;
	RoomPacket _checks;
	string _notice = "";
	string _name = "";
	string _title = "";
	string _chatDraft = "";
	bool _reconnecting;
	bool _resume;
	bool _auto;
	bool _listed;
	bool _lobbyRequested;
	string _lobbyState = "idle";
	bool _requests = true;
	bool _review = true;
	bool _voting = true;
	bool _voted;
	long _chatWatch;
	string _ballot;
	string _voteSent;
	string _settingsSent;
	RoomCue _voteRemote;
	RoomCue _current;
	RoomCue _pending;
	RoomCue _followed;
	RoomCue _pageReply;
	RoomQueuePage _queue;
	RoomQueuePage _queueSent;
	RoomQueuePage _page;
	KeyValuePair<string, int>? _pageRequest; // song, first
	long _pageRequestAt;
	bool _pageSent;
	bool _pageError;
	int _queueFirst = 1;
	string _hostSender = "";
	long _pollAt;
	long _sendAt;
	long _lastSend;
	long _controlAt;
	long _pageAt;
	long _probeAt;
	long _refreshAt;
	// Mono() starts at zero with the worker; a zero sentinel blocked the first chat of a
	// freshly loaded plugin for 2.5 s. Upstream has the same sentinel but a long-lived process.
	long _chatSentAt = -10000L;
	long _lobbyPollAt;
	long _lobbyPublishAt;
	string _lastInvitation = "";
	string _lastRole = "";
	long _lastSavedAt;

	// A lobby poll is a long-poll that can hang for seconds. It must never run on the room
	// worker: doing so stalled every room command behind it. The job runs on its own thread
	// and the worker only starts/collects it. The hook is a test seam for a blocking poll.
	static Func<List<string>> _lobbyPollHook;
	Task<List<string>> _lobbyJob;
	string _lobbyJobKind;
	int _lobbyRetries;

	public RoomSession(IRoomHost host)
	{
		_host = host;
		_name = host.Name ?? "";
		LoadLast();
		_chat.AddRange(LoadChat());
	}

	public bool InRoom => _id != null && (_id.Host || !string.IsNullOrEmpty(_hostSender));

	public string SelfSender
	{
		get { lock (_gate) { return _id == null ? "" : _id.Sender; } }
	}

	public void Act(string action, string value = null)
	{
		if (string.IsNullOrEmpty(action))
		{
			return;
		}
		// The worker is the only consumer of _commands, so it has to exist before the first
		// command is queued. Starting it from Handle() deadlocked every button: create/join
		// were queued, nobody drained them, and EnsureWorker only ran inside the drain.
		EnsureWorker();
		lock (_gate)
		{
			_commands.Enqueue(new KeyValuePair<string, string>(action, value ?? ""));
		}
	}

	long Mono()
	{
		return _clock.ElapsedMilliseconds;
	}

	static long Wall()
	{
		return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
	}

	public void Dispose()
	{
		_stop = true;
		Thread worker = _worker;
		if (worker != null && worker.IsAlive && worker != Thread.CurrentThread)
		{
			worker.Join(1000);
		}
		_id?.Dispose();
	}

	/// <summary>Copy into the snapshot the UI reads. Called under the engine's lock.</summary>
	public void Publish(RoomView view)
	{
		lock (_gate)
		{
			view.Role = _id == null ? "" : (_id.Host ? "host" : "guest");
			view.Notice = I18n.Text(_notice);
			view.Reconnecting = _reconnecting;
			view.Auto = _auto;
			view.Title = _title;
			view.TrackTitle = _current == null ? "" : _current.Title;
			view.TrackArtist = _current == null ? "" : _current.Artist;
			view.TrackState = _current == null ? "" : (_current.Playing ? "playing" : "paused");
			view.Position = _current == null ? 0.0 : RoomPosition(_current);
			view.PendingNonce = _pending == null ? "" : _pending.Nonce;
			view.PendingSong = _pending == null ? "" : (_pending.Title ?? _pending.Song);
			bool host = _id != null && _id.Host;
			view.VoteEnabled = host ? (_voting && _members.Count >= 2)
				: (_voteRemote != null && _voteRemote.Enabled);
			view.VoteCount = host ? _votes.Count : (_voteRemote == null ? 0 : (int)_voteRemote.Count);
			view.VoteNeeded = host ? Math.Max(2, _members.Count / 2 + 1)
				: (_voteRemote == null ? 2 : (int)_voteRemote.Needed);
			view.Voted = host ? _votes.Contains(_id == null ? "" : _id.Sender) : _voted;
			view.VotingOn = _voting;
			view.RequestsOn = _requests;
			view.ReviewOn = _review;
			view.Public = _listed;
			view.QueueFirst = _queueFirst;
			view.QueueTotal = _page == null ? 0 : _page.Total;
			view.QueueOrder = _page == null ? "order" : _page.Order;
			view.QueueCurrent = _page == null ? 0 : _page.First;
			view.QueueRows.Clear();
			if (_page != null)
			{
				view.QueueRows.AddRange(_page.Rows);
			}
			view.QueuePending = _pageRequest == null ? 0 : _pageRequest.Value.Value;
			view.QueueError = _pageError;
			view.Members.Clear();
			foreach (RoomCue member in _members.Values)
			{
				view.Members.Add(new RoomMember
				{
					Role = member.Role,
					Name = member.Name,
					Self = member.Sender == (_id == null ? "" : _id.Sender)
				});
			}
			view.Suggestions.Clear();
			foreach (KeyValuePair<string, RoomCue> suggestion in _suggestions)
			{
				view.Suggestions.Add(new RoomSuggestion
				{
					Nonce = suggestion.Key,
					Name = suggestion.Value.Name,
					Title = suggestion.Value.Title
				});
			}
			view.Chat.Clear();
			foreach (RoomChatLine line in _chat)
			{
				view.Chat.Add(line);
			}
			view.ChatDraft = _chatDraft;
			view.LobbyState = _lobbyState;
			view.LobbyRooms.Clear();
			foreach (RoomListing row in _lobby)
			{
				view.LobbyRooms.Add(new LobbyRoom
				{
					Invitation = row.Invitation,
					Host = row.Host,
					Members = row.Members,
					Track = row.Track,
					Title = row.Title,
					At = row.Time
				});
			}
			view.LastInvitation = _lastInvitation;
			view.LastRole = _lastRole;
			view.LastSavedAt = _lastSavedAt;
			view.RejoinState = string.IsNullOrEmpty(_lastInvitation) ? "idle"
				: (InRoom ? "in-room" : "ready");
		}
	}

	/// <summary>Position is extrapolated from the packet's wall clock: ntfy latency is real and
	/// a follower that starts from zero is always a few seconds behind the host.</summary>
	public static double RoomPosition(RoomCue cue)
	{
		if (cue == null)
		{
			return 0.0;
		}
		long elapsed = cue.Playing ? Math.Max(0L, Wall() - cue.TimeMs) : 0L;
		return (cue.PositionMs + elapsed) / 1000.0;
	}

	void EnsureWorker()
	{
		if (_worker != null && _worker.IsAlive)
		{
			return;
		}
		_stop = false;
		_worker = new Thread(Run)
		{
			IsBackground = true,
			Name = "hd2music-room"
		};
		_worker.Start();
	}

	void Run()
	{
		while (!_stop)
		{
			try
			{
				DrainCommands();
				Step();
			}
			catch (Exception e)
			{
				Util.Log("room worker error: " + e.Message);
				lock (_gate)
				{
					if (_id != null && !_reconnecting)
					{
						_reconnecting = true;
						_notice = "房间正在重连…";
					}
				}
			}
			Thread.Sleep(120);
		}
	}

	void DrainCommands()
	{
		while (true)
		{
			KeyValuePair<string, string> command;
			lock (_gate)
			{
				if (_commands.Count == 0)
				{
					return;
				}
				command = _commands.Dequeue();
			}
			Handle(command.Key, command.Value);
		}
	}

	void Handle(string action, string argument)
	{
		switch (action)
		{
		case "create":
			Join(null, true);
			break;
		case "join":
			Join(decodeHex(argument), false);
			break;
		case "join_clipboard":
			Join(decodeHex(ClipboardText()), false);
			break;
		case "rejoin":
			Rejoin();
			break;
		case "lobby_join":
			{
				string invitation = decodeHex(argument);
				long at = 0L;
				bool fresh = false;
				lock (_gate)
				{
					RoomListing row = _lobby.FirstOrDefault(x => x.Invitation == invitation);
					if (row != null)
					{
						at = row.Time;
						fresh = true;
					}
				}
				if (fresh && Wall() - at <= 125000L)
				{
					Join(invitation, false);
				}
				else
				{
					Notice("房间列表已过期，请刷新");
				}
				break;
			}
		case "leave":
			Leave();
			break;
		case "copy":
			Copy();
			break;
		case "lobby":
			lock (_gate)
			{
				_lobbyRequested = true;
				_lobbyState = "loading";
				_lobbyRetries = 0; // an explicit refresh starts a fresh retry budget
			}
			EnsureWorker();
			break;
		case "title":
			SetTitle(Decode(argument));
			break;
		case "public":
			SetPublic(argument == "1");
			break;
		case "chat_watch":
			lock (_gate)
			{
				_chatWatch = Mono() + 15000L;
				_pollAt = 0L;
			}
			break;
		case "chat":
			SendChat(Decode(argument));
			break;
		case "chat_clipboard":
			_chatDraft = RoomHex.Text(ClipboardText(), RoomPacket.ChatLimit);
			break;
		case "name":
			_name = RoomHex.Text(Decode(argument), 48);
			_host.Name = _name;
			lock (_gate)
			{
				// F7 reads our name from room_member, not from the presence packet. The self
				// row was built at Join with the default name, so rename it here too or the
				// host still shows "HD2 Music" in game after the mod pushed its own name.
				string self = _id == null ? "" : _id.Sender;
				if (_members.TryGetValue(self, out RoomCue own))
				{
					own.Name = _name;
				}
				_sendAt = 0L;
			}
			break;
		case "suggest":
			Suggest(argument);
			break;
		case "suggest_add":
		case "suggest_next":
		case "suggest_deny":
			Decide(argument, action == "suggest_deny" ? "suggest_deny" : action);
			break;
		case "vote_setting":
		case "request_setting":
		case "review_setting":
			lock (_gate)
			{
				if (_id != null && _id.Host)
				{
					bool on = argument == "1";
					if (action == "vote_setting") { _voting = on; _voteSent = null; }
					else if (action == "review_setting") { _review = on; }
					else { _requests = on; }
				}
			}
			break;
		case "confirm_skip":
			lock (_gate)
			{
				if (_id != null && _id.Host)
				{
					UpdateVote(null, null, 0L, true);
				}
			}
			break;
		case "vote":
			Vote();
			break;
		case "queue":
			lock (_gate)
			{
				int first = 0;
				int.TryParse(argument, out first);
				if (_id != null && _id.Host)
				{
					_queueFirst = Math.Max(1, first);
				}
				else if (_id != null && _current != null && first > 0)
				{
					_pageRequest = new KeyValuePair<string, int>(_current.Song, first);
					_pageRequestAt = Wall();
					_page = null;
					_pageSent = false;
					_pageError = false;
				}
			}
			break;
		case "queue_page":
			lock (_gate)
			{
				int delta;
				if (!int.TryParse(argument, out delta))
				{
					break;
				}
				if (_id != null && _id.Host)
				{
					_queueFirst = Math.Max(1, _queueFirst + delta);
				}
				else if (_id != null && _current != null && _page != null)
				{
					int first = Math.Max(1, _page.First + delta);
					_pageRequest = new KeyValuePair<string, int>(_current.Song, first);
					_pageRequestAt = Wall();
					_pageSent = false;
					_pageError = false;
				}
			}
			break;
		case "auto":
			lock (_gate)
			{
				_auto = argument == "1";
				if (_auto && _pending != null)
				{
					RoomCue cue = _pending;
					_pending = null;
					Follow(cue);
				}
			}
			break;
		case "accept":
		case "deny":
			lock (_gate)
			{
				if (_pending != null && _pending.Nonce == argument)
				{
					RoomCue cue = _pending;
					_pending = null;
					if (action == "accept")
					{
						Follow(cue);
					}
				}
			}
			break;
		case "sync":
			lock (_gate)
			{
				if (_id != null && _id.Host)
				{
					_sendAt = 0L;
				}
			}
			break;
		case "reconnect":
			lock (_gate)
			{
				_reconnecting = true;
				_resume = _id != null && !_id.Host && _followed != null;
				_pollAt = _sendAt = _probeAt = 0L;
				_notice = "房间正在重连…";
			}
			break;
		}
	}

	void Notice(string text)
	{
		lock (_gate)
		{
			_notice = text;
		}
		_host.Notice(text);
	}

	static string Decode(string argument)
	{
		if (RoomHex.Hex(argument, 2, 960) && argument.Length % 2 == 0)
		{
			try
			{
				return RoomHex.Text(Encoding.UTF8.GetString(RoomHex.Bytes(argument)), 480);
			}
			catch (Exception)
			{
			}
		}
		return argument ?? "";
	}

	static string decodeHex(string argument)
	{
		if (RoomHex.Hex(argument, 96, 96))
		{
			return argument.ToLowerInvariant();
		}
		return "";
	}

	[DllImport("user32.dll")]
	static extern bool OpenClipboard(IntPtr owner);
	[DllImport("user32.dll")]
	static extern IntPtr GetClipboardData(uint format);
	[DllImport("user32.dll")]
	static extern bool CloseClipboard();
	[DllImport("kernel32.dll")]
	static extern IntPtr GlobalLock(IntPtr handle);
	[DllImport("kernel32.dll")]
	static extern bool GlobalUnlock(IntPtr handle);
	[DllImport("kernel32.dll")]
	static extern UIntPtr GlobalSize(IntPtr handle);

	/// <summary>Read Unicode clipboard text from the room worker. WPF's Clipboard needs an STA
	/// thread; the helper reads the same CF_UNICODETEXT buffer through user32 directly.</summary>
	static string ClipboardText()
	{
		try
		{
			if (!OpenClipboard(IntPtr.Zero))
			{
				return "";
			}
			try
			{
				IntPtr handle = GetClipboardData(13U);
				IntPtr address = handle == IntPtr.Zero ? IntPtr.Zero : GlobalLock(handle);
				if (address == IntPtr.Zero)
				{
					return "";
				}
				try
				{
					ulong bytes = (ulong)GlobalSize(handle).ToUInt64();
					return Marshal.PtrToStringUni(address, (int)Math.Min(bytes / 2UL, 4096UL)) ?? "";
				}
				finally
				{
					GlobalUnlock(handle);
				}
			}
			finally
			{
				CloseClipboard();
			}
		}
		catch (Exception)
		{
			return "";
		}
	}

	void Join(string invitation, bool host)
	{
		RoomIdentity previous;
		lock (_gate)
		{
			previous = _id;
			_id = null;
		}
		previous?.Dispose();
		RoomIdentity next;
		try
		{
			next = host ? new RoomIdentity(true) : new RoomIdentity(false, invitation);
		}
		catch (Exception)
		{
			Notice("邀请码无效，请让主持人用同版本重新创建房间");
			return;
		}
		lock (_gate)
		{
			_id = next;
			_checks = new RoomPacket(null);
			_members.Clear();
			_suggestions.Clear();
			_sentSuggestions.Clear();
			_chat.Clear();
			_chat.AddRange(LoadChat());
			_chatSenders.Clear();
			_votes.Clear();
			_outbox.Clear();
			_current = _pending = _followed = null;
			_pageReply = null;
			_queue = null;
			_queueSent = null;
			_page = null;
			_pageRequest = null;
			_pageSent = false;
			_pageError = false;
			_queueFirst = 1;
			_hostSender = "";
			_requests = _review = _voting = true;
			_voteRemote = null;
			_voteSent = _ballot = null;
			_voted = _resume = _reconnecting = _auto = false;
			_pollAt = _sendAt = _lastSend = _controlAt = _pageAt = _probeAt = _refreshAt = 0L;
			_chatSentAt = -10000L;
			_notice = host ? "已创建房间" : "已加入房间";
			_title = "";
			if (host)
			{
				_members[next.Sender] = Own(next, "host");
				SaveLast(next.Invitation, "host", "", 1);
			}
			else
			{
				SaveLast(next.Invitation, "guest", "", 0);
			}
			SaveHostKey(host, next);
		}
		EnsureWorker();
		Notice(_notice);
	}

	RoomCue Own(RoomIdentity id, string role)
	{
		return new RoomCue
		{
			Sender = id.Sender,
			Role = role,
			Name = _name,
			TimeMs = Wall()
		};
	}

	void Leave()
	{
		RoomIdentity id;
		lock (_gate)
		{
			id = _id;
			_id = null;
		}
		if (id != null)
		{
			try
			{
				RoomTransport.Send(id.Url, RoomPacket.Packet(id, "leave", _name, id.Host ? "host" : "guest"));
			}
			catch
			{
			}
			id.Dispose();
		}
		lock (_gate)
		{
			_members.Clear();
			_current = _pending = _followed = null;
			_queue = _page = null;
			_pageRequest = null;
			_lobbyState = "idle";
			_listed = false;
			_notice = "已离开房间";
		}
		Notice("已离开房间");
	}

	void Rejoin()
	{
		string invitation = _lastInvitation;
		string role = _lastRole;
		if (string.IsNullOrEmpty(invitation) || !RoomHex.Hex(invitation, 96, 96))
		{
			Notice("没有可重新加入的房间");
			return;
		}
		if (role == "host")
		{
			byte[] blob = LoadHostKey();
			if (blob == null)
			{
				Notice("房主私钥不可用，请重新创建房间");
				return;
			}
			RoomKey key;
			try
			{
				key = RoomKey.FromPrivate(blob);
			}
			catch (Exception)
			{
				Notice("房主私钥不可用，请重新创建房间");
				return;
			}
			RoomIdentity next;
			try
			{
				next = new RoomIdentity(true, null, key, RoomHex.Bytes(invitation.Substring(0, 32)));
			}
			catch (Exception)
			{
				key.Dispose();
				Notice("无法恢复上次的房间");
				return;
			}
			lock (_gate)
			{
				_id?.Dispose();
				_id = next;
				_checks = new RoomPacket(null);
				_members.Clear();
				_members[next.Sender] = Own(next, "host");
				_current = _pending = _followed = null;
				_queue = _page = null;
				_pageRequest = null;
				_outbox.Clear();
				_reconnecting = true;
				_sendAt = _pollAt = 0L;
				_notice = "正在重新加入上次房间…";
			}
			EnsureWorker();
			Notice(_notice);
			return;
		}
		Join(invitation, false);
		lock (_gate)
		{
			_reconnecting = true;
			_resume = true;
		}
	}

	void Copy()
	{
		string invitation;
		lock (_gate)
		{
			invitation = _id == null ? "" : _id.Invitation;
		}
		if (string.IsNullOrEmpty(invitation))
		{
			Notice("请先创建或加入房间");
			return;
		}
		try
		{
			using (Process clip = Process.Start(new ProcessStartInfo("clip.exe")
			{
				UseShellExecute = false,
				RedirectStandardInput = true,
				CreateNoWindow = true
			}))
			{
				clip.StandardInput.Write(invitation);
				clip.StandardInput.Close();
			}
			Notice("已复制邀请好友码");
		}
		catch (Exception)
		{
			Notice("无法复制邀请好友码");
		}
	}

	void SetTitle(string value)
	{
		lock (_gate)
		{
			if (_id == null || !_id.Host)
			{
				return;
			}
			_title = value == "-" ? "" : RoomHex.Text(value, 32);
			_lobbyPublishAt = Math.Min(_lobbyPublishAt, Mono() + 6000L);
		}
	}

	/// <summary>The member rows already include ourselves; listing adds 1 would count the host
	/// twice. Upstream counts its peers (which exclude self), hence the different expression.</summary>
	static int LobbyMembers(int memberRows)
	{
		return Math.Max(1, Math.Min(32, memberRows));
	}

	void SetPublic(bool visible)
	{
		RoomIdentity id;
		string payload = null;
		lock (_gate)
		{
			id = _id;
			if (id == null || !id.Host)
			{
				return;
			}
			_listed = visible;
			if (!visible)
			{
				payload = RoomListing.Build(id, false, _name, LobbyMembers(_members.Count), CurrentSong(), _title);
			}
			else
			{
				_lobbyPublishAt = 0L;
			}
		}
		if (payload != null)
		{
			LobbySend(payload);
		}
	}

	void SendChat(string text)
	{
		long now = Mono();
		string clean = RoomHex.Text(text, RoomPacket.ChatLimit);
		if (string.IsNullOrEmpty(clean))
		{
			return;
		}
		bool rejected = false;
		lock (_gate)
		{
			if (now < _chatSentAt + 2500L)
			{
				_notice = "发送太快或当前队列已满";
				rejected = true;
			}
			else if (Enqueue("chat", new Dictionary<string, object> { { "text", clean } }) == null)
			{
				_notice = "发送太快或当前队列已满";
				rejected = true;
			}
			else
			{
				_chatSentAt = now;
			}
		}
		// Notice() takes the engine lock; calling it while _gate is held would invert the
		// lock order used by Snapshot() and deadlock the room worker against the UI.
		if (rejected)
		{
			_host.Notice(_notice);
		}
	}

	void Suggest(string argument)
	{
		string[] parts = argument.Split(new[] { ' ' }, 2);
		string song = parts.Length > 0 ? parts[0] : "";
		string title = parts.Length > 1 ? parts[1] : "";
		lock (_gate)
		{
			if (_id == null || _id.Host || !RoomHex.Hex(song, 1, 18, "[1-9][0-9]{0,17}"))
			{
				return;
			}
			string nonce = Enqueue("suggest", new Dictionary<string, object>
			{
				{ "song", song }, { "title", RoomHex.Text(title, 56) }
			});
			if (!string.IsNullOrEmpty(nonce))
			{
				_sentSuggestions[nonce] = RoomHex.Text(title, 56);
				Notice("点歌已提交");
			}
		}
	}

	void Decide(string request, string action)
	{
		lock (_gate)
		{
			if (_id == null || !_id.Host || !_suggestions.TryGetValue(request, out RoomCue eventPacket))
			{
				return;
			}
			bool accepted = action != "suggest_deny";
			if (Enqueue("suggest_result", new Dictionary<string, object>
			{
				{ "recipient", eventPacket.Sender },
				{ "request", request },
				{ "accepted", accepted }
			}) == null)
			{
				return;
			}
			_suggestions.Remove(request);
			if (accepted)
			{
				_host.Enqueue(eventPacket.Song, eventPacket.Title, action == "suggest_next");
				Notice("已加入队列");
			}
		}
	}

	void Vote()
	{
		lock (_gate)
		{
			if (_id == null)
			{
				return;
			}
			string track = CurrentSong();
			long epoch = CurrentEpoch();
			if (_id.Host)
			{
				UpdateVote(_id.Sender, track, epoch, false);
				return;
			}
			if (!_voted && _voteRemote != null && _voteRemote.Song == track
				&& _voteRemote.Epoch == epoch && _voteRemote.Enabled)
			{
				if (Enqueue("skip_vote", new Dictionary<string, object>
					{ { "song", track }, { "epoch", epoch } }) != null)
				{
					_voted = true;
				}
			}
		}
	}

	void UpdateVote(string sender, string track, long epoch, bool confirm)
	{
		string ballot = CurrentSong();
		long serial = _current == null ? 0L : _current.Epoch;
		if (ballot.Length == 0 || serial < 0L)
		{
			_voteSent = null;
			return;
		}
		if (_ballot != ballot + ":" + serial)
		{
			_ballot = ballot + ":" + serial;
			_votes.Clear();
		}
		var members = new HashSet<string>(StringComparer.Ordinal) { _id.Sender };
		foreach (RoomCue member in _members.Values)
		{
			if (member.Role == "guest")
			{
				members.Add(member.Sender);
			}
		}
		_votes.RemoveWhere(x => !members.Contains(x));
		int needed = Math.Max(2, members.Count / 2 + 1);
		bool enabled = _voting && members.Count >= 2 && HasNext();
		if (!enabled)
		{
			_votes.Clear();
		}
		else if (sender != null && members.Contains(sender) && track == ballot && epoch == serial)
		{
			_votes.Add(sender);
		}
		if (enabled && _votes.Count >= needed && confirm)
		{
			_votes.Clear();
			Notice("跳歌投票通过");
			_host.Skip();
			return;
		}
		var status = new RoomCue
		{
			Song = ballot,
			Epoch = serial,
			Enabled = enabled,
			Count = _votes.Count,
			Needed = needed
		};
		string key = status.Song + ":" + status.Epoch + ":" + enabled + ":" + status.Count + ":" + needed;
		if (_voteSent != key && Enqueue("vote_status", new Dictionary<string, object>
		{
			{ "song", status.Song }, { "epoch", status.Epoch }, { "enabled", enabled },
			{ "count", status.Count }, { "needed", needed }
		}) != null)
		{
			_voteSent = key;
		}
	}

	bool HasNext()
	{
		RoomQueuePage page = _queue;
		return page != null && page.Total > 1;
	}

	string CurrentSong()
	{
		if (_id == null || !_id.Host)
		{
			return _current == null ? "" : _current.Song;
		}
		RoomCue cue = _host.Cue();
		return cue == null || !cue.Ready ? "" : cue.Song;
	}

	long CurrentEpoch()
	{
		if (_id != null && _id.Host)
		{
			RoomCue cue = _host.Cue();
			return cue == null ? 0L : cue.Epoch;
		}
		return _current == null ? 0L : _current.Epoch;
	}

	string Enqueue(string kind, Dictionary<string, object> details)
	{
		if (_id == null || _outbox.Count >= OutboxLimit)
		{
			return null;
		}
		string payload = RoomPacket.Packet(_id, kind, _name, _id.Host ? "host" : "guest", details);
		Dictionary<string, object> body = RoomJson.Parse(payload);
		if (body == null)
		{
			return null;
		}
		_outbox.Enqueue(new KeyValuePair<long, string>(RoomJson.Long(body["time_ms"]), payload));
		return RoomJson.Str(body["nonce"]);
	}

	void LobbySend(string payload)
	{
		if (payload == null)
		{
			return;
		}
		try
		{
			RoomTransport.Send(RoomPacket.LobbyUrl, payload);
		}
		catch
		{
		}
	}

	void Step()
	{
		long mono = Mono();
		long wall = Wall();
		RoomIdentity id;
		lock (_gate)
		{
			id = _id;
			if (id == null)
			{
				StepLobby(null, mono);
				return;
			}
			foreach (string sender in _members.Keys.ToArray())
			{
				if (wall - _members[sender].TimeMs > PresenceMs)
				{
					_members.Remove(sender);
				}
			}
			foreach (string request in _suggestions.Keys.ToArray())
			{
				if (wall - _suggestions[request].TimeMs > ControlMs)
				{
					_suggestions.Remove(request);
				}
			}
			if (!string.IsNullOrEmpty(_hostSender) && !_members.ContainsKey(_hostSender) && !_reconnecting)
			{
				_reconnecting = true;
				_resume = !id.Host && _followed != null;
				_hostSender = "";
				_current = _pending = null;
				_queue = _page = null;
				_pageRequest = null;
				_voteRemote = null;
				_pollAt = _sendAt = _probeAt = 0L;
				_notice = "房间正在重连…";
			}
			if (_lobby.Count > 0)
			{
				_lobby.RemoveAll(x => wall - x.Time > 125000L);
			}
		}

		Poll(id, mono);
		StepPages(id, mono, wall);
		SendOutbox(mono, wall);
		PublishRoom(mono, wall);
		StepLobby(id, mono);
	}

	void Poll(RoomIdentity id, long mono)
	{
		bool due;
		lock (_gate)
		{
			due = mono >= _pollAt && _id == id;
		}
		if (!due)
		{
			return;
		}
		List<string> messages;
		try
		{
			messages = RoomTransport.Poll(id.Url, "270s");
		}
		catch (Exception e)
		{
			Util.Log("room poll failed: " + e.Message);
			lock (_gate)
			{
				if (_id == id && !_reconnecting)
				{
					_reconnecting = true;
					_notice = "房间正在重连…";
				}
				_pollAt = mono + 6000L;
			}
			return;
		}
		lock (_gate)
		{
			if (_id != id)
			{
				return;
			}
			foreach (string message in messages)
			{
				// One bad row must not take the whole room down: Accept() has already
				// validated it, so a throw here is a local bug, not a lost connection.
				try
				{
					Receive(id, message, mono, Wall());
				}
				catch (Exception e)
				{
					Util.Log("room receive error: " + e.Message);
				}
			}
			// A host has no peer to confirm recovery. Matching the helper, the next
			// successful poll is the acknowledgement: without this a single timeout
			// leaves F7 stuck on 正在重连… until the plugin is restarted.
			if (_reconnecting && id.Host)
			{
				_reconnecting = false;
				_notice = "房间已重新连接";
				_sendAt = 0L;
				_voteSent = null;
				_settingsSent = null;
			}
			else if (_reconnecting && !id.Host && mono >= _probeAt)
			{
				// A guest has no successful poll to confirm recovery: it must ping the host
				// with sync_get and remember when it started, then wait for a fresh host play
				// packet (Receive's recovered branch) to clear the flag. Matching the helper;
				// without this _refreshAt stays 0 and the guest is stuck on 正在重连… forever.
				if (Enqueue("sync_get", null) != null)
				{
					if (_refreshAt == 0L)
					{
						_refreshAt = Wall();
					}
					_probeAt = mono + 20000L;
				}
			}
			bool chatFast = mono < _chatWatch + 15000L;
			_pollAt = mono + (chatFast ? 6000L : 12000L);
		}
	}

	void Receive(RoomIdentity id, string payload, long mono, long wall)
	{
		RoomPacket packet = _checks.Accept(payload, id, wall);
		if (packet == null)
		{
			return;
		}
		string sender = packet.Sender;
		string kind = packet.Kind;
		if (kind == "chat")
		{
			RememberChat(new RoomChatLine
			{
				Nonce = packet.Nonce,
				Mine = sender == id.Sender,
				Name = packet.Text("name"),
				Text = packet.Text("text"),
				At = packet.Time
			});
			return;
		}
		if (kind == "sync_get" || kind == "suggest" || kind == "suggest_result"
			|| kind == "skip_vote" || kind == "vote_status" || kind == "settings"
			|| kind == "title")
		{
			ReceiveControl(id, packet, mono, wall);
			return;
		}
		if (kind == "queue_get")
		{
			if (id.Host)
			{
				_pageReply = new RoomCue { Sender = sender, Song = packet.Text("song"), Nonce = packet.Nonce, TimeMs = packet.Time };
				_pageFirst = (int)Math.Max(1, Math.Min(1000000L, packet.Num("first")));
			}
			return;
		}
		if (kind == "queue_page")
		{
			if (!id.Host && packet.Text("recipient") == id.Sender && _current != null
				&& packet.Text("song") == _current.Song && _pageRequest != null
				&& packet.Num("first") == _pageRequest.Value.Value
				&& packet.Time >= _pageRequestAt - 4000L)
			{
				_page = new RoomQueuePage
				{
					Song = packet.Text("song"),
					First = (int)packet.Num("first"),
					Total = (int)packet.Num("total"),
					Order = packet.Text("order"),
					Rows = ((object[])packet.Get("rows")).Cast<string>().ToList()
				};
				_pageRequest = null;
				_pageError = false;
			}
			return;
		}
		if (kind == "queue")
		{
			if (!id.Host && sender == _hostSender && _current != null
				&& packet.Text("song") == _current.Song && packet.Time >= _current.TimeMs
				&& (_queue == null || packet.Time >= _queue.TimeMs))
			{
				_queue = new RoomQueuePage
				{
					Song = packet.Text("song"),
					First = (int)packet.Num("first"),
					Total = (int)packet.Num("total"),
					Order = packet.Text("order"),
					Rows = ((object[])packet.Get("rows")).Cast<string>().ToList(),
					TimeMs = packet.Time
				};
			}
			return;
		}
		RoomCue previous = null;
		_members.TryGetValue(sender, out previous);
		if (previous != null && packet.Time < previous.TimeMs)
		{
			return;
		}
		if (kind == "leave")
		{
			_members.Remove(sender);
			if (sender == _hostSender)
			{
				_hostSender = "";
				_current = _pending = null;
				_queue = _page = null;
				_pageRequest = null;
				_voteRemote = null;
				FollowClear();
			}
			return;
		}
		var member = new RoomCue
		{
			Sender = sender,
			Role = packet.Role,
			Name = packet.Text("name"),
			TimeMs = packet.Time
		};
		_members[sender] = member;
		if (previous == null && wall - packet.Time <= RequestMs)
		{
			_sendAt = Math.Min(_sendAt, Math.Max(0L, _lastSend + 6000L));
		}
		if (id.Host || packet.Role != "host")
		{
			return;
		}
		if (string.IsNullOrEmpty(_hostSender))
		{
			_hostSender = sender;
		}
		if (_hostSender != sender)
		{
			return;
		}
		bool recovered = _reconnecting && _refreshAt != 0L && packet.Time >= _refreshAt - 4000L;
		RoomCue cue = null;
		if (kind == "play")
		{
			if (_queue != null && _queue.Song != packet.Text("song"))
			{
				_queue = null;
			}
			_current = new RoomCue
			{
				Song = packet.Text("song"),
				Title = packet.Text("title"),
				Artist = packet.Text("artist"),
				Epoch = packet.Num("epoch"),
				PositionMs = packet.Num("position_ms"),
				Playing = packet.Flag("playing"),
				TimeMs = packet.Time,
				Sender = sender,
				Nonce = packet.Nonce
			};
			if (wall - packet.Time <= RequestMs)
			{
				cue = _current;
			}
		}
		else
		{
			_current = _pending = cue = null;
			_queue = _page = null;
			_pageRequest = null;
			_voteRemote = null;
		}
		if (recovered)
		{
			_reconnecting = false;
			_notice = "房间已重新连接";
			if (cue == null)
			{
				_resume = false;
			}
		}
		if (cue == null || _reconnecting)
		{
			return;
		}
		string stamp = cue.Sender + ":" + cue.Epoch + ":" + cue.Song;
		if (_resume || stamp == (_followed == null ? "" : _followed.Sender + ":" + _followed.Epoch + ":" + _followed.Song)
			|| (_auto && stamp != _revision))
		{
			_resume = false;
			Follow(cue);
		}
		else if (stamp != _revision)
		{
			_pending = cue;
			Notice("主持人邀请你一起听");
		}
	}

	int _pageFirst;
	string _revision = "";

	void ReceiveControl(RoomIdentity id, RoomPacket packet, long mono, long wall)
	{
		string kind = packet.Kind;
		string sender = packet.Sender;
		if (id.Host && packet.Role == "guest")
		{
			if (kind == "sync_get")
			{
				_sendAt = 0L;
				_voteSent = null;
				_settingsSent = null;
				if (!string.IsNullOrEmpty(_title))
				{
					// The next host tick re-sends the title.
					_titleSent = null;
				}
			}
			else if (kind == "suggest")
			{
				RoomCue eventPacket = new RoomCue
				{
					Sender = sender,
					Song = packet.Text("song"),
					Title = packet.Text("title"),
					Name = packet.Text("name"),
					TimeMs = packet.Time,
					Nonce = packet.Nonce
				};
				if (!_requests || _suggestions.Count >= 12)
				{
					Enqueue("suggest_result", new Dictionary<string, object>
					{
						{ "recipient", sender }, { "request", packet.Nonce }, { "accepted", false }
					});
				}
				else if (!_suggestions.Values.Any(x => x.Sender == sender && x.Song == eventPacket.Song))
				{
					_suggestions[packet.Nonce] = eventPacket;
					if (!_review)
					{
						Decide(packet.Nonce, "suggest_add");
					}
				}
			}
			else if (kind == "skip_vote")
			{
				UpdateVote(sender, packet.Text("song"), packet.Num("epoch"), false);
			}
			return;
		}
		if (!id.Host && sender == _hostSender)
		{
			if (kind == "suggest_result" && _sentSuggestions.TryGetValue(packet.Text("request"), out string title))
			{
				_sentSuggestions.Remove(packet.Text("request"));
				Notice(packet.Flag("accepted") ? "已加入队列" : "主持人未接受");
			}
			else if (kind == "vote_status")
			{
				_voteRemote = new RoomCue
				{
					Song = packet.Text("song"),
					Epoch = packet.Num("epoch"),
					Enabled = packet.Flag("enabled"),
					Count = packet.Num("count"),
					Needed = packet.Num("needed")
				};
			}
			else if (kind == "settings")
			{
				_requests = packet.Flag("requests");
				_review = packet.Flag("review");
				_voting = packet.Flag("voting");
			}
			else if (kind == "title")
			{
				_title = packet.Text("title");
			}
		}
	}
	string _titleSent;

	void FollowClear()
	{
		_followed = null;
	}

	void Follow(RoomCue cue)
	{
		if (cue == null || string.IsNullOrEmpty(cue.Song))
		{
			return;
		}
		long now = Wall();
		if (now - cue.TimeMs > RequestMs)
		{
			Notice("点歌已过期或游戏未就绪");
			return;
		}
		string stamp = cue.Sender + ":" + cue.Epoch + ":" + cue.Song;
		if (stamp == (_followed == null ? "" : _followed.Sender + ":" + _followed.Epoch + ":" + _followed.Song))
		{
			// Same song: only correct drift beyond the upstream 2.5 s threshold; the host
			// adapter also applies the host's pause state on every follow.
			_host.Follow(cue);
			return;
		}
		_pending = null;
		Notice("正在跟随主持人播放");
		_host.Follow(cue);
		_followed = cue;
		_revision = stamp;
	}

	double CurrentPosition()
	{
		return _current == null ? 0.0 : RoomPosition(_current);
	}

	void RememberChat(RoomChatLine line)
	{
		if (line.At < 0L)
		{
			return;
		}
		if (_chatSenders.TryGetValue(line.Nonce == "" ? line.Name : line.Nonce, out long last) && line.At - last < 1800L)
		{
			return;
		}
		string key = line.Nonce == "" ? line.Name : line.Nonce;
		_chatSenders[key] = line.At;
		if (_chatSenders.Count > 64)
		{
			string oldest = _chatSenders.OrderBy(x => x.Value).First().Key;
			_chatSenders.Remove(oldest);
		}
		_chat.Add(line);
		while (_chat.Count > ChatLimit)
		{
			_chat.RemoveAt(0);
		}
		SaveChat();
	}

	void StepPages(RoomIdentity id, long mono, long wall)
	{
		string payload = null;
		lock (_gate)
		{
			if (_id != id)
			{
				return;
			}
			if (_pageRequest != null && wall - _pageRequestAt > RequestMs)
			{
				_pageRequest = null;
				_pageError = true;
			}
			if (mono < _pageAt)
			{
				return;
			}
			if (_pageReply != null)
			{
				RoomCue reply = _pageReply;
				RoomQueuePage page = _host.Queue(_pageFirst, QueueLimit);
				if (page != null && page.Song == reply.Song && page.First == _pageFirst)
				{
					payload = RoomPacket.Packet(id, "queue_page", _name, "host", new Dictionary<string, object>
					{
						{ "recipient", reply.Sender }, { "song", page.Song }, { "first", page.First },
						{ "total", page.Total }, { "order", page.Order }, { "rows", page.Rows.ToArray() }
					});
				}
				_pageReply = null;
			}
			else if (!id.Host && _pageRequest != null && !_pageSent && _current != null)
			{
				payload = RoomPacket.Packet(id, "queue_get", _name, "guest", new Dictionary<string, object>
				{
					{ "song", _current.Song }, { "first", _pageRequest.Value.Value }
				});
				_pageSent = true;
			}
			if (payload != null)
			{
				_pageAt = mono + 6000L;
			}
		}
		if (payload == null)
		{
			return;
		}
		try
		{
			RoomTransport.Send(id.Url, payload);
		}
		catch (Exception)
		{
			lock (_gate)
			{
				if (_id == id && !id.Host && _pageRequest != null)
				{
					_pageError = true;
					_pageRequest = null;
				}
			}
		}
	}

	void SendOutbox(long mono, long wall)
	{
		RoomIdentity id;
		string payload = null;
		lock (_gate)
		{
			id = _id;
			if (id == null)
			{
				return;
			}
			while (_outbox.Count > 0 && wall - _outbox.Peek().Key > ControlMs - 8000L)
			{
				_outbox.Dequeue();
			}
			if (_outbox.Count > 0 && mono >= _controlAt)
			{
				payload = _outbox.Peek().Value;
				_controlAt = mono + 1000L;
			}
		}
		if (payload == null)
		{
			return;
		}
		bool sent = true;
		try
		{
			RoomTransport.Send(id.Url, payload);
		}
		catch (Exception e)
		{
			Util.Log("room send failed: " + e.Message);
			sent = false;
		}
		bool chat = payload.Contains("\"kind\":\"chat\"");
		string failure = null;
		lock (_gate)
		{
			if (_id != id)
			{
				return;
			}
			if (sent && _outbox.Count > 0)
			{
				string done = _outbox.Dequeue().Value;
				if (done.Contains("\"kind\":\"chat\""))
				{
					Dictionary<string, object> body = RoomJson.Parse(done);
					if (body != null)
					{
						RememberChat(new RoomChatLine
						{
							Nonce = RoomJson.Str(body["nonce"]),
							Mine = true,
							Name = _name,
							Text = RoomJson.Str(body["text"]),
							At = RoomJson.Long(body["time_ms"])
						});
					}
				}
			}
			else if (!sent)
			{
				_controlAt = mono + 6000L;
				// The chat line stays in the outbox for a later retry. Without a notice the
				// sender saw the input clear and nothing else: indistinguishable from a bug.
				if (chat)
				{
					_notice = "房间消息发送失败，稍后重试";
					failure = _notice;
				}
			}
		}
		if (failure != null)
		{
			_host.Notice(failure);
		}
	}

	void PublishRoom(long mono, long wall)
	{
		RoomIdentity id;
		bool heartbeat;
		lock (_gate)
		{
			id = _id;
			if (id == null || mono < _lastSend + 6000L)
			{
				return;
			}
			heartbeat = mono >= _sendAt;
		}
		bool host = id.Host;
		RoomCue cue = _host.Cue();
		bool ready = host && cue != null && cue.Ready && !string.IsNullOrEmpty(cue.Song);
		RoomQueuePage queue = ready ? _host.Queue(_queueFirst, QueueLimit) : null;
		string stamp = ready ? cue.Epoch + ":" + (cue.Playing ? "1" : "0") + ":" + cue.Song : "";
		if (!heartbeat && (!host || (stamp == _revision && SameQueue(queue, _queueSent))))
		{
			return;
		}
		if (host)
		{
			UpdateVote(null, null, 0L, false);
			string settings = _requests + ":" + _review + ":" + _voting;
			if (_settingsSent != settings && Enqueue("settings", new Dictionary<string, object>
			{
				{ "requests", _requests }, { "review", _review }, { "voting", _voting }
			}) != null)
			{
				_settingsSent = settings;
			}
			if (_title != (_titleSent ?? "") && Enqueue("title", new Dictionary<string, object>
				{ { "title", _title } }) != null)
			{
				_titleSent = _title;
			}
		}
		if (ready)
		{
			Enqueue("play", new Dictionary<string, object>
			{
				{ "song", cue.Song }, { "epoch", cue.Epoch }, { "playing", cue.Playing },
				{ "position_ms", cue.PositionMs }, { "title", cue.Title }, { "artist", cue.Artist }
			});
			if (queue != null && (heartbeat || !SameQueue(queue, _queueSent))
				&& Enqueue("queue", new Dictionary<string, object>
				{
					{ "song", queue.Song }, { "first", queue.First }, { "total", queue.Total },
					{ "order", queue.Order }, { "rows", queue.Rows.ToArray() }
				}) != null)
			{
				_queueSent = queue;
			}
		}
		else
		{
			Enqueue("presence", null);
		}
		lock (_gate)
		{
			if (_id != id)
			{
				return;
			}
			_queue = queue;
			_lastSend = mono;
			if (host && heartbeat)
			{
				_sendAt = mono + 120000L;
			}
			if (host && ready)
			{
				_revision = stamp;
				_current = new RoomCue
				{
					Song = cue.Song, Title = cue.Title, Artist = cue.Artist,
					Epoch = cue.Epoch, PositionMs = cue.PositionMs, TimeMs = Wall(),
					Playing = cue.Playing, Sender = id.Sender
				};
			}
		}
	}

	static bool SameQueue(RoomQueuePage a, RoomQueuePage b)
	{
		return a != null && b != null && a.Song == b.Song && a.First == b.First && a.Total == b.Total
			&& a.Order == b.Order && a.Rows.SequenceEqual(b.Rows);
	}

	void StepLobby(RoomIdentity id, long mono)
	{
		// Collect a finished job first. The long-poll can hang for seconds; running it on the
		// room worker blocked every room command behind it (create/join/chat/queue froze).
		// All lobby I/O runs on its own task; the worker only starts and collects jobs, exactly
		// like the helper's dedicated lobby_pool. A job is never aborted, just ignored if the
		// room changed while it was in flight.
		Task<List<string>> job = _lobbyJob;
		if (job != null && job.IsCompleted)
		{
			_lobbyJob = null;
			string kind = _lobbyJobKind;
			_lobbyJobKind = null;
			try
			{
				if (kind == "poll")
				{
					List<string> rows = job.Result;
					var found = new Dictionary<string, RoomListing>(StringComparer.Ordinal);
					foreach (string row in rows)
					{
						RoomListing listing = RoomListing.Accept(row, Wall());
						if (listing == null || !listing.Visible)
						{
							continue;
						}
						if (!found.TryGetValue(listing.Invitation, out RoomListing old) || listing.Time > old.Time)
						{
							found[listing.Invitation] = listing;
						}
					}
					lock (_gate)
					{
						_lobby.Clear();
						_lobby.AddRange(found.Values.OrderByDescending(x => x.Time).Take(30));
						_lobbyState = "ready";
						_lobbyRetries = 0;
					}
				}
			}
			catch (Exception e)
			{
				if (kind == "poll")
				{
					// Task.Result wraps the transport failure in AggregateException; log the
					// real cause so a timeout can be told from a 429 or a dead connection.
					Exception cause = (e is AggregateException agg && agg.InnerExceptions.Count > 0)
						? agg.InnerExceptions[0] : e;
					Util.Log("lobby poll failed: " + cause.Message);
					lock (_gate)
					{
						_lobbyState = "error";
						// Retry once after a short backoff: a single long-poll timeout should
						// not leave the lobby red until the user clicks refresh again. Keep the
						// last successful list; the UI shows a "stale" hint instead of a hard
						// failure when there is something to show.
						if (_lobbyRetries < 1)
						{
							_lobbyRetries++;
							_lobbyRequested = true;
							_lobbyPollAt = mono + 2000L;
						}
						else
						{
							_lobbyRetries = 0;
							_lobbyPollAt = mono + 10000L;
						}
					}
				}
			}
			return;
		}
		if (job != null)
		{
			return;
		}
		bool requested;
		bool listed;
		string payload = null;
		lock (_gate)
		{
			requested = _lobbyRequested && mono >= _lobbyPollAt && _id == id;
			listed = id != null && _listed && id.Host && mono >= _lobbyPublishAt;
			if (requested)
			{
				_lobbyState = "loading";
				_lobbyRequested = false;
				_lobbyPollAt = mono + 10000L;
			}
			if (listed)
			{
				_lobbyPublishAt = mono + 48000L;
			}
		}
		if (requested)
		{
			_lobbyJobKind = "poll";
			_lobbyJob = Task.Run(() => (_lobbyPollHook != null) ? _lobbyPollHook()
				: RoomTransport.Poll(RoomPacket.LobbyUrl, "125s"));
			return;
		}
		if (listed)
		{
			RoomQueuePage page = _host.Queue(1, 1);
			string track = page == null ? "" : page.Rows.FirstOrDefault() ?? "";
			payload = RoomListing.Build(id, true, _name, LobbyMembers(_members.Count), track, _title);
			_lobbyJobKind = "publish";
			_lobbyJob = Task.Run(() => { LobbySend(payload); return new List<string>(); });
		}
	}

	// --- persistence ---------------------------------------------------------------

	/// <summary>Chat belongs to one room, not to the plugin as a whole. Keying the file by the
	/// invitation keeps a rejoined room's history without leaking it into the next room.</summary>
	string ChatFile
	{
		get
		{
			string invitation = _id == null ? _lastInvitation : _id.Invitation;
			string key = string.IsNullOrEmpty(invitation) ? "local"
				: RoomHex.Sha256(Encoding.UTF8.GetBytes(invitation)).Substring(0, 16);
			return Path.Combine(Util.Root, "ncm_room_chat_" + key + ".json");
		}
	}
	static string LastFile => Path.Combine(Util.Root, "ncm_room_last.json");
	static string KeyFile => Path.Combine(Util.Root, "ncm_room_key.dat");

	void LoadLast()
	{
		try
		{
			if (!File.Exists(LastFile))
			{
				return;
			}
			Dictionary<string, object> body = Util.Parse(File.ReadAllText(LastFile, Encoding.UTF8)) as Dictionary<string, object>;
			if (body == null)
			{
				return;
			}
			_lastInvitation = Util.Str(body, "invitation", "");
			_lastRole = Util.Str(body, "role", "");
			_title = Util.Str(body, "title", "");
			_lastSavedAt = (long)Util.Long(body, "at");
		}
		catch (Exception)
		{
		}
	}

	void SaveLast(string invitation, string role, string title, int members)
	{
		_lastInvitation = invitation;
		_lastRole = role;
		if (!string.IsNullOrEmpty(title))
		{
			_title = title;
		}
		_lastSavedAt = Wall();
		try
		{
			var body = new Dictionary<string, object>
			{
				{ "invitation", invitation }, { "role", role }, { "title", _title },
				{ "members", members }, { "at", _lastSavedAt }
			};
			Util.AtomicWrite(LastFile, Util.Serialize(body));
		}
		catch (Exception)
		{
		}
	}

	void SaveHostKey(bool host, RoomIdentity id)
	{
		if (!host)
		{
			return;
		}
		try
		{
			byte[] raw = id.Key.PrivateBlob();
			byte[] protectedKey = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
			Util.AtomicWrite(KeyFile, Convert.ToBase64String(protectedKey));
		}
		catch (Exception)
		{
		}
	}

	static byte[] LoadHostKey()
	{
		try
		{
			if (!File.Exists(KeyFile))
			{
				return null;
			}
			byte[] protectedKey = Convert.FromBase64String(File.ReadAllText(KeyFile, Encoding.ASCII).Trim());
			return ProtectedData.Unprotect(protectedKey, null, DataProtectionScope.CurrentUser);
		}
		catch (Exception)
		{
			return null;
		}
	}

	List<RoomChatLine> LoadChat()
	{
		var lines = new List<RoomChatLine>();
		try
		{
			if (!File.Exists(ChatFile))
			{
				return lines;
			}
			object parsed = Util.Parse(File.ReadAllText(ChatFile, Encoding.UTF8));
			if (!(parsed is object[] rows))
			{
				return lines;
			}
			foreach (object row in rows)
			{
				if (!(row is Dictionary<string, object> body))
				{
					continue;
				}
				lines.Add(new RoomChatLine
				{
					Nonce = Util.Str(body, "nonce", ""),
					Mine = Util.Str(body, "mine", "0") == "1",
					Name = Util.Str(body, "name", ""),
					Text = Util.Str(body, "text", ""),
					At = (long)Util.Long(body, "at")
				});
			}
		}
		catch (Exception)
		{
		}
		return lines.Count > ChatLimit ? lines.GetRange(lines.Count - ChatLimit, ChatLimit) : lines;
	}

	void SaveChat()
	{
		try
		{
			var rows = new List<object>();
			foreach (RoomChatLine line in _chat)
			{
				rows.Add(new Dictionary<string, object>
				{
					{ "nonce", line.Nonce }, { "mine", line.Mine ? "1" : "0" },
					{ "name", line.Name }, { "text", line.Text }, { "at", line.At }
				});
			}
			Util.AtomicWrite(ChatFile, Util.Serialize(rows));
		}
		catch (Exception)
		{
		}
	}
}

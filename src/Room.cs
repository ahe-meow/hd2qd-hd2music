using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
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
	public string Invitation = "";
	public string RoomTitle = "";
	public string Order = "order";
	public string Identity = "";
	public List<string> Tracks = new List<string>();
}

/// <summary>A background long-lived ntfy read. The room worker keeps polling as a fallback:
/// when this feed is ready, those polls stop, so commands and presence no longer wait for the
/// relay's 12 s poll interval. A cursor keeps restarts from replaying the same history.</summary>
internal sealed class RoomFeed : IDisposable
{
	readonly string _url;
	readonly Func<string, long, RoomPacket> _accept;
	readonly Thread _thread;
	readonly Queue<RoomPacket> _events = new Queue<RoomPacket>();
	readonly object _gate = new object();
	volatile bool _stop;
	volatile bool _ready;
	long _cursor;
	long _quietUntil;
	int _backoff = 6000;

	public RoomFeed(string url, Func<string, long, RoomPacket> accept)
	{
		_url = url;
		_accept = accept;
		_thread = new Thread(Run) { IsBackground = true, Name = "hd2music-room-feed" };
		_thread.Start();
	}

	public bool Ready => _ready;

	public long QuietUntil => _quietUntil;

	public RoomPacket[] Drain()
	{
		lock (_gate)
		{
			RoomPacket[] result = _events.ToArray();
			_events.Clear();
			return result.OrderBy(x => x.Time).ToArray();
		}
	}

	public void Run()
	{
		while (!_stop)
		{
			long now = Wall();
			if (now < _quietUntil)
			{
				Thread.Sleep((int)Math.Min(1000, _quietUntil - now));
				continue;
			}
			string since = _cursor > 0 ? Math.Max(_cursor - 2000, now - 270000).ToString(CultureInfo.InvariantCulture) : "270s";
			try
			{
				RoomTransport.Stream(_url, since, line =>
				{
					// One malformed relay line is not a transport failure: skipping it keeps the
					// valid packets behind it in the same batch and leaves Ready/backoff alone.
					// The topic is public, so any JSON object can arrive here, including one with
					// no event/time or with values of the wrong type. Contain all of that to this
					// line instead of letting it throw out to the backoff handler.
					try
					{
						Dictionary<string, object> envelope = RoomJson.Parse(line);
						if (envelope == null)
						{
							return;
						}
						string kind = RoomJson.Str(envelope.TryGetValue("event", out object eventValue) ? eventValue : null);
						if (kind == "open" || kind == "keepalive" || kind == "message")
						{
							_ready = true;
							_backoff = 6000;
						}
						if (kind != "message" || !envelope.TryGetValue("message", out object body) || !(body is string text))
						{
							return;
						}
						long at = Wall();
						RoomPacket packet = _accept(text, at);
						if (packet == null)
						{
							return;
						}
						long relayTime = envelope.TryGetValue("time", out object timeValue) ? RoomJson.Long(timeValue) : 0L;
						if (relayTime >= at - 270000 && relayTime <= at + 4000)
						{
							_cursor = Math.Max(_cursor, relayTime);
						}
						lock (_gate)
						{
							_events.Enqueue(packet);
							while (_events.Count > 128)
							{
								_events.Dequeue();
							}
						}
					}
					catch
					{
						// A bad envelope is one bad line, not a relay failure.
						return;
					}
				});
			}
			catch (Exception)
			{
				_ready = false;
				long delay = _backoff;
				_backoff = Math.Min(60000, _backoff * 2);
				_quietUntil = Wall() + delay;
			}
		}
	}

	static long Wall()
	{
		return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
	}

	public void Dispose()
	{
		_stop = true;
	}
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

internal sealed class RoomWithdrawal
{
	/// <summary>The signed "invisible" listing that hides the room in the public lobby.</summary>
	public readonly string Payload;
	public readonly long Expires;
	public long RetryAt;
	public int Attempts;

	public RoomWithdrawal(string payload, long expires)
	{
		Payload = payload;
		Expires = expires;
	}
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
	const int WithdrawLimit = 8;
	const int WithdrawMaxAttempts = 5;
	const long WithdrawTtlMs = 125000L;
	// A ready successor is only eligible while it is this fresh (see HandoffPayload). The tick
	// must prune/cap the set or a guest that drops without a leave grows it without bound.
	const long SuccessorWindowMs = 145000L;
	const int SuccessorLimit = 32;

	readonly IRoomHost _host;
	readonly object _gate = new object();
	readonly Queue<KeyValuePair<string, string>> _commands = new Queue<KeyValuePair<string, string>>();
	readonly Queue<KeyValuePair<long, string>> _outbox = new Queue<KeyValuePair<long, string>>();
	readonly Dictionary<string, RoomCue> _members = new Dictionary<string, RoomCue>(StringComparer.Ordinal);
	readonly Dictionary<string, RoomCue> _suggestions = new Dictionary<string, RoomCue>(StringComparer.Ordinal);
	readonly Dictionary<string, string> _sentSuggestions = new Dictionary<string, string>(StringComparer.Ordinal);
	readonly Dictionary<string, long> _chatSenders = new Dictionary<string, long>(StringComparer.Ordinal);
	readonly Dictionary<string, RoomCue> _successors = new Dictionary<string, RoomCue>(StringComparer.Ordinal);
	readonly HashSet<string> _votes = new HashSet<string>(StringComparer.Ordinal);
	readonly List<RoomChatLine> _chat = new List<RoomChatLine>();
	readonly List<RoomListing> _lobby = new List<RoomListing>();
	readonly Stopwatch _clock = Stopwatch.StartNew();

	Thread _worker;
	volatile bool _stop;
	RoomIdentity _id;
	RoomPacket _checks;
	RoomFeed _feed;
	string _notice = "";
	// Callbacks into the engine are queued here and published by Run(): they take the engine
	// lock, and taking it under _gate inverted the order Snapshot uses.
	string _hostNotice;
	bool _skipPending;
	string _name = "";
	string _title = "";
	string _chatDraft = "";
	string _chatDraftId = "";
	string _chatDraftKind = "";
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
	RoomCue _lastPlay;
	string _handoffFollow = "";
	RoomCue _pageReply;
	RoomQueuePage _queue;
	RoomQueuePage _queueSent;
	RoomQueuePage _page;
	KeyValuePair<string, int>? _pageRequest; // song, first
	long _pageRequestAt;
	bool _pageSent;
	bool _pageError;
	int _queueFirst;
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
	Task _lobbyWrite;
	int _lobbyRetries;
	long _lobbyUpdatedAt;
	Dictionary<string, RoomListing> _lobbyNewest = new Dictionary<string, RoomListing>(StringComparer.Ordinal);
	static bool _feedDisabled;

	// A failed withdraw is a small bounded outbox rather than a fire-and-forget POST: the helper
	// keeps the same listing until its TTL expires, retrying with exponential backoff. The seam
	// lets Verify inject a failing/succeeding transport without touching the network.
	static Action<string> _withdrawSendHook = null;
	// Verify seam: captures the public lobby listing payload instead of posting it to the
	// public ntfy topic, matching _withdrawSendHook.
	static Action<string> _lobbySendHook = null;
	readonly Dictionary<string, RoomWithdrawal> _withdrawals = new Dictionary<string, RoomWithdrawal>(StringComparer.Ordinal);
	Task<Exception> _withdrawWrite;
	string _withdrawInvitation;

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

	/// <summary>ntfy 429 replies carry a Retry-After in seconds; honour it up to five minutes so
	/// the relay can shed load instead of being hammered by a fixed retry.</summary>
	static long RetryDelay(Exception error, long fallback)
	{
		if (error is WebException web && web.Response is HttpWebResponse response && (int)response.StatusCode == 429)
		{
			string header = response.Headers["Retry-After"];
			if (!string.IsNullOrEmpty(header) && header.Length <= 6 && header.All(char.IsDigit)
				&& int.TryParse(header, out int seconds))
			{
				return Math.Max(fallback, Math.Min(300000L, seconds * 1000L));
			}
			return Math.Max(30000L, fallback);
		}
		return fallback;
	}

	public void Dispose()
	{
		_stop = true;
		_feed?.Dispose();
		Thread worker = _worker;
		if (worker != null && worker.IsAlive && worker != Thread.CurrentThread)
		{
			worker.Join(1000);
		}
		_id?.Dispose();
	}

	/// <summary>Copy into the snapshot the UI reads. Called with the engine lock released: the
	/// worker holds this gate and then asks the engine for its queue, so taking the two in the
	/// other order deadlocks.</summary>
	public void Publish(RoomView view)
	{
		lock (_gate)
		{
			PublishLocked(view, 0);
		}
	}

	/// <summary>Host snapshot with the engine's current row (index + 1). The engine reads its
	/// index under its own lock and passes it in: the worker holds this gate and then asks the
	/// engine for the queue, so this side must not reach back into the engine under _gate.</summary>
	public void PublishHost(RoomView view, int hostCurrent)
	{
		lock (_gate)
		{
			PublishLocked(view, hostCurrent);
		}
	}

	void PublishLocked(RoomView view, int hostCurrent)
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
		// Like the helper: the host draws its own queue window (_queue), a guest draws its
		// requested page or falls back to the host's broadcast window (_queue). The current row
		// is the host's own index for a host and the host window's first row for a guest, never
		// the requested page start.
		RoomQueuePage shown = host ? _queue : (_page ?? _queue);
		view.QueueFirst = shown == null ? 1 : shown.First;
		view.QueueTotal = shown == null ? 0 : shown.Total;
		view.QueueOrder = shown == null ? "order" : shown.Order;
		if (host)
		{
			view.QueueCurrent = shown == null ? 0 : (hostCurrent > 0 ? hostCurrent : shown.First);
		}
		else
		{
			view.QueueCurrent = _queue == null ? 0 : _queue.First;
		}
		view.QueueRows.Clear();
		if (shown != null)
		{
			view.QueueRows.AddRange(shown.Rows);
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
		view.ChatDraftId = _chatDraftId;
		view.ChatDraftKind = _chatDraftKind;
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

	/// <summary>The UI's copy of the view, taken under the room gate. Publish() and this copy are
	/// two separate gate acquisitions, so another Snapshot caller can rebuild the same view while
	/// it is copied; List&lt;T&gt; then tears (a null row, or a count that never existed) and the
	/// caught refresh is skipped. RoomView.Copy touches no engine state, so the engine lock is not
	/// taken here and the gate order stays the one Snapshot established.</summary>
	public RoomView Snapshot(RoomView view)
	{
		lock (_gate)
		{
			return view.Copy();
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
				FlushHost();
			}
			catch (Exception e)
			{
				Util.Log("room worker error: " + e.Message);
				lock (_gate)
				{
					if (_id != null && !_reconnecting)
					{
						_reconnecting = true;
						_refreshAt = Wall();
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
			_chatDraftId = DateTimeOffset.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
			_chatDraftKind = "chat";
			break;
		case "title_clipboard":
			if (_id != null && _id.Host)
			{
				_chatDraft = RoomHex.Text(ClipboardText(), RoomPacket.TitleLimit);
				_chatDraftId = DateTimeOffset.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
				_chatDraftKind = "title";
			}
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
		{
			// Read the ballot outside the gate: as a host it asks the engine for its cue.
			CurrentBallot(out string ballot, out long serial);
			lock (_gate)
			{
				if (_id != null && _id.Host)
				{
					UpdateVote(null, null, 0L, true, ballot, serial);
				}
			}
			break;
		}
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
					// 0 selects the window starting at the current row (IRoomHost.Queue).
					_queueFirst = Math.Max(0, first);
				}
				else if (_id != null && _current != null)
				{
					_pageError = false;
					if (first <= 0 || (_queue != null && first == _queue.First))
					{
						// No page requested (or the host window itself): drop the page reply and
						// fall back to the live host window.
						_page = null;
						_pageRequest = null;
						_pageSent = false;
					}
					else
					{
						_pageRequest = new KeyValuePair<string, int>(_current.Song, first);
						_pageRequestAt = Wall();
						_page = null;
						_pageSent = false;
					}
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
					// No window to page yet (no current queue): ignore the click so the first real
					// queue opens at its current row instead of at row 13.
					if (_queueFirst == 0 && _queue == null)
					{
						break;
					}
					int shown = _queueFirst > 0 ? _queueFirst : _queue.First;
					_queueFirst = Math.Max(1, shown + delta);
				}
				else if (_id != null && _current != null)
				{
					// The pager works off whatever the guest is shown: its requested page, or the
					// host window when no page reply is held.
					RoomQueuePage shown = _page ?? _queue;
					if (shown != null)
					{
						int first = Math.Max(1, shown.First + delta);
						_pageError = false;
						if (_queue != null && first == _queue.First)
						{
							_page = null;
							_pageRequest = null;
							_pageSent = false;
						}
						else
						{
							_pageRequest = new KeyValuePair<string, int>(_current.Song, first);
							_pageRequestAt = Wall();
							_pageSent = false;
						}
					}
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
				_refreshAt = Wall();
				_resume = _id != null && !_id.Host && _followed != null;
				_pollAt = _sendAt = _probeAt = 0L;
				_notice = "房间正在重连…";
			}
			break;
		}
	}

	void Notice(string text)
	{
		// Engine.Notice takes the engine lock. Calling it here, while the caller may hold _gate,
		// is the opposite order from Snapshot (engine lock, then room gate) and froze both
		// threads. The text is queued and Run() publishes it once the gate is released.
		lock (_gate)
		{
			_notice = text;
			_hostNotice = text;
		}
	}

	/// <summary>Publishes the callbacks that take the engine lock. Called by the worker between
	/// turns, never under _gate: a notice is one loop (120 ms) late, which no listener can see.</summary>
	void FlushHost()
	{
		string notice;
		bool skip;
		lock (_gate)
		{
			notice = _hostNotice;
			_hostNotice = null;
			skip = _skipPending;
			_skipPending = false;
		}
		if (!string.IsNullOrEmpty(notice))
		{
			_host.Notice(notice);
		}
		if (skip)
		{
			_host.Skip();
		}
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
		// Invitations are compared case-sensitively downstream; normalize before validating,
		// because RoomHex.Hex only accepts lowercase hex and would reject an uppercased code.
		string lower = argument == null ? null : argument.ToLowerInvariant();
		if (RoomHex.Hex(lower, 96, 96))
		{
			return lower;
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
		JoinHandoff(invitation, host, null);
	}

	/// <summary>A handoff reuses the departing host's signing key and shared secret: same room,
	/// new host. A normal create/join generates fresh ones as before.</summary>
	void JoinHandoff(string invitation, bool host, RoomIdentity successor)
	{
		RoomIdentity previous;
		lock (_gate)
		{
			previous = _id;
			_id = null;
		}
		previous?.Dispose();
		RoomFeed oldFeed;
		lock (_gate)
		{
			oldFeed = _feed;
			_feed = null;
		}
		oldFeed?.Dispose();
		RoomIdentity next;
		if (successor != null)
		{
			next = successor;
		}
		else
		{
			try
			{
				next = host ? new RoomIdentity(true) : new RoomIdentity(false, invitation);
			}
			catch (Exception)
			{
				Notice("邀请码无效，请让主持人用同版本重新创建房间");
				return;
			}
		}
		lock (_gate)
		{
			_id = next;
			_checks = new RoomPacket(null);
			_members.Clear();
			_successors.Clear();
			_suggestions.Clear();
			_sentSuggestions.Clear();
			_chat.Clear();
			_chat.AddRange(LoadChat());
			_chatSenders.Clear();
			_votes.Clear();
			_outbox.Clear();
			_current = _pending = _followed = null;
			_lastPlay = null;
				_handoffFollow = "";
			_pageReply = null;
			_queue = null;
			_queueSent = null;
			_page = null;
			_pageRequest = null;
			_pageSent = false;
			_pageError = false;
			_queueFirst = 0;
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
		if (!_feedDisabled)
		{
			RoomPacket checks = _checks;
			RoomIdentity joined = next;
			RoomFeed feed = new RoomFeed(next.Url, (payload, at) => checks.Accept(payload, joined, at));
			lock (_gate)
			{
				_feed = _id == next ? feed : null;
			}
			if (_feed != feed)
			{
				feed.Dispose();
			}
		}
		Notice(_notice);
		if (!host && successor == null && !string.IsNullOrEmpty(invitation))
		{
			Enqueue("handoff_ready", null);
		}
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
		LeaveRoom("", true);
	}

	/// <summary>With a ready successor the departing host hands the whole room over: the same
	/// signing key, queue, settings and playback position move to the new host. With nobody ready
	/// the old semantics stay — an ordinary leave and a room that dies with its host.</summary>
	void LeaveRoom(string notice, bool notify)
	{
		RoomIdentity id;
		string departure = null;
		string withdrawPayload = null;
		string withdrawInvitation = null;
		RoomFeed feed;
		// Both of these take the engine lock: the handoff queue and the current cue. Ask before
		// _gate is taken, never under it — Snapshot takes the engine lock first.
		RoomQueuePage handoff = notify ? _host.Queue(1, RoomPacket.HandoffQueueLimit) : null;
		string song = CurrentSong();
		lock (_gate)
		{
			id = _id;
			feed = _feed;
			_feed = null;
			if (id != null && id.Host && notify)
			{
				Dictionary<string, object> payload = HandoffPayload(id, handoff);
				departure = payload != null
					? RoomPacket.Packet(id, "handoff", _name, "host", payload)
					: RoomPacket.Packet(id, "leave", _name, "host");
			}
			else if (id != null && notify)
			{
				departure = RoomPacket.Packet(id, "leave", _name, "guest");
			}
			// A listed host must leave a withdraw behind, otherwise the room stays in the
			// public lobby until the listing TTL expires. Build it while the id is alive.
			if (id != null && id.Host && _listed)
			{
				withdrawInvitation = id.Invitation;
				withdrawPayload = RoomListing.Build(id, false, _name, LobbyMembers(_members.Count), song, _title);
			}
			_id = null;
		}
		if (id != null)
		{
			try
			{
				if (departure != null)
				{
					RoomTransport.Send(id.Url, departure);
				}
			}
			catch
			{
			}
			id.Dispose();
		}
		feed?.Dispose();
		lock (_gate)
		{
			_members.Clear();
			_successors.Clear();
			_current = _pending = _followed = null;
			_lastPlay = null;
				_handoffFollow = "";
			_queue = _page = null;
			_queueFirst = 0;
			_pageRequest = null;
			_lobbyState = "idle";
			_listed = false;
			_notice = string.IsNullOrEmpty(notice) ? "已离开房间" : notice;
		}
		Notice(_notice);
		if (withdrawPayload != null)
		{
			EnqueueWithdraw(withdrawInvitation, withdrawPayload, Mono());
		}
	}

	/// <summary>Built under _gate, so the engine queue page it needs is fetched by the caller:
	/// _host.Queue takes the engine lock and must never run inside the room gate.</summary>
	Dictionary<string, object> HandoffPayload(RoomIdentity id, RoomQueuePage page)
	{
		long now = Wall();
		KeyValuePair<string, RoomCue>? best = null;
		foreach (var pair in _successors)
		{
			long window = _members.ContainsKey(pair.Key) ? SuccessorWindowMs : 15000L;
			if (now - pair.Value.TimeMs > window)
			{
				continue;
			}
			if (best == null || pair.Value.TimeMs < best.Value.Value.TimeMs
				|| (pair.Value.TimeMs == best.Value.Value.TimeMs && string.CompareOrdinal(pair.Key, best.Value.Key) < 0))
			{
				best = pair;
			}
		}
		if (best == null)
		{
			return null;
		}
		RoomCue cue = _lastPlay;
		string song = cue == null ? "" : cue.Song;
		List<string> tracks = page == null ? new List<string>() : page.Rows.ToList();
		if (song.Length > 0 && !tracks.Contains(song))
		{
			tracks.Insert(0, song);
		}
		if (tracks.Count > RoomPacket.HandoffQueueLimit)
		{
			tracks.RemoveRange(RoomPacket.HandoffQueueLimit, tracks.Count - RoomPacket.HandoffQueueLimit);
		}
		byte[] shared = new byte[16];
		using (var random = RandomNumberGenerator.Create())
		{
			random.GetBytes(shared);
		}
		return new Dictionary<string, object>
		{
			{ "invitation", RoomHex.Lower(shared) + best.Value.Value.Identity },
			{ "room_title", _title }, { "listed", _listed }, { "requests", _requests },
			{ "review", _review }, { "voting", _voting }, { "song", song },
			{ "position_ms", cue == null ? 0L : Math.Max(0L, Math.Min(86400000L, cue.PositionMs)) },
			{ "playing", cue != null && cue.Playing },
			{ "track_title", cue == null ? "" : cue.Title }, { "artist", cue == null ? "" : cue.Artist },
			{ "tracks", tracks.ToArray() }, { "order", page == null ? "order" : page.Order }
		};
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
				_queueFirst = 0;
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
		long now = Mono();
		// The listing carries the current song, which a host reads from the engine cue.
		string song = CurrentSong();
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
				payload = RoomListing.Build(id, false, _name, LobbyMembers(_members.Count), song, _title);
			}
			else
			{
				_lobbyPublishAt = 0L;
				_withdrawals.Remove(id.Invitation);
			}
		}
		if (payload != null)
		{
			EnqueueWithdraw(id.Invitation, payload, now);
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
		// The ballot is read before the gate: as a host it comes from the engine cue, which
		// takes the engine lock, and Snapshot takes that lock before the room gate.
		CurrentBallot(out string track, out long epoch);
		lock (_gate)
		{
			if (_id == null)
			{
				return;
			}
			if (_id.Host)
			{
				UpdateVote(_id.Sender, track, epoch, false, track, epoch);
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

	/// <summary>Never asks the engine for anything, so it is safe under _gate: the ballot and its
	/// epoch arrive from the caller, which read them outside the gate, and the skip is queued for
	/// FlushHost instead of taking the engine lock here.</summary>
	void UpdateVote(string sender, string track, long epoch, bool confirm, string ballot, long serial)
	{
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
			_skipPending = true;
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

	/// <summary>The song and epoch a vote or a listing is about. A host reads them from the
	/// engine cue, which takes the engine lock, so every caller runs this outside _gate.</summary>
	void CurrentBallot(out string song, out long epoch)
	{
		if (_id != null && _id.Host)
		{
			RoomCue cue = _host.Cue();
			song = cue == null || !cue.Ready || !RoomHex.Hex(cue.Song, 1, 18, "[1-9][0-9]{0,17}")
				? "" : cue.Song;
			epoch = cue == null ? 0L : cue.Epoch;
			return;
		}
		song = _current == null ? "" : _current.Song;
		epoch = _current == null ? 0L : _current.Epoch;
	}

	string CurrentSong()
	{
		CurrentBallot(out string song, out _);
		return song;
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
			if (_lobbySendHook != null)
			{
				_lobbySendHook(payload);
			}
			else
			{
				RoomTransport.Send(RoomPacket.LobbyUrl, payload);
			}
		}
		catch
		{
		}
	}

	/// <summary>Queue the "invisible" listing under its invitation. The outbox is capped so a
	/// room toggling public/private cannot grow state without bound; the least urgent entry is
	/// dropped when full. Re-enqueueing the same invitation restarts its TTL and retry budget.</summary>
	void EnqueueWithdraw(string invitation, string payload, long now)
	{
		if (string.IsNullOrEmpty(invitation) || payload == null)
		{
			return;
		}
		lock (_gate)
		{
			if (!_withdrawals.ContainsKey(invitation) && _withdrawals.Count >= WithdrawLimit)
			{
				string oldest = _withdrawals.OrderByDescending(x => x.Value.RetryAt).First().Key;
				_withdrawals.Remove(oldest);
				Util.Log("lobby withdraw queue full, dropped " + oldest);
			}
			_withdrawals[invitation] = new RoomWithdrawal(payload, now + WithdrawTtlMs);
		}
	}

	/// <summary>The send itself returns its exception instead of swallowing it, so the Step loop
	/// can tell a permanent 4xx from a transient failure or a 429 with Retry-After.</summary>
	Exception SendWithdraw(string payload)
	{
		try
		{
			if (_withdrawSendHook != null)
			{
				_withdrawSendHook(payload);
			}
			else
			{
				RoomTransport.Send(RoomPacket.LobbyUrl, payload);
			}
			return null;
		}
		catch (Exception e)
		{
			return e;
		}
	}

	/// <summary>Drain one finished withdraw write and start the next due one. Runs on the room
	/// worker but never does I/O inline: the POST is a Task, matching the helper's lobby pool.</summary>
	void StepWithdraw(long mono)
	{
		Task<Exception> write = _withdrawWrite;
		string invitation = _withdrawInvitation;
		if (write != null && write.IsCompleted)
		{
			_withdrawWrite = null;
			_withdrawInvitation = null;
			Exception error;
			try
			{
				error = write.Result;
			}
			catch (Exception e)
			{
				error = e;
			}
			RoomWithdrawal entry = null;
			bool pending = invitation != null && _withdrawals.TryGetValue(invitation, out entry);
			if (pending)
			{
				if (error == null)
				{
					_withdrawals.Remove(invitation);
				}
				else
				{
					// 4xx except 408/429 is permanent (the payload itself was rejected).
					bool permanent = error is WebException web && web.Response is HttpWebResponse response
						&& (int)response.StatusCode >= 400 && (int)response.StatusCode < 500
						&& (int)response.StatusCode != 408 && (int)response.StatusCode != 429;
					long delay = permanent ? 0L : RetryDelay(error, 1000L << entry.Attempts);
					entry.RetryAt = mono + delay;
					if (permanent || entry.Attempts >= WithdrawMaxAttempts || entry.RetryAt >= entry.Expires)
					{
						_withdrawals.Remove(invitation);
						Util.Log("lobby withdraw gave up: " + error.Message);
					}
					else
					{
						Util.Log("lobby withdraw failed: " + error.Message);
					}
				}
			}
		}
		if (_withdrawWrite != null)
		{
			return;
		}
		foreach (string key in _withdrawals.Keys.ToArray())
		{
			if (mono >= _withdrawals[key].Expires)
			{
				_withdrawals.Remove(key);
				Util.Log("lobby withdraw expired: " + key);
			}
		}
		foreach (var pair in _withdrawals.OrderBy(x => x.Value.RetryAt).ToArray())
		{
			if (mono >= pair.Value.RetryAt)
			{
				pair.Value.Attempts++;
				_withdrawInvitation = pair.Key;
				_withdrawWrite = Task.Run(() => SendWithdraw(pair.Value.Payload));
				break;
			}
		}
	}

	void Step()
	{
		long mono = Mono();
		long wall = Wall();
		// The replay set is bounded only if the tick prunes it; nothing else does. It runs
		// outside _gate so the nonce lock is never nested inside the room gate, and before the
		// early return below so a room that was just left cannot leave a full set behind.
		_checks?.Prune(wall);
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
			// handoff_ready is recorded by the host and keyed by sender; a guest that vanishes
			// never sends leave, and fresh keys mint new senders. Drop stale successors first,
			// then bound the set so a long-lived host cannot accumulate them forever. A packet
			// arriving this tick is fresh (TimeMs ~= wall), so it survives this prune.
			foreach (string sender in _successors.Keys.ToArray())
			{
				if (wall - _successors[sender].TimeMs > SuccessorWindowMs)
				{
					_successors.Remove(sender);
				}
			}
			while (_successors.Count > SuccessorLimit)
			{
				string oldest = _successors.OrderBy(x => x.Value.TimeMs).First().Key;
				_successors.Remove(oldest);
			}
			if (!string.IsNullOrEmpty(_hostSender) && !_members.ContainsKey(_hostSender) && !_reconnecting)
			{
				_reconnecting = true;
				_refreshAt = Wall();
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

		RoomFeed feed;
		bool live;
		lock (_gate)
		{
			// Accept() writes _members/_chat/_suggestions, which Publish()/Snapshot() enumerate
			// under this same gate: the feed drain has to hold it like the Poll() fallback does.
			feed = _feed;
			live = feed != null && feed.Ready;
			if (feed != null)
			{
				foreach (RoomPacket packet in feed.Drain())
				{
					try
					{
						Accept(id, packet, mono, Wall());
					}
					catch (Exception e)
					{
						Util.Log("room feed receive error: " + e.Message);
					}
				}
			}
			// A live feed is the acknowledgement a successful poll would be: without this a
			// reconnect (or a lapsed host presence) never recovers while the stream stays open.
			if (live && _id == id)
			{
				RecoverLocked(id, mono);
			}
		}
		if (!live)
		{
			Poll(id, mono);
		}
		StepPages(id, mono, wall);
		SendOutbox(mono, wall);
		PublishRoom(mono, wall);
		StepLobby(id, mono);
	}

	void Poll(RoomIdentity id, long mono)
	{
		bool due;
		long quiet;
		RoomFeed feed;
		lock (_gate)
		{
			feed = _feed;
			quiet = feed == null ? 0L : feed.QuietUntil;
			due = mono >= _pollAt && _id == id
				&& !(feed != null && feed.Ready && mono < quiet);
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
					_refreshAt = Wall();
					_notice = "房间正在重连…";
				}
				_pollAt = mono + RetryDelay(e, 6000L);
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
			// A host has no peer to confirm recovery. Matching the helper, the next successful
			// read (live feed or poll) is the acknowledgement: without this a single timeout
			// leaves F7 stuck on 正在重连… until the plugin is restarted.
			RecoverLocked(id, mono);
			bool chatFast = mono < _chatWatch + 15000L;
			_pollAt = mono + (chatFast ? 6000L : 12000L);
		}
	}

	/// <summary>Confirms reconnection after the relay delivered something: a live feed tick or a
	/// successful poll. Runs under _gate and never calls back into the engine, so the lock order
	/// stays Snapshot's.</summary>
	void RecoverLocked(RoomIdentity id, long mono)
	{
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
			// A guest has no successful read to confirm recovery: it must ping the host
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
	}

	void Receive(RoomIdentity id, string payload, long mono, long wall)
	{
		RoomPacket packet = _checks.Accept(payload, id, wall);
		if (packet == null)
		{
			return;
		}
		Accept(id, packet, mono, wall);
	}

	void Accept(RoomIdentity id, RoomPacket packet, long mono, long wall)
	{
		string sender = packet.Sender;
		string kind = packet.Kind;
		if (kind == "handoff" && !id.Host)
		{
			TakeHandoff(id, packet);
			return;
		}
		if (kind == "handoff" && id.Host)
		{
			return;
		}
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
			|| kind == "title" || kind == "handoff_ready")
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
		if (kind == "handoff_ready")
		{
			return;
		}
		if (kind == "leave")
		{
			_members.Remove(sender);
			_successors.Remove(sender);
			if (sender == _hostSender && !id.Host)
			{
				// The host left without handing over: the room dies with it, as it always has.
				LeaveRoom("主持人已关闭房间", false);
				return;
			}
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
			_sendAt = Math.Min(_sendAt, Math.Max(0L, _lastSend + 2500L));
			// A fresh member's pulled-forward beat may land while the host is not ready (presence
			// only). Clearing _queueSent makes the next ready publish re-send the window, so a
			// guest that joined after the relay history expired does not sit on an empty queue
			// until the 120 s heartbeat; a steady-state tick keeps it quiet once re-populated.
			_queueSent = null;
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
			string song = packet.Text("song");
			if (_queue != null && _queue.Song != song)
			{
				_queue = null;
			}
			// Upstream clears room_page/room_page_request/room_page_error when the host moves to
			// a different song: the guest's old page reply belongs to the previous queue and
			// would otherwise keep showing its rows as the new song's window.
			if (_current != null && _current.Song != song)
			{
				_page = null;
				_pageRequest = null;
				_pageError = false;
			}
			_current = new RoomCue
			{
				Song = song,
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
		if (!string.IsNullOrEmpty(_handoffFollow) && _handoffFollow == cue.Song)
		{
			_followed = cue;
			_revision = stamp;
			_handoffFollow = null;
		}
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
				CurrentBallot(out string ballot, out long serial);
				UpdateVote(sender, packet.Text("song"), packet.Num("epoch"), false, ballot, serial);
			}
			else if (kind == "handoff_ready")
			{
				// Only the host records ready successors. This must stay inside this branch,
				// ahead of the return: a guest's control never reaches the guest-side branch.
				if (!_successors.TryGetValue(sender, out RoomCue known) || known.TimeMs < packet.Time)
				{
					_successors[sender] = new RoomCue
					{
						Sender = sender, Identity = packet.Identity ?? "", TimeMs = packet.Time,
						Name = packet.Text("name")
					};
				}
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

	/// <summary>A guest accepts a host's handoff: new invitation, same signing key, queue and
	/// settings from the packet, and a follow when the song is different.</summary>
	void TakeHandoff(RoomIdentity old, RoomPacket packet)
	{
		string invite = packet.Text("invitation");
		if (string.IsNullOrEmpty(invite) || invite.Length != 96)
		{
			return;
		}
		// The invitation's fingerprint is the successor's own signing identity. Reuse that key
		// (a clone, so JoinHandoff disposing the old identity cannot pull it out from under us)
		// instead of minting a fresh one, and normalize case before comparing hex material.
		invite = invite.ToLowerInvariant();
		RoomKey successorKey;
		byte[] shared;
		try
		{
			successorKey = RoomKey.FromPrivate(old.Key.PrivateBlob());
			shared = RoomHex.Bytes(invite.Substring(0, 32));
		}
		catch (Exception e)
		{
			// Only the invited guest's own signing key is cloned here. If the clone fails, the
			// chosen successor would otherwise sit in a dead topic until presence expiry and
			// then be stuck on a permanent "房间正在重连…". The invite's fingerprint names it;
			// non-chosen guests (whose identity differs) still fall through silently.
			if (old.Key.Identity == invite.Substring(32))
			{
				Util.Log("handoff key clone failed for invited successor: " + e.Message);
				LeaveRoom("", false);
				// The host-closed room notice already exists in both Lang files: reuse it
				// rather than introducing new user-visible text here.
				Notice("主持人已关闭房间");
			}
			return;
		}
		if (shared == null || successorKey.Identity != invite.Substring(32))
		{
			successorKey.Dispose();
			return;
		}
		bool wasHost = old.Host;
		// TakeHandoff only runs on a guest receiving the host's handoff: the successor becomes
		// the new host, so the promoted identity and membership must both carry Host = true.
		bool promoted = !wasHost;
		bool auto = _auto;
		bool following = _followed != null;
		string current = _current == null ? "" : _current.Song;
		string song = packet.Text("song");
		var next = new RoomIdentity(promoted, invite, successorKey, shared);
		JoinHandoff(invite, promoted, next);
		bool followNow;
		RoomCue cue;
		var tracks = (packet.Get("tracks") as object[] ?? new object[0]).Cast<string>().ToList();
		cue = new RoomCue
		{
			Song = song, Title = packet.Text("track_title"), Artist = packet.Text("artist"),
			PositionMs = packet.Num("position_ms"), Playing = packet.Flag("playing"),
			Order = packet.Text("order"), Tracks = tracks,
			TimeMs = packet.Time, Sender = packet.Sender
		};
		lock (_gate)
		{
			_title = packet.Text("room_title");
			_listed = packet.Flag("listed");
			_requests = packet.Flag("requests");
			_review = packet.Flag("review");
			_voting = packet.Flag("voting");
			_auto = auto;
			_notice = promoted ? "上一位主持人已退出，你已接任" : "已切换到新主持人";
			followNow = !wasHost && song.Length > 0 && current != song;
			if (!wasHost)
			{
				_handoffFollow = song == current ? song : "";
				_resume = following;
			}
		}
		Notice(_notice);
		if (followNow)
		{
			_host.Follow(cue);
		}
	}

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
		RoomCue reply;
		int first;
		string name;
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
			reply = _pageReply;
			first = _pageFirst;
			name = _name;
			// Consumed here so a second turn cannot answer the same request twice.
			_pageReply = null;
			if (reply == null)
			{
				if (!id.Host && _pageRequest != null && !_pageSent && _current != null)
				{
					payload = RoomPacket.Packet(id, "queue_get", name, "guest", new Dictionary<string, object>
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
		}
		if (reply != null)
		{
			// _host.Queue takes the engine lock, so it runs here rather than under _gate: the
			// worker and Snapshot must never take the two locks in opposite orders.
			RoomQueuePage page = _host.Queue(first, QueueLimit);
			if (page != null && page.Song == reply.Song && page.First == first)
			{
				payload = RoomPacket.Packet(id, "queue_page", name, "host", new Dictionary<string, object>
				{
					{ "recipient", reply.Sender }, { "song", page.Song }, { "first", page.First },
					{ "total", page.Total }, { "order", page.Order }, { "rows", page.Rows.ToArray() }
				});
			}
			if (payload != null)
			{
				lock (_gate)
				{
					_pageAt = mono + 6000L;
				}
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
			if (id == null || mono < _lastSend + 2500L)
			{
				return;
			}
			heartbeat = mono >= _sendAt;
		}
		bool host = id.Host;
		RoomCue cue = _host.Cue();
		// Only a protocol-valid room song id is broadcast: a local-library track (24-hex hash)
		// fails every guest's packet validation, so guests would prune the host and a later
		// handoff would carry the invalid _lastPlay.
		bool ready = host && cue != null && cue.Ready && RoomHex.Hex(cue.Song, 1, 18, "[1-9][0-9]{0,17}");
		// The host's own queue window exists whenever its queue is non-empty: the host view and
		// the F7 room_queue_* rows draw it even while the decoder is not ready to broadcast.
		RoomQueuePage queue = null;
		if (host)
		{
			queue = _host.Queue(_queueFirst, QueueLimit);
			if (queue == null && _queueFirst > 0)
			{
				// The stored start is past the queue end (shorter queue or a click past the
				// last page): fall back to the current-row window and forget the stale start
				// so the next pager click bases itself on the shown window.
				_queueFirst = 0;
				queue = _host.Queue(0, QueueLimit);
			}
		}
		// The queue packet tells guests where the host is now, so it always starts at the current
		// row (upstream room_queue_snapshot()), independent of the host's own browse page.
		RoomQueuePage sentQueue = queue;
		if (host && ready && _queueFirst > 0)
		{
			sentQueue = _host.Queue(0, QueueLimit);
		}
		string stamp = ready ? cue.Epoch + ":" + (cue.Playing ? "1" : "0") + ":" + cue.Song : "";
		// A queue packet only leaves the host when ready, so the sent window can only be compared
		// then: _queueSent is never written while not ready while sentQueue is built for any
		// non-empty host queue, which otherwise turned every 2.5 s tick into a presence publish.
		if (!heartbeat && (!host || (stamp == _revision && SameQueue(queue, _queue)
			&& (!ready || SameQueue(sentQueue, _queueSent)))))
		{
			return;
		}
		if (host)
		{
			// The ballot is read before the gate: as a host it comes from the engine cue, which
			// takes the engine lock, and Snapshot takes that lock before the room gate. UpdateVote
			// mutates _votes and the outbox, which PublishLocked/SendOutbox touch under _gate.
			CurrentBallot(out string ballot, out long serial);
			lock (_gate)
			{
				UpdateVote(null, null, 0L, false, ballot, serial);
			}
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
			if (sentQueue != null && (heartbeat || !SameQueue(sentQueue, _queueSent))
				&& Enqueue("queue", new Dictionary<string, object>
				{
					{ "song", sentQueue.Song }, { "first", sentQueue.First }, { "total", sentQueue.Total },
					{ "order", sentQueue.Order }, { "rows", sentQueue.Rows.ToArray() }
				}) != null)
			{
				_queueSent = sentQueue;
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
			if (host)
			{
				_queue = queue;
			}
			_lastSend = mono;
			if (heartbeat)
			{
				_sendAt = mono + 120000L;
			}
			if (host)
			{
				// Upstream sets room_revision = stamp for the host on every publish, including the
				// empty stamp when nothing is playing. Keeping the old stamp after playback stops
				// made every 2.5 s tick look like a state change and flooded the room with presence.
				_revision = stamp;
			}
			if (host && ready)
			{
				_lastPlay = new RoomCue
				{
					Song = cue.Song, Title = cue.Title, Artist = cue.Artist,
					PositionMs = cue.PositionMs, TimeMs = Wall(), Playing = cue.Playing,
					Sender = id.Sender
				};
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
		if (a == null || b == null)
		{
			// Upstream compares None == None as unchanged: two absent windows are the same state.
			return a == null && b == null;
		}
		return a.Song == b.Song && a.First == b.First && a.Total == b.Total
			&& a.Order == b.Order && a.Rows.SequenceEqual(b.Rows);
	}

	void StepLobby(RoomIdentity id, long mono)
	{
		StepWithdraw(mono);
		// Collect a finished job first. The long-poll can hang for seconds; running it on the
		// room worker blocked every room command behind it (create/join/chat/queue froze).
		// All lobby I/O runs on its own task; the worker only starts and collects jobs, exactly
		// like the helper's dedicated lobby_pool. A job is never aborted, just ignored if the
		// room changed while it was in flight.
		Task<List<string>> job = _lobbyJob;
		if (job != null && job.IsCompleted)
		{
			string kind = _lobbyJobKind;
			_lobbyJob = null;
			_lobbyJobKind = null;
			try
			{
				if (kind == "poll")
				{
					List<string> rows = job.Result;
					var found = new Dictionary<string, RoomListing>(StringComparer.Ordinal);
					foreach (string row in rows)
					{
						RoomListing listing;
						try
						{
							listing = RoomListing.Accept(row, Wall());
						}
						catch (Exception e)
						{
							// One junk message on the public topic must not discard the batch.
							Util.Log("lobby row rejected: " + e.Message);
							continue;
						}
						if (listing != null)
						{
							found[listing.Invitation] = listing;
						}
					}
					lock (_gate)
					{
						foreach (var pair in _lobbyNewest)
						{
							if (!found.ContainsKey(pair.Key))
							{
								found[pair.Key] = pair.Value;
							}
						}
						_lobbyNewest = found.Values.OrderByDescending(x => x.Time).Take(512)
							.ToDictionary(x => x.Invitation, StringComparer.Ordinal);
						_lobby.Clear();
						_lobby.AddRange(_lobbyNewest.Values.Where(x => x.Visible).Take(30));
						_lobbyUpdatedAt = Wall() / 1000L;
						_lobbyState = "ready";
						_lobbyRetries = 0;
					}
				}
			}
			catch (Exception e)
			{
				if (kind == "poll")
				{
					Exception cause = (e is AggregateException agg && agg.InnerExceptions.Count > 0)
						? agg.InnerExceptions[0] : e;
					Util.Log("lobby poll failed: " + cause.Message);
					lock (_gate)
					{
						_lobbyState = "error";
						if (_lobbyRetries < 1)
						{
							_lobbyRetries++;
							_lobbyRequested = true;
							_lobbyPollAt = mono + 2000L;
						}
						else
						{
							_lobbyRetries = 0;
							_lobbyPollAt = mono + RetryDelay(cause, 10000L);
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
			string since;
			lock (_gate)
			{
				long seconds = Wall() / 1000L;
				since = _lobbyUpdatedAt > 0 && seconds - _lobbyUpdatedAt < 123L
					? (_lobbyUpdatedAt - 8L).ToString(CultureInfo.InvariantCulture) : "125s";
			}
			_lobbyJobKind = "poll";
			_lobbyJob = Task.Run(() => (_lobbyPollHook != null) ? _lobbyPollHook()
				: RoomTransport.Poll(RoomPacket.LobbyUrl, since));
			return;
		}
		if (listed)
		{
			// first = 0 is the current-row window: a host playing row 15 must list Q15, not row 1.
			RoomQueuePage page = _host.Queue(0, 1);
			string track = page == null ? "" : page.Rows.FirstOrDefault() ?? "";
			string listing = RoomListing.Build(id, true, _name, LobbyMembers(_members.Count), track, _title);
			// Publishing must not block a poll behind it: the upstream helper uses a second pool.
			if (_lobbyWrite == null || _lobbyWrite.IsCompleted)
			{
				_lobbyWrite = Task.Run(() => LobbySend(listing));
			}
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

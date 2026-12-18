using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Hd2Qd.HD2Music;

public sealed partial class Engine : IDisposable, IRoomHost
{
	private sealed class RecentEntry
	{
		public string Id = "";
		public string Title = "";
		public string Artist = "";
		public string Path = "";
		public string Source = "";
		public string CoverUrl = "";
		public string Album = "";
		public double Duration;
	}

	private sealed class LocalTrack
	{
		public string Id = "";
		public string Path = "";
		public string Title = "";
		public string Artist = "";
		public string Album = "";
		public double Duration;
		// The index stores art_stamp only. The cover bytes are read from the file when the art
		// is actually shown (Engine.LocalCoverBytes): inline base64 art made the index hundreds
		// of megabytes at library size and could throw OutOfMemoryException at the 5000-track cap.
		// art_stamp of the chosen sidecar (size + mtime), empty for an embedded cover. Kept in the
		// index and in the art cache key so replacing a cover invalidates the decoded texture.
		public string CoverStamp = "";
	}

	/// <summary>1.3.9 local favorites: an id/title/artist triplet that survives a rescan even
	/// when its file has left the index; such rows are published as unavailable.</summary>
	private sealed class LocalFavorite
	{
		public string Title = "";
		public string Artist = "";
	}

	private sealed class PasswordCredentials
	{
		public string Country;

		public string Phone;

		public Session Session;
	}

	private sealed class MixMarker
	{
		public int Serial;

		public string List = "";

		public int Index;

		// The id of the row the prefetch was built for. A queue edit can move a different row
		// into Index before the transition fires; UpdateMix must reject that stale marker so it
		// does not pair prefetched audio with a different row's title/cover/duration.
		public string TrackId = "";

		public override string ToString()
		{
			return Serial + "|" + List + "|" + Index + "|" + TrackId;
		}
	}

	private readonly Dictionary<string, Task<CoverArt>> _artTasks = new Dictionary<string, Task<CoverArt>>(StringComparer.Ordinal);

	// Bounded: a full-size texture is ~900 KB, so a long session must not keep every cover it
	// has shown. ArtCache evicts least-recently-used entries; _lock still guards all of it.
	private readonly ArtCache _artCache = new ArtCache();

	private readonly Dictionary<string, string> _recommendTiles = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> _recommendKeys = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> _listTiles = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> _listKeys = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly HashSet<string> _visibleLists = new HashSet<string>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> _recommendFiles = new Dictionary<string, string>(StringComparer.Ordinal);

	private int _artRunning;

	private readonly Dictionary<string, double> _artRetryAt = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly Dictionary<string, double> _artRetryDelay = new Dictionary<string, double>(StringComparer.Ordinal);

	private bool _artCleanupDone;

	private string _coverUrl = "";

	private string _coverRoot = "";

	private string _coverPreviewKey = "";

	private string _coverTextureKey = "";

	private string _roomCoverKey = "";

	private string _miniKey = "";

	private bool _coverLoading;

	private string _islandCoverKey = "";

	private string _islandCoverId = "";

	private string _islandNextKey = "";

	private string _islandNextId = "";

	public static readonly string[] Qualities = new string[5] { "standard", "higher", "exhigh", "lossless", "hires" };

	public static readonly string[] Orders = new string[4] { "order", "shuffle", "loop", "repeat" };

	/// <summary>The mod sends every F7 click through the shared command files, including while
	/// this listener is in someone else's room. Upstream drops these at the command boundary.</summary>
	static readonly HashSet<string> GuestPlaybackCommands = new HashSet<string>(StringComparer.Ordinal)
	{
		"playlist", "track_play", "next", "prev", "toggle", "seek", "audition", "daily",
		"fm", "radio_play", "podcast_play", "search_play", "search_enqueue", "queue_edit", "order", "pause"
	};

	static readonly string RustDataRoot = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HD2Music-RustPreview", "Data");

	static readonly string RustModRoot = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HD2Music");

	internal static string LockRootOverride;

	internal static string RustLockRootOverride;

	/// <summary>Test seams that redirect helper-state probing away from the real LocalAppData
	/// roots (ncm_state.txt); null or empty uses the production root.</summary>
	internal static string RustDataRootOverride;

	internal static string RustModRootOverride;

	/// <summary>Test seam that replaces the 1.5.0 helper's Data root while probing its
	/// default Music folder; null uses the real LocalAppData Data root.</summary>
	internal static string UpstreamMusicRootOverride;

	static string UpstreamDataRoot => UpstreamMusicRootOverride
		?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"HD2Music-RustPreview", "Data");

	/// <summary>The helper state roots with the same override fallback StateRootWithFreshFile uses:
	/// an empty or null test override falls back to the production LocalAppData root. DataHub is
	/// built from these so a test engine calling Start()/LoopRun() never probes or writes the real
	/// handshake directories.</summary>
	static string EffectiveRustDataRoot => string.IsNullOrEmpty(RustDataRootOverride) ? RustDataRoot : RustDataRootOverride;

	static string EffectiveRustModRoot => string.IsNullOrEmpty(RustModRootOverride) ? RustModRoot : RustModRootOverride;

	public readonly string Root;

	internal string EffectiveModRoot => _dataHub != null ? _dataHub.ModRoot : Root;

	internal string ModPath(string name) => Path.Combine(EffectiveModRoot, name);

	internal string ModCmdPath(string name) => Path.Combine(EffectiveModRoot, name);

	public string FfmpegPath;

	public NeteaseClient Api;

	public StreamPlayer Player;

	/// <summary>Test seam for room-follow track lookup; null uses the live NetEase API.</summary>
	internal static Func<string, object> RoomTrackLookup;

	/// <summary>Test seam for remote cover downloads; null uses CoverService.Load.</summary>
	internal static Func<string, int, bool, object> ArtLoadSource;

	/// <summary>Test seam for clipboard-backed commands; null reads the real clipboard.</summary>
	internal static Func<string> ClipboardText = null;

	/// <summary>Offline seams for login callbacks; null uses the live NetEase API. Verify drives
	/// two superseded requests out of order to prove their callbacks cannot apply stale state.</summary>
	internal static Func<string, object> QrScanSource;
	internal static Action<string, string> SmsSendSource;

	// Offline seams for the account half of SMS/cookie login: phone / raw cookie -> AccountInfo.
	// Verify holds an older callback here while a newer login finishes, so it can prove the older
	// callback cannot accept its session, set _qrResult="success" and close the login window.
	internal static Func<string, object> SmsValidateSource;
	internal static Func<string, object> CookieAccountSource;

	// Offline seams for the account refresh (saved login at Start, QR success and the manual
	// refresh button). Verify pins one refresh in flight while a newer sign-in completes.
	internal static Func<object> AccountRefreshSource;
	internal static Func<string, int, string, Dictionary<string, object>> KugouSideDtSource;
	internal static Func<string, object> PlaylistsRefreshSource;

	/// <summary>Test seam for audio output enumeration; null uses WaveOut.Devices.</summary>
	internal static Func<List<KeyValuePair<string, string>>> DeviceSource;

	private readonly object _lock = new object();

	private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();

	// Playback epoch: bumped by every new play intent and on Stop/cancel. A posted action
	// inherits the epoch captured at enqueue, so an older StartPlayAt, Recover retry or queued
	// playback action cannot revive playback after a Stop or a newer play request. The epoch gate
	// only serializes the epoch check plus Player.Start against Stop's bump plus Player.Close;
	// it is never Engine's _lock, so a slow close cannot block state readers.
	private int _playEpoch;

	// Playback epoch that owns the stream currently loaded in the player. Auto-continuations
	// posted from Step() belong to the stream that just ended, not to whichever intent is
	// current when its outcome is finally read: a newer play landing in between must not have
	// its epoch stamped onto the old stream's repeat/advance/recover. A seamless prefetch or
	// automix transition stays inside the same play intent, so the epoch is unchanged there.
	private int _streamEpoch;

	private readonly object _playGate = new object();

	[ThreadStatic]
	private static bool _hasCarriedPlayEpoch;

	[ThreadStatic]
	private static int _carriedPlayEpoch;

	private readonly Stopwatch _clock = Stopwatch.StartNew();

	private Thread _worker;

	private Thread _loop;

	private Thread _spectrumLoop;

	private volatile bool _stopped;

	private readonly List<FileStream> _locks = new List<FileStream>();

	// answers the mod's Data Hub handshake; idle on 1.2.5 and older, whose body ships inline
	private DataHub _dataHub;

	private bool _lockedOut;
	private DateTime _volumeSavedAt;

	// read-only follow of an external player through Windows SMTC; never owns playback
	private bool _smtcFollow;

	// created on the first poll, not in the constructor: a machine whose WinRT contracts are
	// missing must still load the plugin and play
	private SmtcSession _smtc;

	private SmtcSnapshot _smtcSnapshot;

	// Opt-in online lyric fallback for SMTC follow. External players usually publish no lyric
	// text; one lookup runs per song key on the thread pool, never on the 200 ms state loop.
	// All four fields are guarded by _lock; _smtcOnlineSerial drops stale background results.
	internal static Func<string, string> SmtcLyricTransport;
	private string _smtcOnlineKey = "";
	private string _smtcOnlineState = "";
	private List<LyricLine> _smtcOnlineRows;

	private string _smtcOnlineProvider = "";

	private string _lyricSource = "";
	private int _smtcOnlineSerial;

	// next moment the loop may build/ask the SMTC reader; a machine whose WinRT contracts are
	// missing fails before SmtcSession can store its own backoff
	private DateTime _nextSmtcTry;

	// pid that owned ncm_helper.lock when we last failed to take it, 0 when unknown
	private int _lockHolder;

	private DateTime _nextLockTry;

	// Startup work skipped while the helper held the lock (queue restore and saved-session
	// account read) runs once when the retry takes the lock over.
	private bool _takeoverStartupDone;

	private DateTime _nextTrace;

	private int _silentTicks;

	private bool _silentWarned;

	private static int _commandSerial;

	private double _qrExpires;

	private double _nextScan;

	// One counter for every auth flow: QR request/scan, SMS, cookie login and the saved-account
	// refresh. Bumped by each new request (BeginQrLogin/CancelLogin/SendSms/CookieLogin and QR
	// expiry); a callback that captured an older value may not publish a session or account after
	// a newer request started. Keeping two counters let a stale cookie/SMS callback win over a
	// freshly shown QR.
	private long _authGeneration;

	private string _key = "";

	private string _matrix = "";

	private string _qrResult = "";

	private string _notice = "";

	private string _account = "";

	private string _accountUid = "";

	private string _restoredQueueUid = "";

	private string _queueSignature = "";

	static readonly string QueueFile = Path.Combine(Util.Root, "ncm_queue.json");
	const int RecentLimit = 150;

	private string _state = "idle";

	private string _currentList = "";

	private string _currentListId = "";

	/// <summary>Upstream 1.5.3 tags each playback command with a ticket when the state advertises
	/// play_ticket_protocol=1. Echo the last acknowledged ticket so the mod knows its request was
	/// received instead of waiting on a command file that has already been consumed.</summary>
	private string _playTicket;

	private string _playAck;

	/// <summary>The (pid, handshaked) pair the current _playAck belongs to. A new game session
	/// must not advertise the previous one's ticket, so a change clears the acknowledgement.</summary>
	private string _playAckSession = "";

	private int _index = -1;

	private int _trackFirst = 1;

	/// <summary>Bumped on every queue edit so the game can tell whether its row still refers to
	/// the song it was drawn for.</summary>
	private int _queueRevision;

	/// <summary>The row the listener asked to hear next, honoured once by the next advance.</summary>
	private int? _priorityNext;

	private int _seekSerial;

	private bool _seeking;

	/// <summary>One lyric sentence on repeat: where it starts and ends, whether the song was
	/// paused when the listener asked for it, and when the audition gives up by itself.</summary>
	private bool _audition;

	private double _auditionStart;

	private double _auditionEnd;

	private bool _auditionPaused;

	private DateTime _auditionUntil;

	/// <summary>The row the game centres its lyric window on, or null when it has none open.</summary>
	private int? _lyricWindow;

	private double? _resumePosition;

	private int _resumeAttempts;

	/// <summary>The line that stands in for a lyric while a track the service will not serve is
	/// being announced, and the moment it has been on screen long enough to read.</summary>
	private string _blocked;

	private DateTime _blockedUntil;

	/// <summary>The queue index the announcement belongs to. The outgoing stream reports
	/// "playing" for a moment after a skip starts, so the pending advance cannot be judged by
	/// the published state: it is due while this index is still the one selected.</summary>
	private int _blockedIndex = -1;

	// Playback epoch that announced the skip. AdvanceBlocked moves on only while that intent is
	// still current: a newer play landing before the advance runs must not be skipped by it.
	private int _blockedEpoch;

	/// <summary>Unplayable tracks in a row: a queue where nothing plays must stop, not cycle.</summary>
	private int _blockedCount;

	private const int AnnounceMs = 2200;

	/// <summary>Lyric calibration in milliseconds per source (local/netease/smtc), read from
	/// the shared file the game's own settings write; positive shows each line earlier.</summary>
	private readonly Dictionary<string, double> _lyricOffsets = new Dictionary<string, double>(StringComparer.Ordinal);

	private DateTime _lyricOffsetAt;

	static readonly string[] LyricOffsetSources = new[] { "local", "netease", "smtc" };

	/// <summary>The calibration line that applies to the plugin's own playback: local list uses
	/// local=, everything else (online NetEase) uses netease=. SMTC follow is handled by the mod.</summary>
	static string ActiveLyricOffsetSource(string listId)
	{
		return string.Equals(listId, "local", StringComparison.Ordinal) ? "local" : "netease";
	}

	double ActiveLyricOffsetLocked()
	{
		string key = ActiveLyricOffsetSource(_currentListId);
		return _lyricOffsets.TryGetValue(key, out double value) ? value : 0.0;
	}

	/// <summary>The last thing that happened to a broken stream, as event:attempts:position —
	/// the game's diagnostics page shows it, and the export writes the same line.</summary>
	private string _recovery = "";

	/// <summary>Plugin-side events mirrored into ncm_helper_diagnostics.txt for the game's
	/// diagnostics page. Bounded to the last ~64 lines and 32 KiB, the same cap the game reads;
	/// without this the page shows "未读取到助手日志" whenever the helper is not running.</summary>
	const int DiagnosticLineLimit = 64;
	const int DiagnosticByteLimit = 32 * 1024;
	readonly List<string> _diagnosticLog = new List<string>();
	string _lastLobbyDiagnostic = "";
	string _lastHandshakeDiagnostic = "";

	/// <summary>Song ids that yielded no playable stream this run: skip them instead of retrying
	/// the same VIP or unlicensed track on every pass through the queue.</summary>
	private readonly HashSet<string> _unavailable = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>Quality chosen for the current playback attempt; a zero-position failure retries
	/// once at standard without changing the listener's saved quality.</summary>
	private string _playbackQuality;

	private string _playbackError = "";

	private readonly List<Playlist> _lists = new List<Playlist>();

	// browsing a playlist shows its tracks here without replacing what is playing
	private readonly List<Track> _previewTracks = new List<Track>();

	private string _previewId = "";

	private string _previewName = "";

	private readonly List<Playlist> _recommended = new List<Playlist>();

	private readonly List<Track> _queueTracks = new List<Track>();

	// 本地音乐：索引与选择只存在于 Engine，UiState 只收快照；无游戏/无握手也能扫描与播放。
	private readonly List<string> _localFolders = new List<string>();
	// Directory.Exists can block for seconds on a sleeping drive or an unreachable share. The
	// browser body is built while Publish holds _lock, which the UI thread's Snapshot()/LocalCmd
	// wait on, so the local_root probe is cached for five seconds and refreshed outside _lock.
	private readonly Dictionary<string, bool> _localRootExists = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
	private string _localRootExistsKey = "";
	private DateTime _localRootExistsAt;
	private readonly List<LocalTrack> _localTracks = new List<LocalTrack>();
	private readonly Dictionary<string, LocalFavorite> _localFavorites = new Dictionary<string, LocalFavorite>(StringComparer.Ordinal);
	private bool _localFavoritesReady = true;
	private readonly object _localGate = new object();
	private string _localFolder = "";
	private string _localQuery = "";
	private string _localMode = "tracks";
	private string _localGroup = "";
	private string _localNotice = "";
	private int _localFirst = 1;
	// Snapshot used to allocate one LocalTrackView per row on every publish (5000 objects,
	// 5-10x/s). The view list is keyed by the page, the filters and a revision bumped by every
	// library mutation, and the same List instance is handed out until that key changes; no
	// published list is ever mutated in place, so a reader can keep it.
	private List<LocalTrackView> _localRowsCache = new List<LocalTrackView>();
	private string _localRowsKey;
	private int _localRowsRevision;
	// The game's F7 local page pages the 10-row browser snapshot; the PC workbench still
	// scrolls the whole index. They cannot share one cursor.
	private int _localUiFirst;
	private bool _localBusy;
	private bool _localReady;
	private bool _localIndexing;
	private bool _localPlaying;
	private bool _localRescan;
	// bumped by every action that publishes a newer local library than the saved index
	// (scan, folder pick, folder removal); a startup LoadLocalIndex that sees it move must
	// not commit, or the saved index would resurrect rows the user just replaced
	private int _localGeneration;
	// Raw cover bytes of local rows, keyed by track id + art_stamp. The index no longer stores
	// them; they are read from the file on demand and kept here so a 3000-track library does not
	// hold 300-700 MB of art. Bounded, and dropped when a scan replaces the library generation.
	private const int LocalCoverCacheLimit = 8;
	private readonly Dictionary<string, byte[]> _localCoverCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
	private readonly LinkedList<string> _localCoverOrder = new LinkedList<string>();
	private readonly HashSet<string> _localCoverLoading = new HashSet<string>(StringComparer.Ordinal);
	private readonly List<RecentEntry> _recent = new List<RecentEntry>();
	private readonly List<string> _recentMissing = new List<string>();
	private string _resumeTitle = "";
	private double _resumePos;
	private Dictionary<string, object> _historyCheckpoint;
	private DateTime _historyAt = DateTime.MinValue;

	// 1.3.7 UI 协议：单独推送 ncm_browser.txt，游戏只有在 ui_rev 一致时才读取。
	string BrowserFile => ModPath("ncm_browser.txt");
	string _uiSession = Guid.NewGuid().ToString("N").Substring(0, 16);
	int _uiRevision;
	string _browserSignature = "";
	string _browserBodySignature = "";
	string _browserWrittenRev;
	DateTime _browserAt = DateTime.MinValue;
	string _playbackFault = "";
	string _queueQuery = "";
	int _queueMatchFirst = 1;
	int _queueMatchCount;
	bool _uiOpen;
	string _audioDeviceKey = "";
	string _audioOutput = "";
	bool _audioFallback;
	string _audioTest = "idle";
	string _audioTestDirection = "";
	readonly SpatialProcessor _spatial = new SpatialProcessor();
	bool _spatialEnabled;
	string _spatialState = "off";
	ManiaCatalog _mania;

	// personal FM is a station, not a fixed playlist: /api/v1/radio/get returns one track at a
	// time and the queue has to be refilled as it runs out. This guards against double fetches.
	private volatile bool _fmRefilling;
	private bool _fmKugou;

	// radio/get answers 405 when a client hammers it. One fetch per interval, no exceptions.
	private DateTime _fmLastFetch = DateTime.MinValue;

	const double FmFetchIntervalSeconds = 12.0;

	private DateTime _nextQueueSave;

	private readonly List<Track> _searchResults = new List<Track>();

	private readonly List<Track> _podcastTracks = new List<Track>();

	/// <summary>The program endpoint answers 405 after a short burst. Space requests and retry once.</summary>
	private const int PodcastRequestGapMs = 1000;
	private const int PodcastRetryDelayMs = 1500;
	private int _lastPodcastRequestAt;

	private readonly List<RadioChannel> _radios = new List<RadioChannel>();

	private readonly List<LyricLine> _lyricsRows = new List<LyricLine>();

	private int _searchSerial;

	private string _searchKeyword = "";

	// "netease" or "kugou": which online source the SEARCH page queries.
	private string _searchSource = "netease";

	private KugouClient _kugou;

	// Kugou QR login state (separate from the NetEase login window state).
	private string _kgKey = "";
	private string _kgMatrix = "";
	private string _kgQrResult = "";
	private string _kgQrNotice = "";
	private double _kgQrExpires;
	private double _kgNextScan;
	private long _kgGeneration;
	private string _kgLoginNotice = "";
	private string _kgSmsPhone = "";
	private string _kgSmsCode = "";
	private readonly List<KugouAccountChoice> _kgAccounts = new List<KugouAccountChoice>();
	private string _kgRiskEventId = "";
	private string _kgRiskStage = "";
	private string _kgRiskNotice = "";
	private int _kgRiskType;
	private string _kgRiskTxAppId = "";
	private Action _kgRiskRetry;
	private Func<bool> _kgRiskStillCurrent;
	private int _kgRiskSerial;
	private long _kgAuthGeneration;

	private string _searchState = "";

	private string _searchMore = "";

	private int _searchOffset;

	private string _radioState = "";

	private string _radioKeyword = "";

	/// <summary>Where the next radio page starts, and whether there is one. A search and the
	/// directory page differently, so the serial keeps a late answer out of the other's list.</summary>
	private string _radioMore = "";

	private int _radioOffset;

	private int _radioSerial;

	private string _podcastState = "";

	/// <summary>Same two fields for the episode list of one channel.</summary>
	private string _podcastMore = "";

	private int _podcastOffset;

	private string _podcastChannel = "";

	/// <summary>One program request at a time: repeated channel clicks coalesce into the newest
	/// target instead of stacking plain+weapi calls until the endpoint starts answering with a
	/// non-JSON error page. A stale answer is dropped by the serial.</summary>
	private int _podcastSerial;
	private int _podcastIssuedSerial;
	private string _podcastRequested = "";
	private bool _podcastRequesting;

	private string _podcastFilter = "";

	private int _podcastFilterSerial;

	private string _podcastSortKey = "time";

	private bool _podcastSortDesc = false;

	private string _recommendState = "";

	private string _recommendMore = "";

	private int _recommendOffset;

	private int _recommendSerial;

	private bool _accountLoading;

	private string _quality = "standard";

	private string _order = "order";

	private bool _automix = true;

	private bool _lyricsEnabled = true;

	// 1.5.4 lets the listener choose whether closing the game stops playback. Default ON
	// matches the helper's "退出游戏时停止播放 · 开"; the pick file preserves F7/UI choices.
	private bool _stopOnGameExit = true;

	private int _gamePidSeen;

	// Plugin-owned online-lyric opt-in, restored from its own pick file on every start.
	// Only SetOnlineLyricMatch writes the file; a load or programmatic sync never does.
	private bool _onlineLyricMatch;

	private List<Track> _shufflePlan;
	private int _shufflePlanSignature = 0;

	/// <summary>The actual shuffle order, shared by playback and the upcoming list, so the
	/// console shows the rows in the order they will play. Rebuilt when the queue actually
	/// changed (its revision) or when there is no plan; an empty plan is a finished round and
	/// is read as-is, so a 300 ms snapshot never re-randomises what the listener is watching.</summary>
	List<Track> EnsureShufflePlanLocked()
	{
		// The signature covers membership and the revision: re-fetching a playlist keeps the
		// same ids but hands us new Track instances, and matching the old plan by reference
		// then mapped to nothing (empty preview, plan never consumed).
		int signature = 17;
		foreach (Track track in _queueTracks)
		{
			signature = unchecked(signature * 31 + (track == null || track.Id == null ? 0 : track.Id.GetHashCode()));
		}
		signature = unchecked(signature * 31 + _queueTracks.Count);
		signature = unchecked(signature * 31 + _queueRevision);
		if (_shufflePlan != null && signature == _shufflePlanSignature)
		{
			return _shufflePlan;
		}
		Track current = _index >= 0 && _index < _queueTracks.Count ? _queueTracks[_index] : null;
		string currentId = (current == null) ? null : current.Id;
		Random random = new Random();
		_shufflePlan = _queueTracks.Where(t => t != null && !(currentId != null && t.Id == currentId))
			.OrderBy(x => random.Next()).ToList();
		_shufflePlanSignature = signature;
		return _shufflePlan;
	}

	/// <summary>The shuffle plan and history name rows of the list they were recorded for:
	/// replacing or clearing the queue for another list must drop both, or Previous() pops an
	/// index that belongs to the old queue (wrong track, or out of range -> finished). The caller
	/// holds _lock; _order is left alone.</summary>
	void ResetShuffleLocked()
	{
		_shufflePlan = null;
		_shuffleHistory.Clear();
	}

	/// <summary>An insert at <paramref name="at"/> moves every row from there on down one, so the
	/// queue indices kept in _shuffleHistory have to move with them or Previous() pops the row
	/// that used to be there and replays the wrong track. The caller holds _lock.</summary>
	void ShiftShuffleHistoryLocked(int at)
	{
		for (int i = 0; i < _shuffleHistory.Count; i++)
		{
			if (_shuffleHistory[i] >= at)
			{
				_shuffleHistory[i]++;
			}
		}
	}

	void NoteTrackStartedLocked(int index)
	{
		if (_order == "shuffle" && _shufflePlan != null
			&& index >= 0 && index < _queueTracks.Count)
		{
			string id = _queueTracks[index] == null ? null : _queueTracks[index].Id;
			if (id != null)
			{
				// match by id: the plan may hold instances from an earlier queue load
				_shufflePlan.RemoveAll(t => t != null && t.Id == id);
			}
		}
	}

	/// <summary>Stable identity of a queue row for 1.5.7's island swap animation: the game
	/// compares it across frames and expects the previous island_next_id to equal the new
	/// island_track_id when that track starts playing.</summary>
	static string IslandTrackId(string listId, int index, Track track)
	{
		return (listId ?? "") + "|" + (index + 1).ToString(CultureInfo.InvariantCulture) + "|"
			+ ((track == null || track.Id == null) ? "" : track.Id);
	}

	/// <summary>The row that plays next without consuming the shuffle plan. repeat and FM have
	/// no preview (FM is a stream); loop wraps to row 0 at the tail; play-next wins when set.
	/// Caller holds _lock.</summary>
	int NextIslandIndexLocked()
	{
		if (_index < 0 || _index >= _queueTracks.Count || _queueTracks.Count == 0)
		{
			return -1;
		}
		if (_order == "repeat" || _currentListId == "fm")
		{
			return -1;
		}
		if (_priorityNext.HasValue && _priorityNext.Value >= 0 && _priorityNext.Value < _queueTracks.Count
			&& _priorityNext.Value != _index)
		{
			return _priorityNext.Value;
		}
		List<int> upcoming = UpcomingLocked();
		if (upcoming.Count > 0)
		{
			return upcoming[0];
		}
		if (_order == "loop" && _queueTracks.Count > 1)
		{
			return 0;
		}
		return -1;
	}

	string IslandTrackIdLocked()
	{
		Track current = _index >= 0 && _index < _queueTracks.Count ? _queueTracks[_index] : null;
		return current == null ? "" : IslandTrackId(_currentListId, _index, current);
	}

	string IslandNextIdLocked()
	{
		int next = NextIslandIndexLocked();
		return next >= 0 && next < _queueTracks.Count
			? IslandTrackId(_currentListId, next, _queueTracks[next]) : "";
	}

	List<int> UpcomingLocked()
	{
		var rows = new List<int>();
		if (_order != "shuffle")
		{
			for (int i = _index + 1; i < _queueTracks.Count; i++)
			{
				rows.Add(i);
			}
			return rows;
		}
		// One pass builds the id -> index map; IndexOf per plan row was O(n²) and missed
		// instances from a previous load of the same playlist.
		var byId = new Dictionary<string, int>(StringComparer.Ordinal);
		for (int i = 0; i < _queueTracks.Count; i++)
		{
			Track track = _queueTracks[i];
			if (track != null && track.Id != null && !byId.ContainsKey(track.Id))
			{
				byId[track.Id] = i;
			}
		}
		var seen = new HashSet<int>();
		foreach (Track track in EnsureShufflePlanLocked())
		{
			int at;
			if (track != null && track.Id != null && byId.TryGetValue(track.Id, out at)
				&& at != _index && seen.Add(at))
			{
				rows.Add(at);
			}
		}
		return rows;
	}

	private readonly List<int> _shuffleHistory = new List<int>();

	private PasswordCredentials _sms;

	private DateTime _nextSms = DateTime.MinValue;

	private string _smsStage = "";

	private string _smsNotice = "";

	private string _cookieNotice = "";
	private string _passwordNotice = "";

	private Task<string> _mixTask;

	private object _mixGame;

	private MixMarker _mixMarker;

	private string _mixAttempt = "";

	private string _lyricsSong = "";

	/// <summary>Upstream 1.5.3 only repaints its F7 lyric hover bubble when preview_rev changes.
	/// Bump the tick whenever a new row set is committed so reloading the same song still earns a
	/// fresh revision. The published revision stays empty until the preview file exists on disk.</summary>
	private int _lyricsRevisionTick;

	private string _lyricPreviewRevision = "";

	/// <summary>Bumped on every lyric load and on Stop/Dispose. LoadLyrics captures a serial and
	/// passes a gate down to NeteaseClient/OnlineLyricFallback so a superseded look-up stops
	/// issuing HTTP calls and its stale rows are never applied.</summary>
	private int _lyricRequestSerial;

	private string _spectrumKey = "";

	private double _spectrumAt;

	private string CoverTextureKey
	{
		get
		{
			lock (_lock)
			{
				return _coverTextureKey;
			}
		}
	}

	private string CoverPreviewKey
	{
		get
		{
			lock (_lock)
			{
				return _coverPreviewKey;
			}
		}
	}

	private string MiniKey
	{
		get
		{
			lock (_lock)
			{
				return _miniKey;
			}
		}
	}

	private string IslandKey
	{
		get
		{
			lock (_lock)
			{
				return _islandCoverKey;
			}
		}
	}

	private string IslandNextKey
	{
		get
		{
			lock (_lock)
			{
				return _islandNextKey;
			}
		}
	}

	public bool IsLockedOut
	{
		get
		{
			lock (_lock)
			{
				return _lockedOut;
			}
		}
	}

	public string CookieNotice
	{
		get
		{
			lock (_lock)
			{
				return _cookieNotice;
			}
		}
	}

	public string PasswordNotice
	{
		get
		{
			lock (_lock)
			{
				return _passwordNotice;
			}
		}
	}

	public void SetVisiblePlaylists(IEnumerable<string> ids)
	{
		lock (_lock)
		{
			_visibleLists.Clear();
			if (ids == null)
			{
				return;
			}
			foreach (string id in ids)
			{
				if (!string.IsNullOrEmpty(id))
				{
					_visibleLists.Add(id);
				}
			}
		}
	}

	private CoverArt GetArt(string url, int size, bool thumbnail)
	{
		if (string.IsNullOrEmpty(url))
		{
			return null;
		}
		string key = url + "|" + size + "|" + (thumbnail ? "t" : "f");
		string ffmpeg = FfmpegPath;
		return GetArtCore(key, delegate
		{
			if (ArtLoadSource != null)
			{
				return (CoverArt)ArtLoadSource(url, size, thumbnail);
			}
			return CoverService.Load(url, ffmpeg, size, thumbnail);
		}, thumbnail ? 2 : 7, thumbnail, true);
	}

	private static bool IsEmptyArt(CoverArt art)
	{
		return art == null || (string.IsNullOrEmpty(art.Tiles) && (art.Texture == null || art.Texture.Length == 0));
	}

	void ScheduleArtRetryLocked(string key)
	{
		if (_artRetryAt.Count > 256 && !_artRetryAt.ContainsKey(key))
		{
			_artRetryAt.Clear();
			_artRetryDelay.Clear();
		}
		double delay = _artRetryDelay.TryGetValue(key, out double previous) ? Math.Min(8.0, previous * 2.0) : 1.0;
		_artRetryDelay[key] = delay;
		_artRetryAt[key] = Now() + delay;
	}

	/// <summary>Content hash of the embedded bytes so a retag/rescan invalidates the cached image
	/// instead of serving the old cover for the same local track id.</summary>
	static string CoverHash(byte[] bytes)
	{
		unchecked
		{
			int hash = 17;
			for (int i = 0; i < bytes.Length; i++)
			{
				hash = hash * 31 + bytes[i];
			}
			return hash.ToString("x8", CultureInfo.InvariantCulture);
		}
	}

	/// <summary>Local covers get their own cache key so they can never collide with a URL, and
	/// reuse the same decode/cache pipeline as a downloaded image. A sidecar's size+mtime is
	/// part of the key (upstream's art_stamp): replacing the file invalidates a cached texture
	/// even when the track id is unchanged. The bytes are passed in because the index no longer
	/// stores them; their hash still tells a retagged embedded cover from the old texture.</summary>
	internal static string LocalArtKey(Track track, byte[] bytes, int size, bool thumbnail)
	{
		return "local|" + track.Id + "|" + track.CoverStamp + "|"
			+ CoverHash(bytes ?? new byte[0]) + "|" + size + "|" + (thumbnail ? "t" : "f");
	}

	private CoverArt GetLocalArt(Track track, int size, bool thumbnail)
	{
		byte[] bytes = LocalCoverBytes(track);
		if (bytes == null || bytes.Length == 0)
		{
			return null;
		}
		return GetArtCore(LocalArtKey(track, bytes, size, thumbnail),
			delegate { return CoverService.LoadBytes(bytes, size, thumbnail); }, thumbnail ? 2 : 7, thumbnail);
	}

	/// <summary>The local index keeps an art_stamp, not art: the bytes come from the file, read by
	/// the same LocalMetadata reader the scan uses (sidecar first, then the embedded picture).
	/// The read runs off the publish thread; null means "still loading, ask again next tick" and
	/// an empty array means "this file has no cover", cached so a coverless library is not
	/// re-read every tick.</summary>
	internal byte[] LocalCoverBytes(Track track)
	{
		if (track == null)
		{
			return null;
		}
		if (track.CoverBytes != null && track.CoverBytes.Length > 0)
		{
			return track.CoverBytes;
		}
		if (string.IsNullOrEmpty(track.LocalPath))
		{
			return null;
		}
		string key = (track.Id ?? "") + "|" + (track.CoverStamp ?? "");
		lock (_lock)
		{
			if (_localCoverCache.TryGetValue(key, out byte[] cached))
			{
				return cached;
			}
			if (!_localCoverLoading.Add(key))
			{
				return null;
			}
		}
		string path = track.LocalPath;
		int generation;
		lock (_localGate)
		{
			generation = _localGeneration;
		}
		Task.Run(delegate
		{
			byte[] bytes;
			try
			{
				bytes = LocalMetadata.Read(path).Cover ?? new byte[0];
			}
			catch
			{
				bytes = new byte[0];
			}
			lock (_lock)
			{
				_localCoverLoading.Remove(key);
				// A scan that landed while this read was in flight has already cleared the cache
				// (and bumped the generation under its gate): its bytes may describe the file
				// before a retag, so they must not be stored again.
				if (generation != _localGeneration)
				{
					return;
				}
				_localCoverCache[key] = bytes;
				_localCoverOrder.Remove(key);
				_localCoverOrder.AddLast(key);
				while (_localCoverOrder.Count > LocalCoverCacheLimit)
				{
					string oldest = _localCoverOrder.First.Value;
					_localCoverOrder.RemoveFirst();
					_localCoverCache.Remove(oldest);
				}
			}
		});
		return null;
	}

	/// <summary>A rescan can retag a file without changing its id or its sidecar stamp, so the
	/// raw bytes cache is dropped whenever a newer library replaces the indexed one.</summary>
	private void ClearLocalCoverCache()
	{
		lock (_lock)
		{
			_localCoverCache.Clear();
			_localCoverOrder.Clear();
		}
	}

	private CoverArt GetArtCore(string key, Func<CoverArt> load, int maxParallel, bool thumbnail, bool retryable = false)
	{
		lock (_lock)
		{
			if (_artCache.TryGet(key, thumbnail, out var value))
			{
				if (retryable)
				{
					_artRetryAt.Remove(key);
					_artRetryDelay.Remove(key);
				}
				return value;
			}
			if (retryable && _artRetryAt.TryGetValue(key, out double retryAt))
			{
				if (Now() < retryAt)
				{
					return CoverArt.Empty;
				}
				_artRetryAt.Remove(key);
			}
			// The task removes itself from _artTasks under _lock before completing, so an entry
			// visible while we hold _lock is always still in flight. Completed results arrive
			// through _artCache or ScheduleArtRetryLocked from the task body itself.
			if (_artTasks.ContainsKey(key))
			{
				return null;
			}
			if (_artRunning >= maxParallel)
			{
				return null;
			}
			_artRunning++;
			_artTasks[key] = Task.Run(delegate
			{
				CoverArt coverArt;
				try
				{
					coverArt = load();
				}
				catch
				{
					coverArt = CoverArt.Empty;
				}
				lock (_lock)
				{
					_artRunning--;
					_artTasks.Remove(key);
					if (retryable && IsEmptyArt(coverArt))
					{
						ScheduleArtRetryLocked(key);
					}
					else
					{
						_artCache.Set(key, coverArt, thumbnail);
						if (retryable)
						{
							_artRetryAt.Remove(key);
							_artRetryDelay.Remove(key);
						}
					}
					return coverArt;
				}
			});
			return null;
		}
	}

	private static string TextureKey(byte[] packet)
	{
		if (packet == null || packet.Length < 64)
		{
			return "";
		}
		return Encoding.ASCII.GetString(packet, 0, 64);
	}

	private void UpdateCovers()
	{
		if (!_artCleanupDone)
		{
			_artCleanupDone = true;
			try
			{
				string[] files = Directory.GetFiles(EffectiveModRoot, "ncm_recommend_*.dat");
				for (int i = 0; i < files.Length; i++)
				{
					File.Delete(files[i]);
				}
			}
			catch
			{
			}
		}
		string coverRoot = EffectiveModRoot;
		if (!string.Equals(_coverRoot, coverRoot, StringComparison.OrdinalIgnoreCase))
		{
			_coverRoot = coverRoot;
			lock (_lock)
			{
				_coverTextureKey = "";
				_coverPreviewKey = "";
				_miniKey = "";
				_roomCoverKey = "";
				_islandCoverKey = "";
				_islandCoverId = "";
				_islandNextKey = "";
				_islandNextId = "";
			}
		}
		Track current;
		string text;
		List<Playlist> list;
		List<Playlist> list2;
		HashSet<string> hashSet;
		lock (_lock)
		{
			current = ((_index >= 0 && _index < _queueTracks.Count) ? _queueTracks[_index] : null);
			text = ((current == null) ? "" : current.CoverUrl);
			list = new List<Playlist>(_recommended);
			list2 = new List<Playlist>(_lists);
			hashSet = new HashSet<string>(_visibleLists);
			// A local file has no cover URL: key the cache reset on the track id instead so
			// moving between two local files cannot leave the previous cover's keys in place.
			string identity = string.IsNullOrEmpty(text)
				? ((current != null && !string.IsNullOrEmpty(current.LocalPath))
					? "local|" + current.Id : "")
				: text;
			if (_coverUrl != (identity ?? ""))
			{
				_coverUrl = identity ?? "";
				_coverPreviewKey = "";
				_coverTextureKey = "";
				_miniKey = "";
				_roomCoverKey = "";
				_islandCoverKey = "";
				_islandCoverId = "";
			}
		}
		CoverArt art = GetLocalArt(current, 160, thumbnail: false);
		if (art == null)
		{
			art = GetArt(text, 160, thumbnail: false);
		}
		bool coverLoading = false;
		if (art == null)
		{
			if (!string.IsNullOrEmpty(text))
			{
				coverLoading = true;
			}
			else if (current != null && !string.IsNullOrEmpty(current.LocalPath))
			{
				byte[] localBytes = LocalCoverBytes(current);
				coverLoading = localBytes == null || localBytes.Length > 0;
			}
		}
		if ((art != null && !string.IsNullOrEmpty(art.Tiles)) || (art != null && art.Texture.Length != 0))
		{
			string text2 = TextureKey(art.Texture);
			string text3 = TextureKey(art.Mini);
			string islandKey = TextureKey(art.Island);
			try
			{
				if (!string.IsNullOrEmpty(text2) && text2 != CoverTextureKey)
				{
					Util.AtomicWrite(ModPath("ncm_cover_texture.dat"), art.Texture);
				}
				if (!string.IsNullOrEmpty(art.Preview) && text2 != CoverPreviewKey)
				{
					string text4 = "key=" + text2 + "\ncover=" + art.Preview + "\ncover_tiles=" + art.Tiles + "\n";
					Util.AtomicWrite(ModPath("ncm_cover_preview.dat"), text4);
				}
				if (!string.IsNullOrEmpty(text3) && text3 != MiniKey)
				{
					Util.AtomicWrite(ModPath("ncm_mini_cover.dat"), art.Mini);
				}
				if (!string.IsNullOrEmpty(islandKey) && islandKey != IslandKey)
				{
					Util.AtomicWrite(ModPath("ncm_island_current.dat"), art.Island);
				}
			}
			catch
			{
			}
			lock (_lock)
			{
				// A follow session that started while this cover was loading has just deleted the
				// files written above and cleared these keys. Stamping them here would describe
				// files that no longer exist: leaving follow trusts the keys, skips the rewrite and
				// leaves the card blank until the next track. Check the flag under the same lock
				// the clear takes.
				if (!_smtcFollow)
				{
					_coverTextureKey = text2;
					_coverPreviewKey = text2;
					_miniKey = text3;
					_islandCoverKey = islandKey;
					// The key describes this track; a command changing the playing row before the
					// next UpdateCovers must not pair the new id with this old packet.
					_islandCoverId = IslandTrackIdLocked();
				}
			}
		}
		// F7 loads ncm_room_cover.dat for the room's track. Use the same thumbnail key the
		// file itself carries, not the full-size cover texture key.
		string roomRole;
		lock (_lock)
		{
			roomRole = _room.Role;
		}
		if (!string.IsNullOrEmpty(roomRole)
			&& (!string.IsNullOrEmpty(text)
				|| (current != null && !string.IsNullOrEmpty(current.LocalPath))))
		{
			CoverArt roomArt = GetLocalArt(current, 160, thumbnail: true);
			if (roomArt == null)
			{
				roomArt = GetArt(text, 160, thumbnail: true);
			}
			if (roomArt != null && roomArt.Texture.Length >= 64)
			{
				string roomKey = TextureKey(roomArt.Texture);
				if (!string.IsNullOrEmpty(roomKey) && roomKey != _roomCoverKey)
				{
					try
					{
						Util.AtomicWrite(ModPath("ncm_room_cover.dat"), roomArt.Texture);
						_roomCoverKey = roomKey;
					}
					catch
					{
					}
				}
			}
		}
		// 1.5.7 island preview: the non-consuming next row's round cover packet.
		int nextIslandIndex;
		Track nextIslandTrack;
		string nextIslandId;
		lock (_lock)
		{
			nextIslandIndex = NextIslandIndexLocked();
			nextIslandTrack = nextIslandIndex >= 0 && nextIslandIndex < _queueTracks.Count
				? _queueTracks[nextIslandIndex] : null;
			nextIslandId = nextIslandTrack == null ? ""
				: IslandTrackId(_currentListId, nextIslandIndex, nextIslandTrack);
			if (_islandNextId != nextIslandId)
			{
				_islandNextId = nextIslandId;
				_islandNextKey = "";
			}
		}
		if (nextIslandTrack != null)
		{
			CoverArt nextIslandArt = GetLocalArt(nextIslandTrack, 160, thumbnail: false);
			if (nextIslandArt == null)
			{
				nextIslandArt = GetArt(nextIslandTrack.CoverUrl ?? "", 160, thumbnail: false);
			}
			string nextIslandKey = (nextIslandArt != null) ? TextureKey(nextIslandArt.Island) : "";
			if (!string.IsNullOrEmpty(nextIslandKey) && nextIslandKey != IslandNextKey)
			{
				try
				{
					Util.AtomicWrite(ModPath("ncm_island_next.dat"), nextIslandArt.Island);
				}
				catch
				{
				}
				lock (_lock)
				{
					if (!_smtcFollow && _islandNextId == nextIslandId)
					{
						_islandNextKey = nextIslandKey;
					}
				}
			}
		}
		foreach (Playlist item in list)
		{
			if (item == null || string.IsNullOrEmpty(item.CoverUrl))
			{
				continue;
			}
			bool flag;
			lock (_lock)
			{
				flag = _recommendKeys.ContainsKey(item.Id);
			}
			if (flag)
			{
				continue;
			}
			CoverArt art2 = GetArt(item.CoverUrl, 160, thumbnail: true);
			if (art2 == null)
			{
				continue;
			}
			string text5 = TextureKey(art2.Texture);
			if (string.IsNullOrEmpty(text5))
			{
				continue;
			}
			try
			{
				string path = ModPath("ncm_recommend_" + text5 + ".dat");
				if (!File.Exists(path))
				{
					Util.AtomicWrite(path, art2.Texture);
				}
				lock (_lock)
				{
					_recommendTiles[item.Id] = art2.Tiles;
					_recommendKeys[item.Id] = text5;
					RememberArtFile(text5, path);
				}
			}
			catch
			{
			}
		}
		foreach (Playlist item2 in list2)
		{
			if (item2 == null || !hashSet.Contains(item2.Id) || string.IsNullOrEmpty(item2.CoverUrl))
			{
				continue;
			}
			bool flag2;
			lock (_lock)
			{
				flag2 = _listKeys.ContainsKey(item2.Id);
			}
			if (flag2)
			{
				continue;
			}
			CoverArt art3 = GetArt(item2.CoverUrl, 160, thumbnail: true);
			if (art3 == null)
			{
				continue;
			}
			string text6 = TextureKey(art3.Texture);
			if (string.IsNullOrEmpty(text6))
			{
				continue;
			}
			try
			{
				string path2 = ModPath("ncm_recommend_" + text6 + ".dat");
				if (!File.Exists(path2))
				{
					Util.AtomicWrite(path2, art3.Texture);
				}
				lock (_lock)
				{
					_listTiles[item2.Id] = art3.Tiles;
					_listKeys[item2.Id] = text6;
					RememberArtFile(text6, path2);
				}
			}
			catch
			{
			}
		}
		lock (_lock)
		{
			_coverLoading = coverLoading;
		}
	}

	private void RememberArtFile(string key, string path)
	{
		_recommendFiles[key] = path;
		while (_recommendFiles.Count > 24)
		{
			string text = null;
			using (Dictionary<string, string>.KeyCollection.Enumerator enumerator = _recommendFiles.Keys.GetEnumerator())
			{
				if (enumerator.MoveNext())
				{
					text = enumerator.Current;
				}
			}
			if (text != null)
			{
				string path2 = _recommendFiles[text];
				_recommendFiles.Remove(text);
				try
				{
					File.Delete(path2);
				}
				catch
				{
				}
				continue;
			}
			break;
		}
	}

	public Engine(string ffmpegPath)
	{
		Root = Util.Root;
		FfmpegPath = ffmpegPath;
		_roomName = RoomDisplayName(_roomNickname);
		_session = new RoomSession(this);
		_mania = new ManiaCatalog(Root);
		_mania.SetChartRoots(ManiaChartRoots());
	}

	private static readonly string OwnerPath = Path.Combine(Util.Root, "ncm_plugin_owner.txt");

	/// <summary>
	/// Take ncm_helper.lock. The official helper opens the same file and locks byte 0, so the
	/// region is what decides who publishes; the pid in ncm_plugin_owner.txt is only a note to
	/// ourselves — writing into the lock file would move the helper's own lock off byte 0.
	/// </summary>
	private bool TryLockOne(string root)
	{
		try
		{
			Directory.CreateDirectory(root);
			FileStream file = new FileStream(Path.Combine(root, "ncm_helper.lock"),
				FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
			try
			{
				file.Lock(0L, 1L);
				_locks.Add(file);
				return true;
			}
			catch
			{
				try { file.Close(); } catch { }
				return false;
			}
		}
		catch
		{
			return false;
		}
	}

	private bool TryLock()
	{
		// Both helper generations may be installed. Holding only one lock would let a running
		// helper publish ncm_state.txt in the other root while this window plays the same song.
		bool legacy = TryLockOne(LockRootOverride ?? Root);
		bool rust = TryLockOne(RustLockRootOverride ?? RustDataRoot);
		if (!legacy || !rust)
		{
			foreach (FileStream file in _locks)
			{
				try { file.Unlock(0L, 1L); } catch { }
				try { file.Close(); } catch { }
			}
			_locks.Clear();
			_lockHolder = ReadOwner();
			return false;
		}
		_lockedOut = false;
		_lockHolder = 0;
		Util.AtomicWrite(OwnerPath, Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + "\n");
		return true;
	}

	private static int ReadOwner()
	{
		string text = Util.ReadText(OwnerPath);
		int pid;
		return (text != null && int.TryParse(text.Trim(), out pid)) ? pid : 0;
	}

	private static string HolderName(int pid)	{
		if (pid <= 0)
		{
			return "";
		}
		try
		{
			using (Process process = Process.GetProcessById(pid))
			{
				return process.ProcessName;
			}
		}
		catch
		{
			return "";
		}
	}

	/// <summary>
	/// This window could not take the lock, so it is not the one playing. When the holder is
	/// the official helper that is by design; when it is a second manager window the window
	/// just looks dead, which is what "same message as last time" actually was.
	/// </summary>
	private string LockedOutNotice()
	{
		if (_lockHolder <= 0)
		{
			return "另一个进程持有播放锁，本窗口暂时不播放";
		}
		string name = HolderName(_lockHolder);
		if (name.IndexOf("python", StringComparison.OrdinalIgnoreCase) >= 0
			|| name.IndexOf("hd2", StringComparison.OrdinalIgnoreCase) >= 0
			|| name.IndexOf("网易云", StringComparison.Ordinal) >= 0)
		{
			return "网易云在线助手已在运行，播放交给它";
		}
		return "另一个管理器窗口（进程 " + _lockHolder.ToString(CultureInfo.InvariantCulture) + "）正在接管，关掉它后本窗口会自动恢复";
	}

	public void Start()
	{
		Directory.CreateDirectory(Root);
		LoadHistory();
		LoadAudioDevice();
		_mania = new ManiaCatalog(Root);
		_mania.SetChartRoots(ManiaChartRoots());
		// one shot was the bug: a helper that was merely shutting down, or a second manager
		// window, left this instance with the lock refusal it could never retry, and it spent
		// the rest of the session doing nothing at all while its notice stayed stale
		if (!TryLock())
		{
			_lockedOut = true;
			_notice = "网易云在线助手已经在运行（另一个进程持有锁）";
			// try again from the state loop; see LoopRun
			_nextLockTry = DateTime.UtcNow.AddSeconds(2.0);
		}
		Util.Log("start version=" + typeof(Engine).Assembly.GetName().Version + " locked_out=" + (_lockedOut ? "yes" : "no") + " holder=" + (_lockHolder > 0 ? _lockHolder.ToString(CultureInfo.InvariantCulture) : "-"));
		Api = new NeteaseClient(new Session(Path.Combine(Root, "ncm_session.json")));
		Player = new StreamPlayer(FfmpegPath, ModPath("ncm_game_alive.txt"));
		Player.Spatial = _spatial;
		ApplyAudioDevice();
		Player.GameWatch.Start();
		// Sample the game pid before Peek: a 1.5.x rust2 handshake marker names the running pid,
		// and waiting for the watch thread to sample it first leaves _rust2 false and strands
		// the pick sync on the legacy root.
		Player.GameWatch.Sample();
		_dataHub = new DataHub(Root, EffectiveRustDataRoot, EffectiveRustModRoot, delegate
		{
			return Player.GameWatch.Pid;
		}, delegate(string key)
		{
			Diagnostic("unlock-import", "result=" + key);
			Post(delegate
			{
				lock (_lock)
				{
					_notice = key;
				}
			});
		});
		// Resolve the active mod root before LoadSettings runs the pick syncs: a 1.5.x
		// handshake marker otherwise leaves ModPath on the legacy root and the synced
		// translation/lyric-offset picks are written where the mod never reads them.
		_dataHub.Peek();
		// The local library and the spatial flag live beside the mod state too: load them
		// after Peek so a 1.5.x root never reads (and later overwrites) the legacy copies.
		LoadLocalFolders();
		LoadLocalFavorites();
		_spatialEnabled = Util.ReadText(ModPath("ncm_spatial.txt"))?.Trim() == "1";
		_spatial.Enabled = _spatialEnabled;
		LoadSettings();
		RestoreQueue();
		_worker = new Thread(WorkerRun)
		{
			IsBackground = true,
			Name = "NetMusic commands"
		};
		_loop = new Thread(LoopRun)
		{
			IsBackground = true,
			Name = "NetMusic state"
		};
		_spectrumLoop = new Thread(SpectrumRun)
		{
			IsBackground = true,
			Name = "NetMusic spectrum"
		};
		_worker.Start();
		_loop.Start();
		_spectrumLoop.Start();
		// the saved index decodes a cover per row and re-reads old rows' tags, and the chart
		// catalog opens every .osz: both are disk work and belong to the worker, so a big
		// library cannot freeze the manager before its first frame
		Post(StartupLoad);
		if (_lockedOut)
		{
			// The helper owns playback and the account: never announce or start an account read.
		}
		else if (Api.Session.LoggedIn)
		{
			long generation;
			lock (_lock)
			{
				generation = _authGeneration;
			}
			_notice = "正在读取已保存的登录状态…";
			Post(delegate
			{
				RefreshAccount(initial: true, generation: generation);
			});
		}
		else
		{
			_notice = "请扫码登录";
		}
		Publish();
	}

	/// <summary>The two disk-heavy loads the open path used to run inline: the saved local
	/// index (every cover decoded, old rows' tags re-read) and the chart catalog (every .osz
	/// opened). Start posts them here so the manager paints first; until this finishes
	/// local_ready stays 0 and the mania rows stay empty, which is what the UI already shows
	/// for an unscanned library.</summary>
	internal void StartupLoad()
	{
		LoadLocalIndex();
		// RestoreQueue ran before this index existed, and the queue file stores ids instead of
		// art: re-attach the covers of a restored local queue now, as the old inline load did.
		List<LocalTrack> local;
		lock (_localGate)
		{
			local = new List<LocalTrack>(_localTracks);
		}
		lock (_lock)
		{
			AttachLocalCovers(_queueTracks, local);
		}
		if (_mania != null)
		{
			_mania.Scan();
		}
		NotebookBump();
		StartKugouDeviceRegister();
	}

	void StartKugouDeviceRegister()
	{
		try
		{
			if (_lockedOut)
			{
				return;
			}
			if (string.IsNullOrEmpty(Kugou.Device.Slot(Kugou.Lite).Dfid))
			{
				Kugou.RegisterDev();
			}
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		_stopped = true;
		Interlocked.Increment(ref _lyricRequestSerial);
		CancelModImport();
		try
		{
			_queue.CompleteAdding();
		}
		catch
		{
		}
		try
		{
			if (_worker != null)
			{
				_worker.Join(1500);
			}
		}
		catch
		{
		}
		try
		{
			if (_loop != null)
			{
				_loop.Join(1500);
			}
		}
		catch
		{
		}
		try
		{
			if (_spectrumLoop != null)
			{
				_spectrumLoop.Join(1500);
			}
		}
		catch
		{
		}
		try
		{
			if (Player != null)
			{
				WriteSetting("ncm_volume.txt", Player.Volume.ToString(CultureInfo.InvariantCulture));
				// closing a session parks the transport: reopening restores the queue but
				// never starts audio by itself
				if (Player.Active && _state == "playing")
				{
					Player.Pause(true);
					lock (_lock)
					{
						_state = "paused";
					}
				}
				SaveQueue();
				Player.GameWatch.Close();
				Player.Close();
			}
		}
		catch
		{
		}
		foreach (FileStream file in _locks)
		{
			try
			{
				file.Unlock(0L, 1L);
			}
			catch
			{
			}
			try
			{
				file.Close();
			}
			catch
			{
			}
		}
		_locks.Clear();
		_session?.Dispose();
		if (_smtc != null)
		{
			_smtc.Dispose();
			_smtc = null;
		}
		// the files are the running helper's when this player never got the lock
		if (!_lockedOut)
		{
			Util.Log("stop");
			try
			{
				File.Delete(OwnerPath);
			}
			catch
			{
			}
			try
			{
				File.Delete(ModPath("ncm_state.txt"));
			}
			catch
			{
			}
			try
			{
				File.Delete(ModPath("ncm_spectrum.txt"));
			}
			catch
			{
			}
		}
	}

	private double Now()
	{
		return _clock.Elapsed.TotalSeconds;
	}

	public void Post(Action action)
	{
		if (_stopped || action == null)
		{
			return;
		}
		int epoch = CurrentPlayEpoch();
		Action wrapped = delegate
		{
			WithScheduledPlayEpoch(epoch, action);
		};
		try
		{
			_queue.Add(wrapped);
		}
		catch
		{
		}
	}

	/// <summary>Queue work that was validated under the epoch its caller captured instead of
	/// whatever epoch is current at enqueue time. A Stop or newer play landing between that
	/// validation and this call must win: the wrapped action carries the old epoch, so its
	/// PlayEpochCurrent checks reject it instead of restarting playback.</summary>
	private void PostAtEpoch(int epoch, Action action)
	{
		if (_stopped || action == null)
		{
			return;
		}
		Action wrapped = delegate
		{
			WithScheduledPlayEpoch(epoch, action);
		};
		try
		{
			_queue.Add(wrapped);
		}
		catch
		{
		}
	}

	/// <summary>Bump the playback epoch for a new play intent on the caller's thread. Inside a
	/// posted action the new epoch also becomes the carried epoch, so work posted from here
	/// belongs to the new intent instead of the older action's.</summary>
	private int BeginPlayIntent()
	{
		int epoch = Interlocked.Increment(ref _playEpoch);
		if (_hasCarriedPlayEpoch)
		{
			_carriedPlayEpoch = epoch;
		}
		return epoch;
	}

	/// <summary>Begin a play intent only when the epoch observed before a slow step is still
	/// current. The compare-exchange makes a Stop or newer play that landed between the
	/// observation and the bump win instead of being overwritten by a stale click.</summary>
	private bool TryBeginPlayIntent(int observedEpoch, out int epoch)
	{
		int next = Interlocked.CompareExchange(ref _playEpoch, observedEpoch + 1, observedEpoch);
		if (next != observedEpoch)
		{
			epoch = 0;
			return false;
		}
		epoch = observedEpoch + 1;
		if (_hasCarriedPlayEpoch)
		{
			_carriedPlayEpoch = epoch;
		}
		return true;
	}

	private int CurrentPlayEpoch()
	{
		return _hasCarriedPlayEpoch ? _carriedPlayEpoch : Volatile.Read(ref _playEpoch);
	}

	private bool PlayEpochCurrent(int epoch)
	{
		return epoch == Volatile.Read(ref _playEpoch);
	}

	/// <summary>Run playback work under the epoch its intent captured. Synchronous callers use
	/// this to keep a Stop between their entry check and the slow network load from being read
	/// as the current intent when they later reach Player.Start.</summary>
	private void WithScheduledPlayEpoch(int epoch, Action action)
	{
		bool previousHas = _hasCarriedPlayEpoch;
		int previousEpoch = _carriedPlayEpoch;
		_hasCarriedPlayEpoch = true;
		_carriedPlayEpoch = epoch;
		try
		{
			action();
		}
		finally
		{
			_hasCarriedPlayEpoch = previousHas;
			_carriedPlayEpoch = previousEpoch;
		}
	}

	/// <summary>Import a release ZIP's unlock header on a dedicated task, never on the command
	/// worker; the handshake and every other command must keep running while it works.</summary>
	public void ImportUnlock(string path)
	{
		Diagnostic("unlock-import", "request=" + Path.GetFileName(path ?? ""));
		if (_dataHub != null)
		{
			_dataHub.ImportUnlock(path);
		}
	}

	public bool IsModImportBusy => _dataHub != null && _dataHub.ImportBusy;

	public void CancelModImport()
	{
		if (_dataHub != null)
		{
			_dataHub.CancelImport();
		}
	}

	/// <summary>The mod helper owns ncm_helper.lock whenever F7 plays. This plugin cannot decode
	/// then, but both sides share ncm_cmd_*.txt: send the same commands the game UI sends so a
	/// click in the manager still drives the helper that is actually playing.</summary>
	void SendCommand(string line)
	{
		if (!_lockedOut || string.IsNullOrWhiteSpace(line))
		{
			return;
		}
		int number = Interlocked.Increment(ref _commandSerial);
		// 1.5.4's helper reads commands from the data root whose fresh ncm_state.txt it owns
		// (%LOCALAPPDATA%\HD2Music); DataHub.ModRoot can still point at the legacy root while
		// the helper has not handshaked, which would drop commands sent during a helper session.
		string root = StateRootWithFreshFile();
		string file = Path.Combine(root, "ncm_cmd_hd2qd_" + number.ToString(CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
		try
		{
			Util.AtomicWrite(file, line + "\n");
		}
		catch
		{
		}
		lock (_lock)
		{
			_notice = "已转交在线助手播放";
		}
	}

	// --- local music -------------------------------------------------------------------

	string LocalFolderFile => ModPath("ncm_local_folders.json");
	string LocalIndexFile => ModPath("ncm_local_index.json");
	string LocalFavoriteFile => ModPath("ncm_local_favorites.json");
	string LocalDefaultFolder => Path.Combine(Root, "本地音乐");
	// The 1.5.7 helper's supported audio formats: the plugin lets Media Foundation / ffmpeg try
	// every one of them (missing decoders fall through to the existing unplayable announcement).
	static readonly string[] LocalFileExtensions = new string[]
	{
		".mp3", ".flac", ".wav", ".ogg", ".opus", ".m4a", ".aac", ".oga", ".aif", ".aiff",
		".aifc", ".caf", ".mp1", ".mp2", ".m4b", ".mp4", ".webm", ".mka", ".ape", ".wv",
		".wma", ".wave", ".adts"
	};
	static readonly HashSet<string> LocalExtensions = new HashSet<string>(LocalFileExtensions, StringComparer.OrdinalIgnoreCase);
	static string LocalFileFilter()
	{
		var builder = new StringBuilder();
		foreach (string extension in LocalFileExtensions)
		{
			if (builder.Length > 0)
			{
				builder.Append(';');
			}
			builder.Append('*').Append(extension);
		}
		return builder.ToString();
	}
	const int LocalMaxTracks = 5000;
	const int LocalMaxFolders = 16;
	// The PC workbench scrolls the full local list instead of paging it; the cap still
	// keeps a pathological index from allocating an unbounded snapshot.
	const int LocalPageSize = LocalMaxTracks;
	// The mod's own reader stops at ten local_row rows and pages ncm_browser.txt ten at a time;
	// the state file ships that same first page instead of the whole visible library.
	const int LocalUiPageSize = 10;
	const long LocalMaxBytes = 1024L * 1024 * 1024;

	public string LocalSelectedRoot
	{
		get { lock (_localGate) { return _localFolder; } }
	}

	static string LocalKey(string path)	{
		string normalized = (path ?? "").Replace('/', '\\').ToLowerInvariant();
		byte[] hash = System.Security.Cryptography.SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(normalized));
		return RoomHex.Lower(hash).Substring(0, 24);
	}

	/// <summary>WPF has no folder dialog; the file dialog with name/path validation off lets the
	/// player choose a directory without pulling System.Windows.Forms into the single DLL.</summary>
	/// <summary>Multi-select audio files: each picked file becomes its own local root entry
	/// (ScanLocal already indexes a file entry through AddFound), kept in the same 16-entry cap
	/// as folders. Returns true when at least one new file was added.</summary>
	public bool PickLocalFiles()
	{
		if (_lockedOut)
		{
			return false;
		}
		var dialog = new Microsoft.Win32.OpenFileDialog
		{
			Title = I18n.Text("选择本地音乐文件"),
			Filter = I18n.Text("音频文件") + "|" + LocalFileFilter() + "|" + I18n.Text("所有文件") + "|*.*",
			Multiselect = true,
			CheckFileExists = true,
			CheckPathExists = true
		};
		if (dialog.ShowDialog() != true || dialog.FileNames == null || dialog.FileNames.Length == 0)
		{
			return false;
		}
		return AddLocalFiles(dialog.FileNames) > 0;
	}

	int AddLocalFiles(IEnumerable<string> files)
	{
		if (files == null)
		{
			return 0;
		}
		int added = 0;
		bool truncated = false;
		lock (_localGate)
		{
			foreach (string file in files)
			{
				if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
				{
					continue;
				}
				if (_localFolders.Any(x => string.Equals(x, file, StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}
				if (_localFolders.Count >= LocalMaxFolders)
				{
					truncated = true;
					break;
				}
				_localFolders.Add(file);
				added++;
			}
			if (truncated)
			{
				_localNotice = I18n.Text("本地曲库最多添加 16 个文件夹或文件");
			}
		}
		if (added > 0)
		{
			SaveLocalFolders();
		}
		return added;
	}

	public bool PickLocalDirectory()
	{
		if (_lockedOut)
		{
			return false;
		}
		var dialog = new Microsoft.Win32.OpenFileDialog
		{
			Title = I18n.Text("选择本地音乐文件夹"),
			FileName = I18n.Text("选择文件夹"),
			ValidateNames = false,
			CheckFileExists = false,
			CheckPathExists = true,
			Multiselect = false
		};
		if (dialog.ShowDialog() != true || string.IsNullOrEmpty(dialog.FileName))
		{
			return false;
		}
		string folder = Path.GetDirectoryName(dialog.FileName);
		if (string.IsNullOrEmpty(folder))
		{
			folder = dialog.FileName;
		}
		if (!Directory.Exists(folder))
		{
			return false;
		}
		AddLocalFolder(folder);
		return true;
	}

	void AddLocalFolder(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || (!Directory.Exists(path) && !File.Exists(path)))
		{
			return;
		}
		lock (_localGate)
		{
			if (_localFolders.Any(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)) || _localFolders.Count >= LocalMaxFolders)
			{
				return;
			}
			_localFolders.Add(path);
		}
		SaveLocalFolders();
		// Folder changes only edit the folder list; the explicit 扫描 command rescans.
	}

	/// <summary>The plugin's own default comes first, then the 1.5.0 helper's default music
	/// library. De-duplicated case-insensitively so one folder cannot be added twice.</summary>
	private IEnumerable<string> LocalDefaultFolders()
	{
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		string pluginDefault = LocalDefaultFolder;
		if (seen.Add(pluginDefault))
		{
			yield return pluginDefault;
		}
		string upstreamRoot = UpstreamDataRoot;
		string upstreamMusic = Path.Combine(upstreamRoot, "Music");
		if (seen.Add(upstreamMusic))
		{
			yield return upstreamMusic;
		}
	}

	/// <summary>Chart roots the F7 catalog scans: the plugin's writable folder first, then the
	/// upstream helper's Data\mania_beatmaps when it exists (the same Data root LocalDefaultFolders
	/// uses for Music). The run-frame RootPath is deliberately not one of these — it follows the
	/// active mod root, and downloads must stay in the plugin's own directory.</summary>
	internal IEnumerable<string> ManiaChartRoots()
	{
		string own = Path.Combine(Root, "mania_beatmaps");
		yield return own;
		string upstream = Path.Combine(UpstreamDataRoot, "mania_beatmaps");
		if (!string.Equals(upstream, own, StringComparison.OrdinalIgnoreCase) && Directory.Exists(upstream))
		{
			yield return upstream;
		}
	}

	void LoadLocalFolders()
	{
		lock (_localGate)
		{
			_localFolders.Clear();
		}
		try
		{
			Dictionary<string, object> saved = Util.Obj(Util.Parse(Util.ReadText(LocalFolderFile)));
			if (saved != null && saved.TryGetValue("folders", out object rows) && rows is IEnumerable<object> list)
			{
				foreach (object row in list)
				{
					if (row is string path && (Directory.Exists(path) || File.Exists(path)))
					{
						AddLocalFolderSilent(path);
					}
				}
			}
			else
			{
				string legacy = Util.ReadText(Path.Combine(Util.Root, "ncm_local_folder.txt"));
				if (!string.IsNullOrWhiteSpace(legacy) && Directory.Exists(legacy.Trim()))
				{
					AddLocalFolderSilent(legacy.Trim());
				}
			}
		}
		catch
		{
		}
		// The plugin's own default is a legacy fallback: it only fills an empty list, so a
		// saved user choice is never widened. The upstream helper's Data\Music is different -
		// it is the official library location (spec 6.1) and must be a candidate whenever it
		// exists, even beside a saved folder. AddLocalFolderSilent keeps both out of
		// ncm_local_folders.json, so neither is persisted as a user choice.
		foreach (string folder in LocalDefaultFolders())
		{
			if (!Directory.Exists(folder))
			{
				continue;
			}
			if (string.Equals(folder, LocalDefaultFolder, StringComparison.OrdinalIgnoreCase)
				&& _localFolders.Count != 0)
			{
				continue;
			}
			AddLocalFolderSilent(folder);
		}
	}

	void AddLocalFolderSilent(string path)
	{
		if (!_localFolders.Any(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)) && _localFolders.Count < LocalMaxFolders)
		{
			_localFolders.Add(path);
		}
	}

	void SaveLocalFolders()
	{
		try
		{
			string[] folders;
			lock (_localGate)
			{
				folders = _localFolders.ToArray();
			}
			var body = new Dictionary<string, object> { { "version", 1 }, { "folders", folders } };
			Util.AtomicWrite(LocalFolderFile, Util.Serialize(body));
		}
		catch
		{
		}
	}

	static void AddFound(string path, List<LocalTrack> found)
	{
		if (!LocalExtensions.Contains(Path.GetExtension(path)))
		{
			return;
		}
		var info = new FileInfo(path);
		if (!info.Exists || info.Length <= 0 || info.Length > LocalMaxBytes)
		{
			return;
		}
		if (found.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		string title = Path.GetFileNameWithoutExtension(path);
		string artist = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
		ReadLocalTags(path, ref title, ref artist);   // ID3v1 fallback when there is no ID3v2 tag
		LocalMetadata meta = LocalMetadata.Read(path);
		if (!string.IsNullOrEmpty(meta.Title)) title = meta.Title;
		if (!string.IsNullOrEmpty(meta.Artist)) artist = meta.Artist;
		string album = string.IsNullOrEmpty(meta.Album)
			? (Path.GetFileName(Path.GetDirectoryName(path)) ?? "") : meta.Album;
		found.Add(new LocalTrack
		{
			Id = LocalKey(path), Path = path, Title = RoomHex.Text(title, 96),
			Artist = RoomHex.Text(artist, 64), Album = RoomHex.Text(album, 64),
			Duration = meta.Duration, CoverStamp = meta.CoverStamp ?? ""
		});
	}

	/// <summary>Every file under a folder, walked with an explicit stack: one protected
	/// directory or junction that cannot be listed is dropped instead of aborting the scan,
	/// which Directory.EnumerateFiles(AllDirectories) does on the first such folder and left
	/// the user with 扫描失败 and an empty library. The enumerators are parameters so Verify
	/// can inject a tree that throws.</summary>
	internal static IEnumerable<string> WalkLocalFiles(string folder, Func<string, string[]> files, Func<string, string[]> folders)
	{
		var stack = new Stack<string>();
		stack.Push(folder);
		while (stack.Count > 0)
		{
			string current = stack.Pop();
			string[] found;
			try
			{
				found = files(current);
			}
			catch (UnauthorizedAccessException)
			{
				continue;
			}
			catch (IOException)
			{
				continue;
			}
			foreach (string path in found)
			{
				yield return path;
			}
			string[] children;
			try
			{
				children = folders(current);
			}
			catch (UnauthorizedAccessException)
			{
				continue;
			}
			catch (IOException)
			{
				continue;
			}
			// reversed, so the stack pops the directories in the order they were listed
			for (int i = children.Length - 1; i >= 0; i--)
			{
				stack.Push(children[i]);
			}
		}
	}

	static IEnumerable<string> WalkLocalFiles(string folder)
	{
		return WalkLocalFiles(folder, path => Directory.GetFiles(path), path => Directory.GetDirectories(path));
	}

	void ScanLocal()
	{
		if (_lockedOut)
		{
			return;
		}
		lock (_localGate)
		{
			if (_localBusy)
			{
				return;
			}
			_localBusy = true;
			_localIndexing = true;
			_localNotice = I18n.Text("正在扫描本地音乐…");
		}
		ThreadPool.QueueUserWorkItem(delegate
		{
			var found = new List<LocalTrack>();
			try
			{
				string[] folders;
				lock (_localGate)
				{
					folders = _localFolders.ToArray();
				}
				foreach (string folder in folders)
				{
					if (File.Exists(folder))
					{
						AddFound(folder, found);
						continue;
					}
					foreach (string path in WalkLocalFiles(folder))
					{
						AddFound(path, found);
						if (found.Count >= LocalMaxTracks)
						{
							break;
						}
					}
					if (found.Count >= LocalMaxTracks)
					{
						break;
					}
				}
				lock (_localGate)
				{
					_localGeneration++;
					_localRowsRevision++;
					_localTracks.Clear();
					_localTracks.AddRange(found.OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase));
					_localReady = true;
					_localIndexing = false;
					_localNotice = I18n.Text("本地音乐索引就绪");
				}
				// The new library may hold retagged files whose id and stamp did not change.
				ClearLocalCoverCache();
				SaveLocalIndex();
			}
			catch (Exception error)
			{
				lock (_localGate)
				{
					_localIndexing = false;
					_localNotice = "本地音乐扫描失败：" + error.Message;
				}
			}
			finally
			{
				bool rescan;
				lock (_localGate)
				{
					_localBusy = false;
					rescan = _localRescan;
					_localRescan = false;
				}
				if (rescan)
				{
					ScanLocal();
				}
			}
		});
	}

	static void ReadLocalTags(string path, ref string title, ref string artist)
	{
		try
		{
			using (FileStream stream = File.OpenRead(path))
			{
				if (stream.Length < 128)
				{
					return;
				}
				stream.Seek(-128, SeekOrigin.End);
				byte[] tag = new byte[128];
				stream.Read(tag, 0, tag.Length);
				if (Encoding.ASCII.GetString(tag, 0, 3) != "TAG")
				{
					return;
				}
				string t = Encoding.Default.GetString(tag, 3, 30).Trim('\0', ' ');
				string a = Encoding.Default.GetString(tag, 33, 30).Trim('\0', ' ');
				if (!string.IsNullOrEmpty(t)) title = t;
				if (!string.IsNullOrEmpty(a)) artist = a;
			}
		}
		catch
		{
		}
	}

	void SaveLocalIndex()
	{
		try
		{
			LocalTrack[] rows;
			lock (_localGate)
			{
				rows = _localTracks.ToArray();
			}
			// Version 3 keeps the row metadata and art_stamp but no cover bytes: inline base64
			// art made this file hundreds of megabytes at library size and its parse could throw
			// OutOfMemoryException at the 5000-track cap, which the catch swallowed into an empty
			// local page. The bytes are read from the file when the art is shown.
			var body = new Dictionary<string, object>
			{
				{ "version", 3 },
				{ "tracks", rows.Select(x => new Dictionary<string, object>
				{
					{ "id", x.Id }, { "path", x.Path }, { "title", x.Title },
					{ "artist", x.Artist }, { "album", x.Album }, { "duration", x.Duration },
					{ "art_stamp", x.CoverStamp ?? "" }
				}).ToArray() }
			};
			Util.AtomicWrite(LocalIndexFile, Util.Serialize(body));
		}
		catch
		{
		}
	}

	void LoadLocalIndex()
	{
		bool upgraded = false;
		bool parsed = false;
		int generation;
		lock (_localGate)
		{
			generation = _localGeneration;
		}
		var loaded = new List<LocalTrack>();
		try
		{
			Dictionary<string, object> saved = Util.Parse<Dictionary<string, object>>(Util.ReadText(LocalIndexFile));
			// JavaScriptSerializer.Deserialize<T> yields ArrayList for nested arrays while
			// DeserializeObject yields object[]; accept both so a saved index really loads.
			if (saved == null || !saved.TryGetValue("tracks", out object rows) || !(rows is System.Collections.IEnumerable list))
			{
				return;
			}
			parsed = true;
			foreach (object row in list)
			{
				if (!(row is Dictionary<string, object> item))
				{
					continue;
				}
				string path = Util.Str(item, "path");
				if (string.IsNullOrEmpty(path) || !File.Exists(path))
				{
					continue;
				}
				// A version 2 row may still carry the inline "cover" field; it is ignored rather
				// than decoded, so an old index loads without holding its art in memory again.
				LocalTrack track = new LocalTrack
				{
					Id = Util.Str(item, "id"), Path = path, Title = Util.Str(item, "title"),
					Artist = Util.Str(item, "artist"), Album = Util.Str(item, "album"),
					Duration = Util.Double(item, "duration"),
					CoverStamp = Util.Str(item, "art_stamp") ?? ""
				};
				// Old rows carry a filename title, a zero duration and no stamp. Re-parse them
				// on load so users see tags without having to click 扫描, then persist the upgrade.
				if (track.Duration <= 0)
				{
					LocalMetadata meta = LocalMetadata.Read(path);
					if (!string.IsNullOrEmpty(meta.Title)) track.Title = RoomHex.Text(meta.Title, 96);
					if (!string.IsNullOrEmpty(meta.Artist)) track.Artist = RoomHex.Text(meta.Artist, 64);
					if (!string.IsNullOrEmpty(meta.Album)) track.Album = RoomHex.Text(meta.Album, 64);
					if (meta.Duration > 0) track.Duration = meta.Duration;
					if (string.IsNullOrEmpty(track.CoverStamp) && !string.IsNullOrEmpty(meta.CoverStamp))
						track.CoverStamp = meta.CoverStamp;
					upgraded = true;
				}
				loaded.Add(track);
			}
		}
		catch
		{
		}
		bool committed = false;
		lock (_localGate)
		{
			// The rows are decoded outside the gate: Snapshot locks it, so holding it across a
			// big library would freeze the window that has just opened. A scan, folder change
			// or removal that lands meanwhile is newer than this file and must win.
			if (parsed && generation == _localGeneration)
			{
				_localTracks.Clear();
				_localTracks.AddRange(loaded);
				_localRowsRevision++;
				_localReady = loaded.Count > 0;
				committed = true;
			}
		}
		if (!_lockedOut && committed && upgraded)
		{
			SaveLocalIndex();
		}
	}

	/// <summary>Upstream 1.3.9: a missing file is an empty favorites set, a malformed one is
	/// unusable (local_favorites_ready=0) and must not be silently overwritten.</summary>
	void LoadLocalFavorites()
	{
		var loaded = new Dictionary<string, LocalFavorite>(StringComparer.Ordinal);
		bool ready = true;
		try
		{
			string text = Util.ReadText(LocalFavoriteFile);
			if (!string.IsNullOrWhiteSpace(text))
			{
				Dictionary<string, object> saved = Util.Parse<Dictionary<string, object>>(text);
				object version;
				object rows;
				if (saved == null || !saved.TryGetValue("version", out version)
					|| Convert.ToInt32(version, CultureInfo.InvariantCulture) != 1
					|| !saved.TryGetValue("tracks", out rows) || !(rows is Dictionary<string, object> trackRows))
				{
					ready = false;
				}
				else
				{
					foreach (var pair in trackRows)
					{
						Dictionary<string, object> meta = Util.Obj(pair.Value);
						string title = Util.Str(meta, "title", "") ?? "";
						string artist = Util.Str(meta, "artist", "") ?? "";
						if (!RoomHex.Hex(pair.Key, 24, 24) || title.Length > 160 || artist.Length > 160)
						{
							ready = false;
							break;
						}
						loaded[pair.Key] = new LocalFavorite { Title = title, Artist = artist };
					}
				}
			}
		}
		catch
		{
			ready = false;
		}
		lock (_localGate)
		{
			_localFavorites.Clear();
			_localRowsRevision++;
			foreach (var pair in loaded)
			{
				_localFavorites.Add(pair.Key, pair.Value);
			}
			_localFavoritesReady = ready;
		}
	}

	void SaveLocalFavorites()
	{
		try
		{
			Dictionary<string, object> tracks;
			lock (_localGate)
			{
				tracks = _localFavorites.ToDictionary(x => x.Key,
					x => (object)new Dictionary<string, object> { { "title", x.Value.Title }, { "artist", x.Value.Artist } },
					StringComparer.Ordinal);
			}
			Util.AtomicWrite(LocalFavoriteFile, Util.Serialize(new Dictionary<string, object>
			{
				{ "version", 1 }, { "tracks", tracks }
			}));
		}
		catch
		{
		}
	}

	void SetLocalFavorite(string id, bool saved)
	{
		if (!RoomHex.Hex(id, 24, 24))
		{
			return;
		}
		lock (_localGate)
		{
			if (!_localFavoritesReady)
			{
				_localNotice = "无法读取本地收藏文件";
				return;
			}
			if (saved == _localFavorites.ContainsKey(id))
			{
				return;
			}
			if (saved)
			{
				LocalTrack track = _localTracks.FirstOrDefault(x => x.Id == id);
				if (track == null)
				{
					_localNotice = "歌曲已不在曲库中";
					return;
				}
				if (_localFavorites.Count >= LocalMaxTracks)
				{
					_localNotice = "本地收藏已满";
					return;
				}
				_localFavorites[id] = new LocalFavorite
				{
					Title = RoomHex.Text(track.Title, 160), Artist = RoomHex.Text(track.Artist, 160)
				};
				_localRowsRevision++;
			}
			else
			{
				_localFavorites.Remove(id);
				_localRowsRevision++;
			}
			_localNotice = saved ? "已收藏" : "已取消收藏";
		}
		SaveLocalFavorites();
	}

	/// <summary>1.3.9 favorites browse: rows come from the retained favorites file in its own
	/// order. An indexed track keeps its local path; one whose file left the index falls back to
	/// the saved title/artist with no path, exactly like upstream's track_by_key.get(key, meta).
	/// Only the F7 browse rows use this; the plugin's own UI still lists indexed tracks only.</summary>
	List<LocalTrack> FavoriteBrowseRows(string query)
	{
		LocalTrack[] all;
		KeyValuePair<string, LocalFavorite>[] favorites;
		lock (_localGate)
		{
			all = _localTracks.ToArray();
			favorites = _localFavorites.ToArray();
		}
		var indexed = new Dictionary<string, LocalTrack>(StringComparer.Ordinal);
		foreach (LocalTrack track in all)
		{
			indexed[track.Id] = track;
		}
		bool Matches(string title, string artist, string album)
		{
			return string.IsNullOrEmpty(query)
				|| (title ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
				|| (artist ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
				|| (album ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
		}
		var result = new List<LocalTrack>();
		foreach (KeyValuePair<string, LocalFavorite> pair in favorites)
		{
			if (indexed.TryGetValue(pair.Key, out LocalTrack track))
			{
				if (Matches(track.Title, track.Artist, track.Album))
				{
					result.Add(track);
				}
				continue;
			}
			if (Matches(pair.Value.Title, pair.Value.Artist, ""))
			{
				result.Add(new LocalTrack { Id = pair.Key, Title = pair.Value.Title, Artist = pair.Value.Artist, Path = "" });
			}
		}
		return result;
	}

	/// <summary>Flags for the rows the F7 page is rendering. Upstream flags only favorites on the
	/// current page and derives the bit from a missing local path; it never synthesizes rows for
	/// favorites that merely fell outside the page.</summary>
	void AppendLocalFavoriteRows(List<string> rows, IEnumerable<LocalTrack> shown)
	{
		KeyValuePair<string, LocalFavorite>[] favorites;
		bool ready;
		lock (_localGate)
		{
			favorites = _localFavorites.ToArray();
			ready = _localFavoritesReady;
		}
		rows.Add("local_favorites=1");
		rows.Add("local_favorites_ready=" + (ready ? 1 : 0).ToString(CultureInfo.InvariantCulture));
		var favoriteIds = new HashSet<string>(favorites.Select(x => x.Key), StringComparer.Ordinal);
		foreach (LocalTrack track in shown)
		{
			if (!favoriteIds.Contains(track.Id))
			{
				continue;
			}
			int unavailable = string.IsNullOrEmpty(track.Path) ? 1 : 0;
			rows.Add("local_favorite_row=" + track.Id + "\t" + unavailable.ToString(CultureInfo.InvariantCulture));
		}
	}

	/// <summary>The visible local rows in the shape the UI reads. Rebuilt only when the page, the
	/// filters or the library revision changed, so an idle publish reuses the same list instead
	/// of allocating thousands of view objects. Snapshot hands that instance out; nothing here
	/// mutates a list once it has been published.</summary>
	List<LocalTrackView> LocalRowsView()
	{
		string key;
		lock (_localGate)
		{
			key = _localRowsRevision.ToString(CultureInfo.InvariantCulture)
				+ "|" + _localFirst.ToString(CultureInfo.InvariantCulture)
				+ "|" + _localTracks.Count.ToString(CultureInfo.InvariantCulture)
				+ "|" + _localFolder + "|" + _localQuery + "|" + _localMode + "|" + _localGroup;
		}
		if (_localRowsKey != null && string.Equals(_localRowsKey, key, StringComparison.Ordinal))
		{
			return _localRowsCache;
		}
		List<LocalTrackView> rows = LocalVisible().Select(x => new LocalTrackView
		{
			Id = x.Id, Path = x.Path, Title = x.Title, Artist = x.Artist,
			Album = x.Album, Duration = x.Duration
		}).ToList();
		_localRowsCache = rows;
		_localRowsKey = key;
		return rows;
	}

	List<LocalTrack> LocalVisible()
	{
		LocalTrack[] all;
		string folder, query, mode, group;
		int first;
		lock (_localGate)
		{
			all = _localTracks.ToArray();
			folder = _localFolder; query = _localQuery; mode = _localMode; group = _localGroup; first = _localFirst;
		}
		IEnumerable<LocalTrack> rows = all;
		if (!string.IsNullOrEmpty(folder))
		{
			rows = rows.Where(x => string.Equals(LocalKey(Path.GetDirectoryName(x.Path)), folder, StringComparison.OrdinalIgnoreCase)
				|| x.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
		}
		if (!string.IsNullOrEmpty(query))
		{
			rows = rows.Where(x => (x.Title ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
				|| (x.Artist ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
				|| (x.Album ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
		}
		if (mode == "favorites")
		{
			string[] favoriteIds;
			lock (_localGate)
			{
				favoriteIds = _localFavorites.Keys.ToArray();
			}
			var ids = new HashSet<string>(favoriteIds, StringComparer.Ordinal);
			rows = rows.Where(x => ids.Contains(x.Id));
		}
		if (!string.IsNullOrEmpty(group) && (mode == "artist" || mode == "album"))
		{
			rows = rows.Where(x => string.Equals(mode == "artist" ? x.Artist : x.Album, group, StringComparison.OrdinalIgnoreCase));
		}
		return rows.Skip(Math.Max(0, first - 1) * LocalPageSize).Take(LocalPageSize).ToList();
	}

	void LocalPlay(string id)
	{
		LocalTrack track;
		lock (_localGate)
		{
			track = _localTracks.FirstOrDefault(x => x.Id == id);
		}
		if (track == null)
		{
			Notice("本地歌曲不存在");
			return;
		}
		LocalTrack[] all;
		lock (_localGate)
		{
			all = _localTracks.OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToArray();
		}
		// This entry point posts StartPlayAt directly instead of going through Play/StartPlay:
		// cut an in-flight opt-in lyric chain on the caller's thread so it cannot delay the click.
		Interlocked.Increment(ref _lyricRequestSerial);
		int epoch = BeginPlayIntent();
		int index;
		lock (_lock)
		{
			_queueTracks.Clear();
			foreach (LocalTrack item in all)
			{
				_queueTracks.Add(new Track
				{
					Id = item.Id, Title = item.Title, Artist = item.Artist, Album = item.Album,
					Duration = item.Duration, LocalPath = item.Path,
					CoverStamp = item.CoverStamp ?? ""
				});
			}
			index = Math.Max(0, all.ToList().FindIndex(x => x.Id == id));
			_index = index;
			_currentListId = "local";
			_currentList = I18n.Text("本地音乐");
			_priorityNext = null;
			ResetShuffleLocked();
			_queueRevision++;
			_localPlaying = true;
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			StartPlayAt(index, 0.0);
		});
	}

	/// <summary>The one queue-filter predicate, shared by the engine's count/publish paths and the
	/// workbench view so visible rows and the reported match count can never disagree.</summary>
	internal static bool QueueMatch(Track track, string query)
	{
		return (track.Title ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
			|| (track.Artist ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
			|| (track.Album ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
	}

	string LocalPathFromArg(string arg)
	{
		if (string.IsNullOrEmpty(arg))
		{
			return "";
		}
		lock (_localGate)
		{
			string byKey = _localFolders.FirstOrDefault(x => string.Equals(LocalKey(x), arg, StringComparison.OrdinalIgnoreCase));
			if (byKey != null)
			{
				return byKey;
			}
		}
		try
		{
			return arg.Length % 2 == 0 ? Encoding.UTF8.GetString(Hex(arg)) : arg;
		}
		catch
		{
			return arg;
		}
	}

	void LocalCommand(string value)
	{
		if (_lockedOut)
		{
			return;
		}
		int at = value.IndexOf(' ');
		string action = (at < 0 ? value : value.Substring(0, at)).ToLowerInvariant();
		string arg = at < 0 ? "" : value.Substring(at + 1);
		switch (action)
		{
		case "scan":
			lock (_lock)
			{
				ScanLocal();
			}
			break;
		case "load":
			LoadLocalFolders();
			LoadLocalIndex();
			LoadLocalFavorites();
			break;
		case "choose":
			{
				var app = System.Windows.Application.Current;
				if (app == null)
				{
					break;
				}
				app.Dispatcher.Invoke(new Action(delegate { PickLocalDirectory(); }));
			}
			break;
		case "page":
			{
				if (int.TryParse(arg, out int page) && page >= 1)
				{
					lock (_lock)
					{
						lock (_localGate)
						{
							_localUiFirst = Math.Max(0, (page - 1) * LocalUiPageSize);
						}
						NotebookBump();
					}
				}
			}
			break;
		case "next":
		case "prev":
			lock (_lock)
			{
				lock (_localGate)
				{
					_localUiFirst = Math.Max(0, _localUiFirst + (action == "next" ? LocalUiPageSize : -LocalUiPageSize));
				}
				NotebookBump();
			}
			break;
		case "locate":
			{
				string id = "";
				lock (_lock)
				{
					if (_index >= 0 && _index < _queueTracks.Count)
					{
						id = _queueTracks[_index].Id;
					}
				}
				if (id.Length > 0)
				{
					LocalTrack[] all;
					lock (_localGate)
					{
						all = _localTracks.OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToArray();
					}
					int found = all.ToList().FindIndex(x => x.Id == id);
					if (found >= 0)
					{
						lock (_lock)
						{
							lock (_localGate)
							{
								_localQuery = ""; _localGroup = "";
								_localUiFirst = found / LocalUiPageSize * LocalUiPageSize;
							}
							NotebookBump();
						}
					}
				}
			}
			break;
		case "enqueue_next":
			{
				string[] fields = arg.Split(' ');
				if (fields.Length == 2 && int.TryParse(fields[0], out int revision) && revision == _queueRevision)
				{
					LocalTrack track;
					lock (_localGate)
					{
						track = _localTracks.FirstOrDefault(x => x.Id == fields[1]);
					}
					if (track != null && string.Equals(_currentListId, "local", StringComparison.Ordinal)
						&& (_state == "playing" || _state == "paused"))
					{
						PlayNextTrack(new Track
						{
							Id = track.Id, Title = track.Title, Artist = track.Artist, Album = track.Album,
							Duration = track.Duration, LocalPath = track.Path,
							CoverStamp = track.CoverStamp ?? ""
						});
					}
				}
			}
			break;
		case "folder":
			{
				string path = LocalPathFromArg(arg);
				lock (_lock)
				{
					lock (_localGate)
					{
						_localFolder = path;
						_localFirst = 1;
						_localUiFirst = 0;
					}
				}
			}
			break;
		case "remove_folder":
			{
				string path = LocalPathFromArg(arg);
				lock (_lock)
				{
					lock (_localGate)
					{
						_localGeneration++;
						_localFolders.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
						if (string.Equals(_localFolder, path, StringComparison.OrdinalIgnoreCase))
						{
							_localFolder = "";
						}
						_localFirst = 1;
						_localUiFirst = 0;
						// Prune this folder's rows instead of clearing the index; a removed folder's
						// tracks must not reappear after restart, but other folders stay indexed.
						string prefix = (path ?? "").Replace('/', '\\').TrimEnd('\\');
						if (prefix.Length > 0)
						{
							_localTracks.RemoveAll(x =>
							{
								string candidate = (x.Path ?? "").Replace('/', '\\');
								return string.Equals(candidate, prefix, StringComparison.OrdinalIgnoreCase)
									|| candidate.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase);
							});
							_localRowsRevision++;
						}
						_localReady = _localTracks.Count > 0;
					}
				}
				ClearLocalCoverCache();
				SaveLocalFolders();
				SaveLocalIndex();
			}
			break;
		case "browse":
			lock (_lock)
			{
				lock (_localGate)
				{
					_localMode = arg == "favorites" ? "favorites"
						: arg == "artist" || arg == "album" ? arg : "tracks";
					_localGroup = "";
					_localFirst = 1;
					_localUiFirst = 0;
				}
			}
			break;
		case "group":
			lock (_lock)
			{
				lock (_localGate)
				{
					_localGroup = arg;
					_localFirst = 1;
					_localUiFirst = 0;
				}
			}
			break;
		case "search":
			try
			{
				string query = arg.Length % 2 == 0 ? Encoding.UTF8.GetString(Hex(arg)) : arg;
				lock (_lock)
				{
					lock (_localGate)
					{
						_localQuery = query;
						_localFirst = 1;
						_localUiFirst = 0;
					}
				}
			}
			catch
			{
			}
			break;
		case "paste":
			try
			{
				string text = ClipboardText != null ? ClipboardText() :
					(System.Windows.Application.Current == null ? "" :
					System.Windows.Application.Current.Dispatcher.Invoke(() => Clipboard.GetText()));
				if (!string.IsNullOrWhiteSpace(text))
				{
					lock (_lock)
					{
						lock (_localGate)
						{
							_localQuery = text.Trim();
							_localFirst = 1;
							_localUiFirst = 0;
						}
					}
				}
			}
			catch
			{
			}
			break;
		case "paste_folder":
			try
			{
				string text = ClipboardText != null ? ClipboardText() :
					(System.Windows.Application.Current == null ? "" :
					System.Windows.Application.Current.Dispatcher.Invoke(() => Clipboard.GetText()));
				if (!string.IsNullOrWhiteSpace(text))
				{
					AddLocalFolder(text.Trim());
				}
			}
			catch
			{
			}
			break;
		case "open":
			try
			{
				string folder = string.IsNullOrEmpty(arg) ? (string.IsNullOrEmpty(_localFolder) ? LocalDefaultFolder : _localFolder) : LocalPathFromArg(arg);
				if (File.Exists(folder))
				{
					folder = Path.GetDirectoryName(folder) ?? LocalDefaultFolder;
				}
				Directory.CreateDirectory(folder);
				Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
			}
			catch
			{
			}
			break;
		case "play":
			if (RoomHex.Hex(arg, 24, 24))
			{
				LocalPlay(arg);
			}
			break;
		case "favorite":
			lock (_lock)
			{
				SetLocalFavorite(arg, true);
			}
			break;
		case "unfavorite":
			lock (_lock)
			{
				SetLocalFavorite(arg, false);
			}
			break;
		}
	}

	// --- playback history ------------------------------------------------------------------

	string HistoryFile => Path.Combine(Root, "ncm_playback_history.json");

	void LoadHistory()
	{
		try
		{
			Dictionary<string, object> body = Util.Obj(Util.Parse(Util.ReadText(HistoryFile)));
			if (body == null)
			{
				return;
			}
			_historyCheckpoint = Util.Obj(body.TryGetValue("checkpoint", out object checkpoint) ? checkpoint : null);
			_resumeTitle = _historyCheckpoint == null ? "" : Util.Str(_historyCheckpoint, "name");
			_resumePos = _historyCheckpoint == null ? 0.0 : Util.Double(_historyCheckpoint, "position");
			var loaded = new List<RecentEntry>();
			if (body.TryGetValue("recent", out object rows) && rows is IEnumerable<object> list)
			{
				foreach (object row in list)
				{
					Dictionary<string, object> item = Util.Obj(row);
					if (item == null)
					{
						continue;
					}
					loaded.Add(new RecentEntry
					{
						Id = Util.Str(item, "id"), Title = Util.Str(item, "title"),
						Artist = Util.Str(item, "artist"), Path = Util.Str(item, "path"),
						Source = Util.Str(item, "source") ?? "",
						CoverUrl = Util.Str(item, "cover") ?? "",
						Album = Util.Str(item, "album") ?? "",
						Duration = Util.Double(item, "duration", 0.0)
					});
				}
			}
			while (loaded.Count > RecentLimit)
			{
				loaded.RemoveAt(loaded.Count - 1);
			}
			lock (_lock)
			{
				_recent.Clear();
				_recent.AddRange(loaded);
			}
		}
		catch
		{
		}
	}

	void WriteHistory(bool force = false)
	{
		if (_lockedOut || (!force && DateTime.UtcNow - _historyAt < TimeSpan.FromSeconds(5.0)))
		{
			return;
		}
		_historyAt = DateTime.UtcNow;
		try
		{
			Dictionary<string, object> checkpoint;
			object[] recent;
			lock (_lock)
			{
				checkpoint = new Dictionary<string, object>
				{
					{ "list_id", _currentListId }, { "name", _currentList }, { "index", _index },
					{ "position", Player == null ? 0.0 : Math.Max(0.0, Player.Status.Pos) },
					{ "tracks", _queueTracks.Select(t => new Dictionary<string, object>
					{
						{ "id", t.Id }, { "title", t.Title }, { "artist", t.Artist },
						{ "album", t.Album }, { "duration", t.Duration }, { "path", t.LocalPath },
						{ "cover", t.CoverUrl }, { "source", t.Source }
					}).ToArray() }
				};
				recent = _recent.Take(RecentLimit).Select(x => new Dictionary<string, object>
				{
					{ "id", x.Id }, { "title", x.Title }, { "artist", x.Artist }, { "path", x.Path },
					{ "source", x.Source }, { "cover", x.CoverUrl }, { "album", x.Album }, { "duration", x.Duration }
				}).ToArray();
			}
			_historyCheckpoint = checkpoint;
			_resumeTitle = Util.Str(checkpoint, "name");
			_resumePos = Util.Double(checkpoint, "position");
			var body = new Dictionary<string, object>
			{
				{ "version", 1 }, { "checkpoint", checkpoint }, { "recent", recent }
			};
			Util.AtomicWrite(HistoryFile, Util.Serialize(body));
		}
		catch
		{
		}
	}

	void RecordHistory(Track track, bool recordStat = true)
	{
		if (track == null || string.IsNullOrEmpty(track.Id))
		{
			return;
		}
		// the publish and history snapshots copy this list; an unguarded insert here could make
		// them enumerate a list that changed underneath
		lock (_lock)
		{
			RecentEntry existing = _recent.FirstOrDefault(x => x.Id == track.Id);
			if (existing != null)
			{
				_recent.Remove(existing);
			}
			_recent.Insert(0, new RecentEntry
			{
				Id = track.Id, Title = track.Title, Artist = track.Artist, Path = track.LocalPath,
				Source = track.Source ?? "",
				CoverUrl = track.CoverUrl ?? "",
				Album = track.Album ?? "",
				Duration = track.Duration
			});
			while (_recent.Count > RecentLimit)
			{
				_recent.RemoveAt(_recent.Count - 1);
			}
		}
		// 1.5.3's recent-play panel reads its counts from ncm_state.txt; a play is recorded once,
		// here, at the same point as the recent row so the two lists cannot disagree. A resume
		// retry (keepResumeAttempts) replays the same track several times but is still one play.
		if (recordStat)
		{
			MusicStats.Record(track.Id, track.Title, DateTime.Now);
		}
		WriteHistory();
	}

	/// <summary>A recent row is either a local track (24 hex characters), a Kugou hash (32 hex
	/// characters) or a NetEase numeric id. The old 24-hex-only guard silently ignored every
	/// online row in the recent list.</summary>
	internal static bool PlayableHistoryId(string id)
	{
		return RoomHex.Hex(id, 24, 24, null) || RoomHex.Hex(id, 32, 32, null) || RoomHex.Hex(id, 1, 18, "[1-9][0-9]{0,17}");
	}

	static Track TrackFromCheckpoint(Dictionary<string, object> item)
	{
		string path = Util.Str(item, "path");
		return new Track
		{
			Id = Util.Str(item, "id"), Title = Util.Str(item, "title"),
			Artist = Util.Str(item, "artist"), Album = Util.Str(item, "album"),
			Duration = Util.Double(item, "duration"), LocalPath = path,
			CoverUrl = Util.Str(item, "cover") ?? "",
			Source = Util.Str(item, "source") ?? ""
		};
	}

	void HistoryCommand(string text)
	{
		if (_lockedOut)
		{
			return;
		}
		int at = text.IndexOf(' ');
		string action = (at < 0 ? text : text.Substring(0, at)).ToLowerInvariant();
		string arg = at < 0 ? "" : text.Substring(at + 1);
		if (action == "check")
		{
			LoadHistory();
			RecentEntry[] rows;
			lock (_lock)
			{
				rows = _recent.ToArray();
			}
			var missing = new List<string>();
			foreach (RecentEntry item in rows)
			{
				if (!string.IsNullOrEmpty(item.Path) && !File.Exists(item.Path))
				{
					missing.Add(item.Id);
				}
			}
			lock (_lock)
			{
				_recentMissing.Clear();
				_recentMissing.AddRange(missing);
			}
			Notice(missing.Count == 0 ? I18n.Text("最近播放检查完成") : I18n.Text("部分本地歌曲已移动或删除"));
			return;
		}
		if (action == "continue")
		{
			// A Stop or newer play during LoadHistory or the slow cover lookup must cancel this click.
			int observedEpoch = CurrentPlayEpoch();
			LoadHistory();
			if (_historyCheckpoint == null || !_historyCheckpoint.TryGetValue("tracks", out object rows) || !(rows is IEnumerable<object> list))
			{
				Notice(I18n.Text("没有可继续的播放记录"));
				return;
			}
			var tracks = new List<Track>();
			foreach (object row in list)
			{
				Dictionary<string, object> item = Util.Obj(row);
				if (item == null)
				{
					continue;
				}
				Track track = TrackFromCheckpoint(item);
				if (!string.IsNullOrEmpty(track.LocalPath) && !File.Exists(track.LocalPath))
				{
					continue;
				}
				tracks.Add(track);
			}
			// Older history files carry no cover. One lookup fills the art the checkpoint could
			// not provide, so a resumed online queue does not lose its covers.
			if (tracks.Any(t => string.IsNullOrEmpty(t.CoverUrl) && string.IsNullOrEmpty(t.LocalPath)))
			{
				try
				{
					string[] ids = tracks.Where(t => string.IsNullOrEmpty(t.CoverUrl)
						&& string.IsNullOrEmpty(t.LocalPath) && !IsKugouTrack(t) && PlayableHistoryId(t.Id))
						.Select(t => t.Id).Distinct().ToArray();
					if (ids.Length > 0)
					{
						Dictionary<string, Track> names = Api.TrackNames(ids);
						foreach (Track track in tracks)
						{
							if (!string.IsNullOrEmpty(track.CoverUrl)
								|| !names.TryGetValue(track.Id ?? "", out Track full))
							{
								continue;
							}
							track.CoverUrl = full.CoverUrl ?? "";
							if (string.IsNullOrEmpty(track.Album)) track.Album = full.Album;
							if (track.Duration <= 0.0) track.Duration = full.Duration;
						}
					}
				}
				catch
				{
				}
				try
				{
					string[] kgIds = tracks.Where(t => IsKugouTrack(t) && string.IsNullOrEmpty(t.LocalPath)
						&& (string.IsNullOrEmpty(t.CoverUrl) || string.IsNullOrEmpty(t.Album) || t.Duration <= 0.0)
						&& PlayableHistoryId(t.Id))
						.Select(t => t.Id).Distinct().ToArray();
					if (kgIds.Length > 0)
					{
						Dictionary<string, Track> names = KugouTrackNames(kgIds);
						foreach (Track track in tracks)
						{
							if (!IsKugouTrack(track) || !names.TryGetValue(track.Id ?? "", out Track full))
							{
								continue;
							}
							if (string.IsNullOrEmpty(track.CoverUrl)) track.CoverUrl = full.CoverUrl ?? "";
							if (string.IsNullOrEmpty(track.Album)) track.Album = full.Album;
							if (track.Duration <= 0.0) track.Duration = full.Duration;
						}
					}
				}
				catch
				{
				}
			}
			if (tracks.Count == 0)
			{
				Notice(I18n.Text("没有可继续的播放记录"));
				return;
			}
			if (!TryBeginPlayIntent(observedEpoch, out int epoch))
			{
				return;
			}
			Interlocked.Increment(ref _lyricRequestSerial);
			int index = Math.Max(0, Math.Min(tracks.Count - 1, _historyCheckpoint.ContainsKey("index") ? (int)Util.Long(_historyCheckpoint, "index", 0) : 0));
			lock (_lock)
			{
				_queueTracks.Clear();
				_queueTracks.AddRange(tracks);
				_currentListId = Util.Str(_historyCheckpoint, "list_id");
				_currentList = Util.Str(_historyCheckpoint, "name");
				_priorityNext = null;
				ResetShuffleLocked();
				_queueRevision++;
			}
			WithScheduledPlayEpoch(epoch, delegate
			{
				StartPlayAt(index, Math.Max(0.0, _resumePos));
			});
			return;
		}
		if (action == "remove" && PlayableHistoryId(arg))
		{
			bool removed;
			lock (_lock)
			{
				removed = _recent.RemoveAll(x => string.Equals(x.Id, arg, StringComparison.Ordinal)) > 0;
			}
			if (removed)
			{
				WriteHistory(force: true);
			}
			return;
		}
		if (action == "play" && PlayableHistoryId(arg))
		{
			LoadHistory();
			PlayFromHistory(_recent.FirstOrDefault(x => x.Id == arg));
		}
	}

	/// <summary>A recent row follows the queue's rule: jump to the existing row when the
	/// track is already queued, otherwise append it to the end. The queue is never rebuilt,
	/// so the rest of the playlist survives the click.</summary>
	void PlayFromHistory(RecentEntry item)
	{
		if (item == null)
		{
			Notice(I18n.Text("最近播放里没有这首歌"));
			return;
		}
		// A Stop or newer play during the slow track lookup must cancel this click.
		int observedEpoch = CurrentPlayEpoch();
		int index;
		lock (_lock)
		{
			index = QueueIndexOf(_queueTracks, item.Id);
		}
		if (index >= 0)
		{
			if (!TryBeginPlayIntent(observedEpoch, out int queuedEpoch))
			{
				return;
			}
			Interlocked.Increment(ref _lyricRequestSerial);
			lock (_lock)
			{
				_localPlaying = !string.IsNullOrEmpty(item.Path);
			}
			WithScheduledPlayEpoch(queuedEpoch, delegate
			{
				StartPlayAt(index, 0.0);
			});
			return;
		}
		bool local = !string.IsNullOrEmpty(item.Path);
		Track track = null;
		if (local)
		{
			if (!File.Exists(item.Path))
			{
				Notice(I18n.Text("本地歌曲不存在"));
				return;
			}
			LocalTrack row;
			lock (_localGate)
			{
				row = _localTracks.FirstOrDefault(x => x.Id == item.Id);
			}
			track = row == null
				? new Track { Id = item.Id, Title = item.Title, Artist = item.Artist, LocalPath = item.Path }
				: new Track
				{
					Id = row.Id, Title = row.Title, Artist = row.Artist, Album = row.Album,
					Duration = row.Duration, LocalPath = row.Path, CoverStamp = row.CoverStamp ?? ""
				};
		}
		else if (string.Equals(item.Source, "kugou", StringComparison.Ordinal))
		{
			track = new Track
			{
				Id = item.Id, Title = item.Title, Artist = item.Artist,
				Album = item.Album, Duration = item.Duration, CoverUrl = item.CoverUrl,
				Source = "kugou"
			};
			if (string.IsNullOrEmpty(track.CoverUrl) || string.IsNullOrEmpty(track.Album) || track.Duration <= 0.0)
			{
				try
				{
					Dictionary<string, Track> full = KugouTrackNames(new[] { item.Id });
					if (full != null && full.TryGetValue(item.Id, out Track found) && found != null)
					{
						if (string.IsNullOrEmpty(track.CoverUrl)) track.CoverUrl = found.CoverUrl ?? "";
						if (string.IsNullOrEmpty(track.Album)) track.Album = found.Album ?? "";
						if (track.Duration <= 0.0) track.Duration = found.Duration;
					}
				}
				catch
				{
				}
			}
		}
		else
		{
			try
			{
				track = Api.TrackNames(new[] { item.Id }).Values.FirstOrDefault();
			}
			catch
			{
				track = null;
			}
			if (track == null)
			{
				Notice(I18n.Text("最近播放里没有这首歌"));
				return;
			}
		}
		if (!TryBeginPlayIntent(observedEpoch, out int epoch))
		{
			return;
		}
		Interlocked.Increment(ref _lyricRequestSerial);
		lock (_lock)
		{
			bool hadQueue = _queueTracks.Count > 0;
			_queueTracks.Add(track);
			index = _queueTracks.Count - 1;
			_queueRevision++;
			_localPlaying = local;
			if (!hadQueue)
			{
				_currentListId = "recent";
				_currentList = I18n.Text("最近播放");
			}
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			StartPlayAt(index, 0.0);
		});
	}

	internal static int QueueIndexOf(List<Track> queue, string id)
	{
		if (queue == null || string.IsNullOrEmpty(id))
		{
			return -1;
		}
		for (int i = 0; i < queue.Count; i++)
		{
			if (queue[i] != null && string.Equals(queue[i].Id, id, StringComparison.Ordinal))
			{
				return i;
			}
		}
		return -1;
	}

	// --- 1.3.7 UI protocol ----------------------------------------------------------------

	string UiRev => _uiSession + "-" + _uiRevision.ToString(CultureInfo.InvariantCulture);

	void UiCommand(string text)
	{
		if (_lockedOut)
		{
			return;
		}
		int at = text.IndexOf(' ');
		string action = (at < 0 ? text : text.Substring(0, at)).ToLowerInvariant();
		string arg = at < 0 ? "" : text.Substring(at + 1);
		if (action == "view")
		{
			// The state loop snapshots the rows and reads ui_rev under _lock: a write and its
			// bump must share that critical section or a frame pairs new rows with the old rev.
			lock (_lock)
			{
				_uiOpen = arg == "1";
				NotebookBump();
			}
		}
		else if (action == "retry")
		{
			RetryFault();
		}
		else if (action == "filter" || action == "filter_page" || action == "locate")
		{
			// arg is "<list_id> <hex>" for filter and "<list_id> <n>" for page.
			string[] parts = arg.Split(new[] { ' ' }, 2);
			string tail = parts.Length > 1 ? parts[1] : "";
			if (action == "filter")
			{
				string query;
				try
				{
					query = Encoding.UTF8.GetString(Hex(tail));
				}
				catch
				{
					return;
				}
				lock (_lock)
				{
					_queueQuery = query;
					_queueMatchFirst = 1;
					// The UI reads the snapshot on its next tick, so refresh the count here instead
					// of waiting for the throttled browser publish to recompute it.
					_queueMatchCount = query.Length == 0 ? 0 : _queueTracks.Count(t => QueueMatch(t, query));
					NotebookBump();
				}
			}
			else if (action == "filter_page" && int.TryParse(tail, out int first))
			{
				lock (_lock)
				{
					_queueMatchFirst = Math.Max(1, first);
					NotebookBump();
				}
			}
			else if (action == "locate")
			{
				lock (_lock)
				{
					_trackFirst = Math.Max(1, _index + 1);
					NotebookBump();
				}
			}
			else
			{
				lock (_lock)
				{
					NotebookBump();
				}
			}
		}
	}

	void NotebookBump()
	{
		_uiRevision++;
		_browserSignature = "";
	}

	void RetryFault()
	{
		int attempts;
		lock (_lock)
		{
			attempts = _resumeAttempts;
		}
		if (attempts >= 3)
		{
			_playbackFault = "";
			NotebookBump();
			return;
		}
		int epoch = BeginPlayIntent();
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				lock (_lock)
				{
					_resumeAttempts++;
				}
				StartPlayAt(Math.Max(0, _index), 0.0, keepResumeAttempts: true);
				_playbackFault = "";
				NotebookBump();
			});
		});
	}

	/// <summary>Probe each local folder's existence outside _lock: Directory.Exists can block for
	/// seconds on a sleeping external drive or an unreachable share, and the browser body is built
	/// while Publish holds _lock, which Snapshot()/LocalCmd on the UI thread wait on. The result is
	/// reused for five seconds (like DeviceRows) and a changed folder list refreshes at once.</summary>
	void RefreshLocalRootExists()
	{
		string[] folders;
		string cachedKey;
		DateTime cachedAt;
		lock (_localGate)
		{
			folders = _localFolders.ToArray();
			cachedKey = _localRootExistsKey;
			cachedAt = _localRootExistsAt;
		}
		string key = string.Join("\n", folders);
		if (key == cachedKey && DateTime.UtcNow < cachedAt)
		{
			return;
		}
		var exists = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
		foreach (string path in folders)
		{
			bool found;
			try
			{
				found = Directory.Exists(path);
			}
			catch
			{
				found = false;
			}
			exists[path] = found;
		}
		lock (_localGate)
		{
			_localRootExists.Clear();
			foreach (KeyValuePair<string, bool> pair in exists)
			{
				_localRootExists[pair.Key] = pair.Value;
			}
			_localRootExistsKey = key;
			_localRootExistsAt = DateTime.UtcNow.AddSeconds(5.0);
		}
	}

	void AppendLocalBrowseRows(List<string> rows)
	{
		LocalTrack[] all;
		string query, mode, group, folderFilter;
		int first;
		lock (_localGate)
		{
			all = _localTracks.ToArray();
			query = _localQuery; mode = _localMode; group = _localGroup;
			folderFilter = _localFolder; first = _localUiFirst;
		}
		IEnumerable<LocalTrack> visible;
		if (mode == "favorites")
		{
			visible = FavoriteBrowseRows(query);
		}
		else
		{
			visible = all;
			if (!string.IsNullOrEmpty(folderFilter))
			{
				visible = visible.Where(x => string.Equals(LocalKey(Path.GetDirectoryName(x.Path)), folderFilter, StringComparison.OrdinalIgnoreCase)
					|| (x.Path ?? "").StartsWith(folderFilter, StringComparison.OrdinalIgnoreCase));
			}
			if (!string.IsNullOrEmpty(query))
			{
				visible = visible.Where(x => (x.Title ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
					|| (x.Artist ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
					|| (x.Album ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
			}
			if (!string.IsNullOrEmpty(group) && (mode == "artist" || mode == "album"))
			{
				visible = visible.Where(x => string.Equals(mode == "artist" ? x.Artist : x.Album, group, StringComparison.OrdinalIgnoreCase));
			}
		}
		List<LocalTrack> page = visible.Skip(first).Take(LocalUiPageSize).ToList();
		rows.Add("local_notice=" + Util.Clean(_localNotice));
		rows.Add("local_busy=" + (_localBusy ? 1 : 0));
		rows.Add("local_ready=" + (_localReady ? 1 : 0));
		rows.Add("local_folder=" + Util.Clean(_localFolder));
		rows.Add("local_folder_filter=" + Util.Clean(folderFilter));
		lock (_localGate)
		{
			foreach (string path in _localFolders)
			{
				string leaf = Path.GetFileName(path.TrimEnd('\\', '/'));
				if (string.IsNullOrEmpty(leaf))
				{
					leaf = path;
				}
				// the cached probe, never a disk call: Publish builds these rows while holding _lock
				bool exists;
				_localRootExists.TryGetValue(path, out exists);
				rows.Add("local_root=" + LocalKey(path) + "\t" + (exists ? 1 : 0)
					+ "\t" + Util.Clean(leaf) + "\t" + Util.Clean(path));
			}
		}
		rows.Add("local_serial=" + first.ToString(CultureInfo.InvariantCulture));
		rows.Add("local_first=" + first.ToString(CultureInfo.InvariantCulture));
		rows.Add("local_total=" + visible.Count().ToString(CultureInfo.InvariantCulture));
		rows.Add("local_query=" + Util.Clean(query));
		rows.Add("local_mode=" + Util.Clean(mode));
		rows.Add("local_group=" + Util.Clean(group));
		rows.Add("local_indexing=" + (_localIndexing ? 1 : 0));
		foreach (LocalTrack local in page)
		{
			// the mod expects title / detail / artist, while the plugin's own state file uses
			// title / artist / album; detail is the album or the containing folder's name
			string detail = Util.Clean(local.Album);
			if (string.IsNullOrEmpty(detail) && !string.IsNullOrEmpty(local.Path))
			{
				detail = Path.GetFileName(Path.GetDirectoryName(local.Path) ?? "");
			}
			rows.Add("local_row=" + local.Id + "\t" + Util.Clean(local.Title) + "\t" + detail + "\t" + Util.Clean(local.Artist));
		}
		AppendLocalFavoriteRows(rows, page);
		if (_mania != null)
		{
			foreach (string row in _mania.StateRows())
			{
				rows.Add(row);
			}
		}
		foreach (string device in DeviceRows())
		{
			rows.Add("audio_device_row=" + device);
		}
		foreach (RecentEntry recent in _recent.Take(40))
		{
			rows.Add("recent_track=" + recent.Id + "\t" + Util.Clean(recent.Title) + "\t" + Util.Clean(recent.Artist));
		}
		// The 1.3.9 mod reads only ncm_browser.txt while F7 is open; draw_recent greys a row
		// from these ids. Mirror the same _recentMissing state ncm_state.txt uses, and keep
		// only exact 24-hex ids because the mod's gmatch requires #_c67 == 24.
		foreach (string id in _recentMissing)
		{
			if (RoomHex.Hex(id, 24, 24))
			{
				rows.Add("recent_missing=" + id);
			}
		}
	}

	/// <summary>Rows the game's F7 pages read from ncm_browser.txt while the UI is open. The 1.3.9
	/// mod ignores ncm_state.txt for browse data once ui_rev is present, so every row its pages
	/// render has to appear here too; only the queue rows are different.</summary>
	List<string> BrowserRows()
	{
		var rows = new List<string>();
		AppendLocalBrowseRows(rows);
		lock (_lock)
		{
			if (_recommendState.Length > 0)
			{
				rows.Add("recommend_state=" + _recommendState);
				rows.Add("recommend_more=" + _recommendMore);
			}
			if (_radioState.Length > 0)
			{
				rows.Add("radio_state=" + _radioState);
				rows.Add("radio_serial=" + _radioSerial.ToString(CultureInfo.InvariantCulture));
				rows.Add("radio_keyword=" + Util.Clean(_radioKeyword));
				rows.Add("radio_more=" + _radioMore);
				rows.Add("radio_offset=" + _radioOffset.ToString(CultureInfo.InvariantCulture));
			}
			if (_podcastChannel.Length > 0)
			{
				rows.Add("podcast_id=" + _podcastChannel);
				rows.Add("podcast_filter=" + Util.Clean(_podcastFilter));
				rows.Add("podcast_filter_serial=" + _podcastFilterSerial.ToString(CultureInfo.InvariantCulture));
			}
			if (_podcastState.Length > 0)
			{
				rows.Add("podcast_state=" + _podcastState);
				rows.Add("podcast_more=" + _podcastMore);
				rows.Add("podcast_offset=" + _podcastOffset.ToString(CultureInfo.InvariantCulture));
			}
			if (_searchState.Length > 0)
			{
				rows.Add("search_state=" + _searchState);
				rows.Add("search_serial=" + _searchSerial.ToString(CultureInfo.InvariantCulture));
				rows.Add("search_keyword=" + Util.Clean(_searchKeyword));
				rows.Add("search_more=" + _searchMore);
				rows.Add("search_offset=" + _searchOffset.ToString(CultureInfo.InvariantCulture));
			}
			foreach (Playlist item in _lists)
			{
				rows.Add("list=" + item.Id + "\t" + Util.Clean(item.Name));
				if (_listTiles.TryGetValue(item.Id, out string art))
				{
					rows.Add("list_art=" + item.Id + "\t" + art);
				}
				if (_listKeys.TryGetValue(item.Id, out string artKey))
				{
					rows.Add("list_key=" + item.Id + "\t" + artKey);
				}
			}
			foreach (Playlist item in _recommended)
			{
				rows.Add("recommend=" + item.Id + "\t" + Util.Clean(item.Name) + "\t"
					+ (_recommendTiles.TryGetValue(item.Id, out string tiles) ? tiles : ""));
				if (_recommendKeys.TryGetValue(item.Id, out string key))
				{
					rows.Add("recommend_key=" + item.Id + "\t" + key);
				}
			}
			foreach (RadioChannel item in _radios)
			{
				rows.Add("radio=" + item.Id + "\t" + Util.Clean(item.Name) + "\t" + Util.Clean(item.Description));
			}
			foreach (Track item in _podcastTracks)
			{
				rows.Add("podcast_episode=" + item.Id + "\t" + Util.Clean(item.Title) + "\t" + Math.Max(0, (int)item.Duration));
			}
			for (int i = 0; i < _searchResults.Count; i++)
			{
				rows.Add("search_result=" + (i + 1) + "\t" + Util.Clean(_searchResults[i].Title) + "\t" + Util.Clean(_searchResults[i].Artist));
			}
		}
		lock (_lock)
		{
			rows.Add("list_id=" + Util.Clean(_currentListId));
			rows.Add("track_first=" + _trackFirst.ToString(CultureInfo.InvariantCulture));
			rows.Add("cover_loading=" + (_coverLoading ? "1" : "0"));
			string islandBrowserTrackId = IslandTrackIdLocked();
			rows.Add("island_track_id=" + Util.Clean(islandBrowserTrackId));
			rows.Add("island_next_id=" + Util.Clean(_islandNextId));
			rows.Add("island_cover_key=" + (string.Equals(_islandCoverId, islandBrowserTrackId, StringComparison.Ordinal)
				? _islandCoverKey : ""));
			rows.Add("island_next_key=" + _islandNextKey);
			// 1.5.4's helper writes this row in both ncm_state.txt and ncm_browser.txt
			rows.Add("stop_on_game_exit=" + (_stopOnGameExit ? "1" : "0"));
			rows.Add("queue_revision=" + _queueRevision.ToString(CultureInfo.InvariantCulture));
			rows.Add("queue_query=" + Util.Clean(_queueQuery));
			_queueMatchCount = _queueQuery.Length == 0 ? 0 : _queueTracks.Count(t => QueueMatch(t, _queueQuery));
			rows.Add("queue_match_first=" + _queueMatchFirst.ToString(CultureInfo.InvariantCulture));
			rows.Add("queue_match_count=" + _queueMatchCount.ToString(CultureInfo.InvariantCulture));
			// The 1.3.9 mod renders F7 queue search from ncm_browser.txt's queue_hit rows, so mirror
			// the filtered page here too; only the queue rows differ from ncm_state.txt. The leading
			// newline is required by the mod's gmatch('\nqueue_hit=...') pattern.
			if (_queueQuery.Length > 0 && _queueMatchCount > 0)
			{
				int start = Math.Max(0, _queueMatchFirst - 1);
				int matched = 0;
				for (int i = 0; i < _queueTracks.Count && matched - start < 16; i++)
				{
					Track hit = _queueTracks[i];
					if (!QueueMatch(hit, _queueQuery))
					{
						continue;
					}
					if (matched >= start)
					{
						rows.Add("queue_hit=" + (i + 1).ToString(CultureInfo.InvariantCulture) + "\t" + Util.Clean(hit.Title) + "\t");
					}
					matched++;
				}
			}
			for (int i = 0; i < _queueTracks.Count && i < 15; i++)
			{
				Track track = _queueTracks[i];
				rows.Add("track=" + (_trackFirst + i).ToString(CultureInfo.InvariantCulture) + "\t" + Util.Clean(track.Title) + "\t" + Util.Clean(track.Artist) + "\t" + Util.Clean(track.Album));
			}
		}
		OverrideManiaBrowserRows(rows);
		return rows;
	}

	/// <summary>1.5.6 only consumes new browser rows when status.ui_rev equals the file's
	/// ui_rev. Advance the revision as soon as the browser body changes, before the state that
	/// carries the new rows or offset is written, so the game waits for the matching browser
	/// file instead of pairing a new offset with the old rows. Publish calls this while holding
	/// _lock, in the same critical section that snapshots the state rows.</summary>
	void SyncBrowserRevision()
	{
		if (!_uiOpen)
		{
			return;
		}
		string body = string.Join("\n", BrowserRows());
		if (body == _browserBodySignature)
		{
			return;
		}
		_browserBodySignature = body;
		NotebookBump();
	}

	void PublishBrowser()
	{
		if (_lockedOut || SmtcFollowEnabled || DateTime.UtcNow - _browserAt < TimeSpan.FromMilliseconds(250.0))
		{
			return;
		}
		RefreshLocalRootExists();
		List<string> rows = BrowserRows();
		string body = string.Join("\n", rows);
		if (body != _browserBodySignature)
		{
			_browserBodySignature = body;
			// A direct caller (an async worker that already bumped, or a test) may have advanced
			// ui_rev since the last write; only add a bump when the revision is still the old one.
			if (_browserWrittenRev != null && UiRev == _browserWrittenRev)
			{
				NotebookBump();
			}
		}
		string signature = "ui_rev=" + UiRev + (body.Length > 0 ? "\n" + body : "");
		if (signature == _browserSignature)
		{
			return;
		}
		_browserAt = DateTime.UtcNow;
		try
		{
			Util.AtomicWrite(BrowserFile, signature + "\n");
			_browserSignature = signature;
			_browserWrittenRev = UiRev;
		}
		catch
		{
		}
	}

	// --- output device ---------------------------------------------------------------------

	string AudioDeviceFile => Path.Combine(Root, "ncm_audio_device.txt");

	void LoadAudioDevice()
	{
		try
		{
			string text = (Util.ReadText(AudioDeviceFile) ?? "").Trim();
			_audioDeviceKey = text == "default" ? "" : text;
			int index = WaveOut.IndexFor(_audioDeviceKey);
			_audioOutput = index >= 0 ? _audioDeviceKey : "";
			_audioFallback = _audioDeviceKey.Length > 0 && index < 0;
		}
		catch
		{
		}
	}

	void SaveAudioDevice()
	{
		if (_lockedOut)
		{
			return;
		}
		try
		{
			Util.AtomicWrite(AudioDeviceFile, string.IsNullOrEmpty(_audioDeviceKey) ? "default" : _audioDeviceKey);
		}
		catch
		{
		}
	}

	void ApplyAudioDevice()
	{
		if (Player != null)
		{
			Player.DeviceIndex = WaveOut.IndexFor(_audioDeviceKey);
		}
	}

	void AudioCommand(string text)
	{
		if (_lockedOut)
		{
			return;
		}
		int at = text.IndexOf(' ');
		string action = (at < 0 ? text : text.Substring(0, at)).ToLowerInvariant();
		string arg = at < 0 ? "" : text.Substring(at + 1);
		if (action == "device")
		{
			if (arg == "default")
			{
				_audioDeviceKey = "";
				_audioOutput = "";
				_audioFallback = false;
				SaveAudioDevice();
				NotebookBump();
				return;
			}
			if (RoomHex.Hex(arg, 24, 24))
			{
				int index = WaveOut.IndexFor(arg);
				_audioDeviceKey = arg;
				_audioOutput = index >= 0 ? arg : "";
				_audioFallback = index < 0;
				SaveAudioDevice();
				NotebookBump();
			}
		}
		else if (action == "test")
		{
			_audioTestDirection = arg;
			_audioTest = "running";
			NotebookBump();
			ThreadPool.QueueUserWorkItem(delegate
			{
				try
				{
					int index = WaveOut.IndexFor(_audioDeviceKey);
					using (var output = new WaveOut(index))
					{
						output.SetVolume(80);
						output.Enqueue(TestTone(arg));
						Thread.Sleep(520);
					}
					_audioTest = "done";
				}
				catch (AudioOutputError)
				{
					_audioTest = "fallback";
				}
				catch
				{
					_audioTest = "error";
				}
				NotebookBump();
			});
		}
	}

	static byte[] TestTone(string direction)
	{
		const int rate = 44100;
		int frames = rate * 450 / 1000;
		byte[] pcm = new byte[frames * 4];
		bool left = direction != "right";
		bool right = direction != "left";
		for (int i = 0; i < frames; i++)
		{
			double t = (double)i / rate;
			double envelope = Math.Min(1.0, Math.Min(t * 40.0, (0.45 - t) * 40.0));
			double sample = (Math.Sin(2.0 * Math.PI * 530.0 * t) + 0.4 * Math.Sin(2.0 * Math.PI * 1330.0 * t)) * envelope * 0.35;
			short value = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, sample * short.MaxValue));
			int at = i * 4;
			if (left)
			{
				pcm[at] = (byte)(value & 0xff);
				pcm[at + 1] = (byte)((value >> 8) & 0xff);
			}
			if (right)
			{
				pcm[at + 2] = (byte)(value & 0xff);
				pcm[at + 3] = (byte)((value >> 8) & 0xff);
			}
		}
		return pcm;
	}

	// --- spatial audio ---------------------------------------------------------------------

	void SpatialTick()
	{
		if (!_spatialEnabled)
		{
			_spatialState = "off";
			return;
		}
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		SpatialPose pose = SpatialProcessor.ReadPose(ModPath("ncm_spatial_pose.txt"), now);
		// The decoder thread reads this pose for every buffer: publish it as one gated copy.
		_spatial.SetPose(pose);
		_spatialState = pose.Valid ? "active" : "fallback";
	}

	void SpatialCommand(string text)
	{
		if (_lockedOut)
		{
			return;
		}
		_spatialEnabled = text.Trim() == "1";
		_spatial.Enabled = _spatialEnabled;
		try
		{
			Util.AtomicWrite(ModPath("ncm_spatial.txt"), _spatialEnabled ? "1" : "0");
		}
		catch
		{
		}
		NotebookBump();
	}

	// --- mania charts ----------------------------------------------------------------------

	/// <summary>Offline seam for the mania audio start. Verify injects an acknowledgement so
	/// the run state can be driven without a decoder; production plays the extracted track.</summary>
	internal static Func<string, object, double, bool> ManiaAudioStart = null;

	/// <summary>Verify seam: capture the folder the F7 "folder" command opens instead of
	/// launching explorer. Production leaves it null.</summary>
	internal static Action<string> OpenChartFolder = null;

	/// <summary>Verify seam: capture mania work instead of scheduling it, so a test can prove
	/// a 128 MB prepare_play is never run on Player.Tick's state loop.</summary>
	internal static Action<Action> ManiaPost = null;

	// Set when a scan is queued, cleared when it finishes (including failure), so a second
	// F7 open cannot stack another full pass of every .osz behind it.
	private volatile bool _maniaScanPending;

	/// <summary>Network work must not block the state loop: Player.Tick lives there. Verify
	/// installs offline transports on ManiaCatalog, and those assertions need to be synchronous,
	/// so injected transports run inline while the real ones go to the command worker.</summary>
	void ManiaWork(Action action)
	{
		// ManiaCommand bumps at dispatch so the mod sees a pending change. The F7 browser
		// snapshot is cached by ui_rev, so the worker must bump again once its rows are
		// actually written; one bump up front leaves the finished list/cover invisible.
		Action finished = delegate
		{
			try
			{
				action();
			}
			finally
			{
				NotebookBump();
			}
		};
		if (ManiaPost != null)
		{
			ManiaPost(finished);
			return;
		}
		if (ManiaCatalog.FetchPage != null && ManiaCatalog.FetchOsz != null)
		{
			finished();
		}
		else
		{
			Post(finished);
		}
	}

	/// <summary>The chart takes over StreamPlayer on ready. Save the queue slot it displaces
	/// (media, token, position, state) so EndManiaRun can put it back instead of leaving a
	/// silent queue row on screen with the queue's title.</summary>
	private void CaptureQueueForMania(string request)
	{
		if (_mania == null || Player == null)
		{
			return;
		}
		string url = Player.Url ?? "";
		object current = Player.PlaybackGame;
		if (string.IsNullOrEmpty(url) || current == null)
		{
			// Replay straight from the results screen has no queue audio in the player (the
			// chart's Result closed it). Keep the slot saved by the first run of this chain.
			return;
		}
		double position = Math.Max(0.0, Player.Status.Pos);
		string state;
		lock (_lock)
		{
			state = _state;
		}
		// Engine fields are captured before the catalog gate: Leave can tear the run down while
		// the ready handler is in Player.Start, and only a still-current run may keep the slot.
		_mania.SaveQueueSlot(request, url, current, position, state);
	}

	/// <summary>Prepare() overwrites ncm_cover_texture.dat / ncm_mini_cover.dat with chart art while
	/// the engine keeps the queue's cover keys cached. Dropping the chart keys and the cached root
	/// guard makes UpdateCovers rewrite both files from _queueTracks[_index] into the active root.
	/// Chart art lives only on ManiaSession as a transient state-row override, never in the cache.</summary>
	private void RestoreQueueCovers()
	{
		if (_mania == null)
		{
			return;
		}
		_mania.ClearNowPlayingArt();
		lock (_lock)
		{
			// UpdateCovers trusts these keys and _coverRoot to decide the files are current. The
			// chart replaced the files behind their back, so force one rewrite for the queue.
			_coverRoot = "";
			_coverTextureKey = "";
			_coverPreviewKey = "";
			_miniKey = "";
		}
		UpdateCovers();
	}

	/// <summary>The single teardown for a chart run: stop the chart audio that owns StreamPlayer,
	/// clear the run frame, then resume the saved queue slot. Done/error stay visible to the mod
	/// until it sends leave; the keep deadline covers a mod that never sends it at all.</summary>
	private void EndManiaRun(bool restoreQueue)
	{
		if (_mania == null)
		{
			return;
		}
		// One play intent for the whole teardown, opened before ownership is read. A ready handler
		// can still be blocked in Player.Start/ManiaAudioStart when leave lands: FinishReady has not
		// granted ownership yet, so leaving without a bump would let that late Start keep its own
		// epoch, own StreamPlayer, and have no session left to own it. Its existing
		// !PlayEpochCurrent(epoch) checks now close that decoder. This same epoch guards the final
		// state write when no restore branch runs below.
		int entryEpoch = BeginPlayIntent();
		ManiaSession session = _mania.Session;
		// CaptureQueueForMania only runs on the mod's ready command, so during loading/ready (or
		// after a failed chart start) the queue still owns StreamPlayer and no slot was saved.
		// Stopping it and parking to paused there would kill normal playback and never resume it.
		bool owned = session.PlayerOwned;
		string media = session.QueueMedia;
		object token = session.QueueToken;
		double position = session.QueuePosition;
		string state = session.QueueState;
		if (owned)
		{
			try
			{
				if (Player != null)
				{
					Player.Stop();
				}
			}
			catch
			{
			}
		}
		// Put the queue's cover back before clearing the chart session: the chart keys are still
		// on ManiaSession here, and the rewrite must use the queue track that _index points at.
		RestoreQueueCovers();
		_mania.Leave();
		bool restored = false;
		bool superseded = false;
		int restoreEpoch = 0;
		if (owned && restoreQueue && Player != null && !string.IsNullOrEmpty(media) && token != null
			&& token == Player.GameWatch.Token)
		{
			// Restoring the queue replaces whatever play intent owns playback now (a Stop during
			// the chart, or an auto-next/Recover left over from before it): the entry intent is
			// already fresh for this teardown, so reuse it and publish the epoch that owns the
			// restored stream so Step can still auto-advance when the song ends. Opening a second
			// intent here would only invalidate this restore's own gate checks.
			int epoch = entryEpoch;
			restoreEpoch = epoch;
			try
			{
				double duration = 0.0;
				if (_index >= 0 && _index < _queueTracks.Count)
				{
					duration = _queueTracks[_index].Duration;
				}
				bool started = false;
				ApplyAudioDevice();
				lock (_playGate)
				{
					if (!PlayEpochCurrent(epoch))
					{
						// a Stop or newer play superseded the restore: leave playback to it
						return;
					}
					started = Player.Start(media, token, position, state == "paused", duration);
					if (!PlayEpochCurrent(epoch))
					{
						// a newer play or Stop landed while Start blocked on the gate
						if (started)
						{
							Player.Close();
						}
						return;
					}
					if (started)
					{
						Volatile.Write(ref _streamEpoch, epoch);
						lock (_lock)
						{
							_state = string.IsNullOrEmpty(state) ? "playing" : state;
							_notice = "";
							_resumePosition = null;
						}
						restored = true;
					}
				}
			}
			catch
			{
			}
		}
		// A newer play or Stop that won the gate owns the new state; do not advertise it as a
		// paused queue just because this restore found nothing to play. The gate checks above
		// return early, but a play can still land after _playGate was released and before this
		// write: re-check the teardown epoch under the state lock, right next to the write. When
		// no restore opened an intent, the entry epoch is what a newer play/Stop would bump.
		int guardEpoch = restoreEpoch != 0 ? restoreEpoch : entryEpoch;
		if (guardEpoch != 0)
		{
			superseded = !PlayEpochCurrent(guardEpoch);
		}
		if (owned && !restored && !superseded)
		{
			lock (_lock)
			{
				if (!PlayEpochCurrent(guardEpoch))
				{
					return;
				}
				// The chart audio has been stopped but no queue audio replaced it. Step() only resyncs
				// _state while Player.Active, so leaving "playing" here would show a silent queue row
				// with a playing badge. Park the transport and tell the user to start it again. A run
				// that never owned the player keeps the queue's own playback and state untouched.
				_state = "paused";
				_notice = "谱面已结束，队列已暂停，点播放继续";
				_resumePosition = null;
			}
		}
	}

	/// <summary>The 1.5.0 mod echoes its armed request id on every lifecycle command; ProcessCommands
	/// keeps command files fresh for 45 s, so a leftover from the previous run can still land in a
	/// new one. Reject a mismatched id before touching the session. Older mod builds send no id,
	/// which stays accepted for compatibility.</summary>
	bool ManiaRequestMatches(string arg)
	{
		if (_mania == null)
		{
			return false;
		}
		string[] parts = (arg ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
		string echoed = parts.Length == 0 ? "" : parts[parts.Length - 1];
		return echoed.Length == 0 || echoed == _mania.Session.Request;
	}

	/// <summary>A mania run owns StreamPlayer from the F7 prepare until EndManiaRun puts the
	/// displaced queue slot back. Its run frame stays live in every phase, so any non-empty phase
	/// gates queue transport: a second decoder or a moved _index/_seekSerial would break the slot
	/// the run will restore. Read the one ManiaSession, never a second cached ownership flag.</summary>
	private bool ManiaOwnsPlayback => _mania != null && !string.IsNullOrEmpty(_mania.Session.Phase);

	/// <summary>Only commands that cannot start a second decoder or move the displaced queue slot
	/// survive while a chart owns StreamPlayer: chart lifecycle, snapshots, safe history checks and
	/// removals, room, view, volume and audio-device setup (spec 1.6). stop and stop_on_game_exit
	/// are allowed because the mod sends the former from on_disable on game exit: it must reach
	/// HandleGameExit, which tears the run down (EndManiaRun(false)) before stopping instead of
	/// letting the keep deadline restore the displaced queue song. history_play/history_continue
	/// call StartPlayAt and are refused, as is the rest of the transport set. Everything else is
	/// refused.</summary>
	private static bool ManiaCommandAllowed(string command)
	{
		return command == "mania" || command == "ui_view" || command == "together" || command == "room"
			|| command == "vol_set" || command == "history_check" || command == "history_remove"
			|| command == "audio_devices" || command == "audio_device" || command == "audio_test"
			|| command == "stop" || command == "stop_on_game_exit";
	}

	/// <summary>The mod sends its next-frame intent through ncm_cmd_*; keep is a deadline
	/// refresh, not a phase change, and leave tears the session down. Never publish a second
	/// copy of the run state: ManiaCatalog.Session is the only writer.</summary>
	void ManiaCommand(string text)
	{
		if (_lockedOut || _mania == null)
		{
			return;
		}
		int at = text.IndexOf(' ');
		string action = (at < 0 ? text : text.Substring(0, at)).ToLowerInvariant();
		string arg = at < 0 ? "" : text.Substring(at + 1);
		switch (action)
		{
		case "scan":
			// Opening every .osz belongs on the command worker like search/download: doing it
			// here stopped ncm_state.txt, Player.Tick and the F7 run file for seconds. A pending
			// scan is deduped: reopening F7 twice used to queue two full passes and starve other
			// commands behind them.
			if (!_maniaScanPending)
			{
				_maniaScanPending = true;
				// Busy must be visible on the state loop from the moment the pass is queued:
				// the mod's mania_busy guard is the only thing stopping a double F7 press.
				var scanCatalog = _mania;
				scanCatalog.EnterBusy();
				ManiaWork(delegate
				{
					try
					{
						scanCatalog.Scan();
					}
					finally
					{
						_maniaScanPending = false;
						scanCatalog.ExitBusy();
					}
				});
			}
			break;
		case "search":
			{
				string query = arg;
				if (arg.Length % 2 == 0)
				{
					try { query = Encoding.UTF8.GetString(Hex(arg)); } catch { query = arg; }
				}
				_mania.Query = query;
				ManiaWork(() => _mania.Search(query));
			}
			break;
		case "more":
			ManiaWork(() => _mania.More());
			break;
		case "download":
			{
				string sid = arg.Trim();
				ManiaWork(() => _mania.Download(sid));
			}
			break;
		case "art":
			{
				// Up to eight covers are decoded and written per request; keep that off the
				// state loop for the same reason as scan.
				string coverIds = arg;
				ManiaWork(() => _mania.RequestArt(coverIds));
			}
			break;
		case "paste":
			try
			{
				string textValue = System.Windows.Application.Current == null ? "" :
					System.Windows.Application.Current.Dispatcher.Invoke(() => Clipboard.GetText());
				textValue = textValue ?? "";
				_mania.PastedText = textValue;
				_mania.PasteSerial++;
				_mania.Query = textValue;
				ManiaWork(() => _mania.Search(textValue));
			}
			catch
			{
			}
			break;
		case "folder":
			try
			{
				// The writable download root may be empty while an auxiliary scan root holds the
				// charts; open the first root that actually exists instead of always _root.
				string folder = _mania.FirstExistingChartRoot() ?? _mania.Folder;
				if (OpenChartFolder != null)
				{
					OpenChartFolder(folder);
				}
				else
				{
					Directory.CreateDirectory(folder);
					Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
				}
			}
			catch
			{
			}
			break;
		case "website":
			try
			{
				Process.Start(new ProcessStartInfo("https://sayobot.cn") { UseShellExecute = true });
			}
			catch
			{
			}
			break;
		case "info":
			// The game-side runner only accepts a run frame whose request equals the one its
			// own F7 mania page armed, so a PC-initiated prepare was silently ignored. Point
			// the player at the one entry that works instead of pretending to start.
			_mania.Notice = "请在游戏内 F7 的谱面页开始演奏";
			break;
		case "play":
			{
				// The mod sends <1-based index> <numeric request> [0|1]; the request is the
				// mod's generation token and is echoed in every run frame until replay.
				string[] parts = arg.Split(' ');
				string id = parts.Length > 0 ? parts[0] : "";
				string request = parts.Length > 1 ? parts[1] : "";
				bool auto = parts.Length > 2 && parts[2] == "1";
				object token = Player == null ? null : Player.GameWatch.Token;
				// Publish loading before handing the archive to the command worker, exactly as
				// upstream does; the extraction must never stall Player.Tick for up to 128 MB.
				// Busy is set here, not inside the worker, so the next state snapshot already
				// carries mania_busy=1 and a second F7 press cannot start a parallel prepare.
				var prepareCatalog = _mania;
				prepareCatalog.EnterBusy();
				bool handedOff = false;
				try
				{
					// PrepareLoading deliberately stays on the dispatch side for the immediate
					// loading frame; it shares this busy scope, so a throw here cannot latch it.
					prepareCatalog.PrepareLoading(request, auto, token);
					ManiaWork(delegate
					{
						try
						{
							prepareCatalog.Prepare(id, request, auto, token);
						}
						finally
						{
							prepareCatalog.ExitBusy();
						}
					});
					handedOff = true;
				}
				finally
				{
					// Once handed off the worker's finally owns the scope; before that, any throw
					// from PrepareLoading or the handoff itself must release it.
					if (!handedOff)
					{
						prepareCatalog.ExitBusy();
					}
				}
			}
			break;
		case "replay":
			{
				string[] parts = arg.Split(' ');
				// Replay echoes the active request first and carries the replay's fresh request
				// last; guard on the echoed one, not on the trailing token other commands use.
				if (parts.Length == 2 && !string.IsNullOrEmpty(parts[0]) && ManiaRequestMatches(parts[0])
					&& _mania.IsDone() && _mania.Replay(parts[1]))
				{
					_mania.Notice = "重玩准备中";
				}
			}
			break;
		case "ready":
			if (!ManiaRequestMatches(arg)) break;
			if (_mania.Session.Phase == "ready")
			{
				// Pin the run this handler is completing: a Leave or a newer F7 request during
				// Player.Start must not be resurrected by the gated writes at the end.
				string request = _mania.Session.Request;
				// Save the queue slot before the chart audio below replaces it; without this the
				// run ends with a silent queue row wearing the queue's title.
				CaptureQueueForMania(request);
				string media = _mania.Session.Media;
				double duration = _mania.Session.End / 1000.0;
				object token = _mania.Session.Token;
				bool started;
				if (ManiaAudioStart == null && (Player == null || token == null))
				{
					started = false;
				}
				else
				{
					// The chart taking over the player is a non-user playback replacement: open a
					// fresh play intent so queue auto-next/Recover queued for the displaced stream
					// goes stale, then publish the epoch that owns the chart stream.
					int epoch = BeginPlayIntent();
					if (ManiaAudioStart != null)
					{
						started = false;
						try
						{
							lock (_playGate)
							{
								if (PlayEpochCurrent(epoch))
								{
									started = ManiaAudioStart(media, token, duration);
									if (!PlayEpochCurrent(epoch))
									{
										started = false;
									}
									else if (started)
									{
										Volatile.Write(ref _streamEpoch, epoch);
									}
								}
							}
						}
						catch
						{
							started = false;
						}
					}
					else
					{
						started = false;
						try
						{
							ApplyAudioDevice();
							lock (_playGate)
							{
								if (PlayEpochCurrent(epoch))
								{
									// Start() closes the previous source itself. Stopping here first
									// would kill the displaced queue even when the chart decode then
									// fails.
									started = Player.Start(media, token, 0.0, false, duration);
									if (!PlayEpochCurrent(epoch))
									{
										if (started)
										{
											// a newer play or Stop landed while Start blocked on the gate
											Player.Close();
										}
										started = false;
									}
									else if (started || Player.Active)
									{
										// a successful chart start owns the stream; a failed one that
										// left the queue playing keeps its end attribution current
										Volatile.Write(ref _streamEpoch, epoch);
									}
								}
							}
						}
						catch
						{
							started = false;
						}
					}
				}
				// Ownership begins only when chart audio actually took over StreamPlayer. Until
				// this succeeds the queue still owns the player and teardown must leave it playing.
				// FinishReady rechecks Phase/Request under the catalog gate: a teardown that won
				// while Start blocked keeps ownership of the result and gets no "playing" frame.
				_mania.FinishReady(request, started, ok =>
				{
					if (ok)
					{
						_mania.SetPlaying(-3000);
					}
					else
					{
						_mania.SetError();
						_mania.Notice = "谱面或音频无法读取";
					}
				});
			}
			break;
		case "keep":
			if (!ManiaRequestMatches(arg)) break;
			_mania.Touch(Now() + 5.0);
			break;
		case "leave":
			if (!ManiaRequestMatches(arg)) break;
			EndManiaRun(true);
			_mania.Notice = "已离开谱面";
			break;
		}
		NotebookBump();
	}

	/// <summary>The mod keeps a mania session alive with keep frames and reads the live
	/// position from the run file. Own that update here so the ordinary queue's end-of-track
	/// handler never advances a song while a chart is being played.</summary>
	void ManiaTick()
	{
		if (_mania == null || Player == null || string.IsNullOrEmpty(_mania.Session.Phase))
		{
			return;
		}
		if (_mania.Session.Phase == "playing")
		{
			int? result = Player.Result();
			if (result.HasValue)
			{
				// done/error are terminal phases the mod uses to show results or replay. Keep the
				// run frame until its leave command; EndManiaRun then stops the chart and restores
				// the queue. A mod that never sends leave is caught by the keep deadline below.
				int ended = (int)Math.Round(Player.EndedPosition * 1000.0) - 3000;
				if (result.Value != 0)
				{
					_mania.SetError();
				}
				else
				{
					_mania.SetDone(Math.Max(ended, _mania.Session.End));
				}
				return;
			}
			int position = (int)Math.Round(Player.Status.Pos * 1000.0) - 3000;
			if (position >= -3000)
			{
				_mania.PublishPosition(position);
			}
		}
		if (_mania.Session.Until > 0 && Now() > _mania.Session.Until)
		{
			// A mod that stopped sending keep (game closed, results abandoned) never sends
			// leave, so the plugin owns teardown here as well.
			EndManiaRun(true);
			_mania.Notice = "已离开谱面";
		}
	}

	string StateRootWithFreshFile()
	{
		long now = Epoch();
		string[] roots =
		{
			EffectiveRustDataRoot,
			EffectiveRustModRoot,
			Root
		};
		foreach (string root in roots)
		{
			string text = Util.ReadText(Path.Combine(root, "ncm_state.txt"));
			if (string.IsNullOrEmpty(text))
			{
				continue;
			}
			foreach (string line in text.Split('\n'))
			{
				if (line.StartsWith("time=", StringComparison.Ordinal)
					&& long.TryParse(line.Substring(5).Trim(), out long stamp)
					&& Math.Abs(now - stamp) < 30)
				{
					return root;
				}
			}
		}
		return Root;
	}

	Dictionary<string, string> HelperState()
	{
		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		string text = Util.ReadText(Path.Combine(StateRootWithFreshFile(), "ncm_state.txt"));
		if (string.IsNullOrEmpty(text))
		{
			return values;
		}
		foreach (string line in text.Split('\n'))
		{
			int at = line.IndexOf('=');
			if (at > 0)
			{
				values[line.Substring(0, at)] = line.Substring(at + 1).Trim();
			}
		}
		return values;
	}

	/// <summary>HelperState() indexes by key and keeps only the last line, which is fine for
	/// scalars but drops every repeated row. The online F7 page is a list of mania_result= lines,
	/// so read those straight from the state file when the helper owns playback.</summary>
	List<string> HelperLines(string key)
	{
		var values = new List<string>();
		string prefix = key + "=";
		string text = Util.ReadText(Path.Combine(StateRootWithFreshFile(), "ncm_state.txt"));
		if (string.IsNullOrEmpty(text))
		{
			return values;
		}
		foreach (string line in text.Split('\n'))
		{
			string trimmed = line.Trim();
			if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
			{
				values.Add(trimmed.Substring(prefix.Length).Trim());
			}
		}
		return values;
	}

	static string Value(Dictionary<string, string> state, string key)
	{
		return state.TryGetValue(key, out string text) ? text : "";
	}

	static int IntValue(Dictionary<string, string> state, string key)
	{
		return int.TryParse(Value(state, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
	}

	static double DoubleValue(Dictionary<string, string> state, string key)
	{
		return double.TryParse(Value(state, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0.0;
	}

	static string HexEncode(string text)
	{
		var bytes = Encoding.UTF8.GetBytes(text ?? "");
		var builder = new StringBuilder(bytes.Length * 2);
		foreach (byte value in bytes)
		{
			builder.Append(value.ToString("x2"));
		}
		return builder.ToString();
	}

	void DelegateTrack(int index)
	{
		string listId;
		lock (_lock)
		{
			if (index < 0 || index >= _queueTracks.Count)
			{
				return;
			}
			listId = _currentListId;
		}
		if (string.IsNullOrEmpty(listId))
		{
			return;
		}
		Dictionary<string, string> helper = HelperState();
		if (Value(helper, "list_id") != listId || IntValue(helper, "count") <= index)
		{
			SendCommand("playlist " + listId);
		}
		ThreadPool.QueueUserWorkItem(delegate
		{
			for (int i = 0; i < 60; i++)
			{
				Thread.Sleep(250);
				Dictionary<string, string> state = HelperState();
				if (Value(state, "list_id") == listId && IntValue(state, "count") > index)
				{
					SendCommand("track_play " + listId + " " + (index + 1).ToString(CultureInfo.InvariantCulture));
					return;
				}
			}
			lock (_lock)
			{
				_notice = "在线助手未响应播放指令，请用 F7 播放";
			}
		});
	}

	void DelegateSearchPlay(int index)
	{
		string keyword;
		lock (_lock)
		{
			keyword = _searchKeyword;
		}
		if (string.IsNullOrWhiteSpace(keyword))
		{
			return;
		}
		SendCommand("search " + HexEncode(keyword));
		ThreadPool.QueueUserWorkItem(delegate
		{
			for (int i = 0; i < 40; i++)
			{
				Thread.Sleep(250);
				Dictionary<string, string> state = HelperState();
				string listId = Value(state, "list_id");
				if (Value(state, "search_state") == "ready"
					&& (listId == "search" || listId.StartsWith("search-", StringComparison.Ordinal))
					&& IntValue(state, "count") > index)
				{
					SendCommand("track_play " + listId + " " + (index + 1).ToString(CultureInfo.InvariantCulture));
					return;
				}
			}
			lock (_lock)
			{
				_notice = "在线助手搜索未完成，请用 F7 播放";
			}
		});
	}

	void MirrorHelper(UiState obj)
	{
		Dictionary<string, string> state = HelperState();
		if (state.Count == 0)
		{
			obj.Notice = "网易云在线助手已在运行，播放由助手接管";
			return;
		}
		obj.State = Value(state, "state");
		obj.Title = Value(state, "title");
		obj.Artist = Value(state, "artist");
		obj.PlaylistName = Value(state, "playlist");
		obj.Index = Math.Max(0, IntValue(state, "index") - 1);
		obj.Count = IntValue(state, "count");
		obj.Pos = DoubleValue(state, "pos");
		obj.Duration = DoubleValue(state, "duration");
		obj.Volume = IntValue(state, "volume");
		obj.Quality = Value(state, "quality");
		obj.Order = Value(state, "order");
		obj.LyricsEnabled = Value(state, "lyrics_on") == "1";
		obj.StopOnGameExit = Value(state, "stop_on_game_exit") != "0";
		obj.Automix = Value(state, "automix") == "1";
		obj.SeekReady = Value(state, "seek_ready") == "1";
		obj.PreviousLyric = Value(state, "previous_lyric");
		obj.Lyric = Value(state, "lyric");
		obj.NextLyric = Value(state, "next_lyric");
		obj.Translation = Value(state, "lyric_translation");
		obj.Notice = string.IsNullOrEmpty(Value(state, "notice")) ? "在线助手已接管播放" : Value(state, "notice");
		obj.Source = Value(state, "source");
		obj.LocalNotice = Value(state, "local_notice");
		obj.LocalBusy = Value(state, "local_busy") == "1";
		obj.LocalReady = Value(state, "local_ready") == "1";
		obj.LocalFolder = Value(state, "local_folder");
		obj.LocalRoot = Value(state, "local_root");
		obj.LocalSerial = Value(state, "local_serial");
		obj.LocalFirst = Math.Max(1, IntValue(state, "local_first"));
		obj.LocalTotal = IntValue(state, "local_total");
		obj.LocalQuery = Value(state, "local_query");
		obj.LocalMode = string.IsNullOrEmpty(Value(state, "local_mode")) ? "tracks" : Value(state, "local_mode");
		obj.LocalGroup = Value(state, "local_group");
		obj.LocalIndexing = Value(state, "local_indexing") == "1";
		obj.LocalPlaying = Value(state, "local_playing") == "1";
		obj.LocalRows = new List<LocalTrackView>();
		obj.ResumeTitle = Value(state, "resume_title");
		obj.ResumePos = DoubleValue(state, "resume_pos");
		obj.RecentRows = new List<string>();
		if (!string.IsNullOrEmpty(Value(state, "recent_track")))
		{
			obj.RecentRows.Add(Value(state, "recent_track"));
		}
		obj.RecentMissing = string.IsNullOrEmpty(Value(state, "recent_missing"))
			? new List<string>() : Value(state, "recent_missing").Split('\t').ToList();
		obj.AudioPreference = Value(state, "audio_preference");
		obj.AudioOutput = Value(state, "audio_output");
		obj.AudioFallback = Value(state, "audio_fallback") == "1";
		obj.AudioTest = Value(state, "audio_test");
		obj.AudioTestDirection = Value(state, "audio_test_direction");
		obj.AudioDeviceRows = new List<string>();
		obj.ManiaNotice = Value(state, "mania_notice");
		obj.ManiaQuery = Value(state, "mania_pasted_text");
		obj.ManiaRun = Value(state, "mania_local");
		obj.ManiaRows = new List<string>();
		obj.ManiaOnlineRows = HelperLines("mania_result");
		MirrorRoom(obj);
	}

	private void WorkerRun()
	{
		while (!_stopped)
		{
			Action item;
			try
			{
				if (!_queue.TryTake(out item, 200))
				{
					continue;
				}
			}
			catch
			{
				break;
			}
			try
			{
				item();
			}
			catch (Exception error)
			{
				lock (_lock)
				{
					_notice = Friendly(error);
				}
			}
		}
	}

	private static string Friendly(Exception error)
	{
		if (error is QrVerificationRequired)
		{
			return error.Message;
		}
		if (error is SmsLoginError)
		{
			return error.Message;
		}
		return "请求失败：" + error.Message;
	}

	/// <summary>True while the plugin is doing something the game can see: a track is playing, or
	/// a stream is being fetched or resumed.</summary>
	private bool Busy()
	{
		lock (_lock)
		{
			if (_state == "loading" || _state == "buffering")
			{
				return true;
			}
		}
		return Player != null && Player.Active;
	}

	private void SyncActiveRoots()
	{
		if (_dataHub == null)
		{
			return;
		}
		_dataHub.Peek();
		if (Player != null)
		{
			Player.GameWatch.HeartbeatPath = ModPath("ncm_game_alive.txt");
		}
		if (_mania != null)
		{
			_mania.SetRunRoot(EffectiveModRoot);
		}
	}

	private void LoopRun()
	{		while (!_stopped)
		{
			try
			{
				Step();
			}
			catch (Exception error)
			{
				lock (_lock)
				{
					_notice = Friendly(error);
				}
			}
			if (SmtcFollowEnabled && DateTime.UtcNow >= _nextSmtcTry)
			{
				try
				{
					if (_smtc == null)
					{
						_smtc = new SmtcSession();
					}
					_smtcSnapshot = _smtc.Poll(Path.Combine(Root, "smtc-lyrics.ini"));
					_smtcSnapshot = StepSmtcOnline(_smtcSnapshot);
				}
				catch (Exception error)
				{
					// without the WinRT contracts the reader cannot even be constructed, before
					// SmtcSession can store its own manager backoff: asking again on every tick
					// would activate WinRT five times a second forever
					_nextSmtcTry = DateTime.UtcNow.AddSeconds(10.0);
					_smtcSnapshot = new SmtcSnapshot { Error = SmtcErrors.Describe(error) };
					lock (_lock)
					{
						ResetSmtcOnlineLocked();
					}
				}
			}
			try
			{
				// Resolve the active session before writing state: a 1.5.0 mod pins its data
				// directory on the first fresh ncm_state.txt it sees, and never re-reads it.
				SyncActiveRoots();
				Publish();
				PublishBrowser();
				if (_dataHub != null && _dataHub.Rust2Pending)
				{
					Publish();
				}
			}
			catch
			{
			}
			try
			{
				// a helper that is closing, or a second manager window, releases the lock on
				// its way out: without this the whole session stays mute for nothing
				if (_lockedOut && DateTime.UtcNow >= _nextLockTry)
				{
					_nextLockTry = DateTime.UtcNow.AddSeconds(2.0);
					int was = _lockHolder;
					if (TryLock())
					{
						// The helper owned the shared stop_on_game_exit.txt while locked out;
						// re-resolve now so a change made there survives the handoff.
						SyncStopOnGameExit();
						SyncTranslation();
						SyncLyricOffsets();
						// LoadSettings ran while _lockedOut was still set and forced SMTC
						// follow off; restore the saved setting now that we own the state.
						_smtcFollow = ReadSetting("ncm_plugin_smtc.txt", "0") == "1";
						lock (_lock)
						{
							_notice = "";
						}
						// Startup work skipped while the helper held the lock: restore the saved
						// queue and read the saved-session account once now that this window owns
						// playback again.
						if (!_takeoverStartupDone)
						{
							_takeoverStartupDone = true;
							RestoreQueue();
							if (Api != null && Api.Session.LoggedIn)
							{
								long generation;
								lock (_lock)
								{
									generation = _authGeneration;
									_notice = "正在读取已保存的登录状态…";
								}
								Post(delegate
								{
									RefreshAccount(initial: true, generation: generation);
								});
							}
						}
						Util.Log("lock acquired on retry, holder was " + ((was > 0) ? was.ToString(CultureInfo.InvariantCulture) : "?"));
					}
				}
				// while the helper holds the lock it owns the handshake; we only take over
				// when it is absent, which is the whole point of shipping this here
				if (_dataHub != null)
				{
					if (!IsLockedOut)
					{
						_dataHub.Tick();
					}
					Player.GameWatch.Modern = _dataHub.Handshaked;
					// A new game session (new pid, or a fresh handshake for the current pid)
					// must not advertise the previous session's play ticket acknowledgement.
					SyncPlayAckSession();
				}
				if (DateTime.UtcNow >= _nextTrace)
				{
					_nextTrace = DateTime.UtcNow.AddSeconds(10.0);
					Trace();
					// a delivered handshake that never produces a heartbeat means the mod took our
					// bytes and then died in its own loader. Saying so once beats letting the
					// player hunt a plugin bug that is not there; 1.2.6 loads in ~20 s.
					DataHub hub = _dataHub;
					if (hub != null && hub.Handshaked && Player.GameWatch.Pid > 0 && !Player.GameWatch.Beat)
					{
						_silentTicks++;
						if (_silentTicks >= 5 && !_silentWarned)
						{
							_silentWarned = true;
							lock (_lock)
							{
								_notice = "已向模组交付播放器资源，但游戏内主体没有加载起来（模组侧）";
							}
							Util.Log("body never reported back 50 s after delivery");
						}
					}
					else if (Player.GameWatch.Beat)
					{
						_silentTicks = 0;
					}
				}
			}
			catch
			{
			}
			try
			{
				PersistQueueIfChanged();
				// QueueKey changes only on a track/index change, so save the position too
				// while a song is playing, otherwise a restart would resume from zero
				if (_state == "playing" && DateTime.UtcNow >= _nextQueueSave)
				{
					_nextQueueSave = DateTime.UtcNow.AddSeconds(10.0);
					SaveQueue();
				}
			}
			catch
			{
			}
			// twice the rate while a track is playing or loading: the game reads the lyric and
			// the word marks from this file, and 200 ms of staleness is visible there
			Thread.Sleep(Busy() ? 100 : 200);
		}
	}

	/// <summary>
	/// Ten seconds of truth in ncm_plugin.log. Four facts settle every report about "the game
	/// shows nothing": whether we own the lock, whether the game was seen, whether the mod beat
	/// back, and whether it took our payload.
	/// </summary>
	private void Trace()
	{
		string state;
		lock (_lock)
		{
			state = _state;
		}
		DataHub hub = _dataHub;
		string handshakeNote = hub != null ? (hub.Note ?? "") : "";
		if (!string.IsNullOrEmpty(handshakeNote) && handshakeNote != _lastHandshakeDiagnostic)
		{
			_lastHandshakeDiagnostic = handshakeNote;
			Diagnostic("handshake-failed", "detail=" + handshakeNote);
		}
		Util.Log("tick locked_out=" + (_lockedOut ? "yes" : "no")
			+ " pid=" + Player.GameWatch.Pid.ToString(CultureInfo.InvariantCulture)
			+ " beat=" + (Player.GameWatch.Beat ? "yes" : "no")
			+ " handed=" + ((hub != null && hub.Handshaked) ? "yes" : "no")
			+ " game=" + ((Player.GameWatch.Pid > 0) ? "yes" : "no")
			+ " state=" + state
			+ ((hub != null && hub.Note != null) ? (" hub=" + hub.Note) : ""));
	}

	private void SpectrumRun()
	{
		while (!_stopped)
		{
			try
			{
				PublishSpectrum();
			}
			catch
			{
			}
			Thread.Sleep(35);
		}
	}

	private void Step()
	{
		if (_lockedOut)
		{
			return;
		}
		// The tick epoch is no longer captured here: a Player.Result() outcome belongs to the
		// stream that produced it (_streamEpoch), not to whatever play intent is current when
		// this tick reads the player. A Stop or newer play processed during the tick or landing
		// before the follow-up still cancels it through PlayEpochCurrent(streamEpoch) and the
		// epoch each posted action carries.
		DetectGameExit();
		ProcessCommands();
		SpatialTick();
		if (Player != null)
		{
			Player.Tick();
		}
		ManiaTick();
		MixTick();
		PollLogin();
		PollKugouLogin();
		// FM refills only when the queue is exhausted. Trying to top up early changed the
		// queue while the second-to-last song was still pending and made Next skip it.
		AdvanceBlocked();
		CheckAudition();
		if (Player != null)
		{
			// Read the owning stream's epoch before Result(): Result() closes the ended stream
			// (joining its decoder), which gives a concurrently starting newer play time to
			// publish its own epoch. Capturing after that would stamp the old outcome with the
			// new epoch and let its auto-continuation run behind and skip the new track.
			int streamEpoch = Volatile.Read(ref _streamEpoch);
			int? num = Player.Result();
			if (num.HasValue && _state != "idle" && Volatile.Read(ref _streamEpoch) == streamEpoch)
			{
				if (num == 0)
				{
					if (_audition)
					{
						// the fragment reached the end of the file: repeat it, do not advance
						if (PlayEpochCurrent(streamEpoch))
						{
							int again;
							double from;
							lock (_lock)
							{
								again = _index;
								from = _auditionStart;
							}
							PostAtEpoch(streamEpoch, delegate
							{
								StartPlayAt(again, from);
							});
						}
					}
					else if (PlayEpochCurrent(streamEpoch))
					{
						// The epoch gate inside NextPosition makes a Stop between the check
						// above and the shuffle plan mutation win; no auto-next is posted then.
						int next = NextPosition(manual: false, epoch: streamEpoch);
						if (next >= 0)
						{
							PostAtEpoch(streamEpoch, delegate
							{
								StartPlay(next);
							});
						}
					}
				}
				else if (PlayEpochCurrent(streamEpoch))
				{
					PostAtEpoch(streamEpoch, delegate
					{
						Recover();
					});
				}
			}
			if (Player.Active && !Player.AwaitingPlay && !Player.Outcome.HasValue)
			{
				string state = Player.Status.State;
				if (state == "playing" || state == "paused")
				{
					lock (_lock)
					{
						_state = state;
						_seeking = false;
						_resumePosition = null;
					}
				}
			}
		}
	}

	/// <summary>Restore the last queue, but never while the mod helper owns the lock or when
	/// there is no saved session: a logged-out or switched account must start clean.</summary>
	void RestoreQueue()
	{
		if (_lockedOut || Api == null)
		{
			return;
		}
		if (!Api.Session.LoggedIn)
		{
			try
			{
				File.Delete(QueueFile);
			}
			catch
			{
			}
			return;
		}
		if (!File.Exists(QueueFile))
		{
			return;
		}
		try
		{
			var saved = Util.Parse<QueueSnapshot>(File.ReadAllText(QueueFile, Encoding.UTF8));
			if (saved == null || (saved.Version != 1 && saved.Version != 2) || saved.Tracks == null || saved.Tracks.Count == 0)
			{
				return;
			}
			_restoredQueueUid = saved.AccountUid ?? "";
			RestoreQueueFrom(saved);
		}
		catch
		{
			try
			{
				File.Delete(QueueFile);
			}
			catch
			{
			}
		}
	}

	/// <summary>Apply a parsed queue file. Split from RestoreQueue so the re-attach of local art
	/// (the file keeps no cover bytes) can be exercised without a session or a player.</summary>
	internal void RestoreQueueFrom(QueueSnapshot saved)
	{
		List<LocalTrack> local;
		lock (_localGate)
		{
			local = new List<LocalTrack>(_localTracks);
		}
		lock (_lock)
		{
			if (!string.IsNullOrEmpty(_restoredQueueUid) && !string.IsNullOrEmpty(_accountUid)
				&& _restoredQueueUid != _accountUid)
			{
				return;
			}
			_queueTracks.Clear();
			_queueTracks.AddRange(saved.Tracks);
			AttachLocalCovers(_queueTracks, local);
			_queueRevision++;
			_priorityNext = null;
			ResetShuffleLocked();
			_index = Math.Max(-1, Math.Min(saved.Index, _queueTracks.Count - 1));
			_currentListId = saved.ListId ?? "";
			_currentList = saved.ListName ?? "";
			_trackFirst = Math.Max(1, saved.TrackFirst);
			_state = "idle";
			_notice = "已恢复上次的播放列表";
		}
		if (Player != null && saved.Volume >= 0 && saved.Volume <= 100)
		{
			Player.SetVolume(saved.Volume);
		}
		// keep the position for the next Play press; opening the manager must not start
		// audio on its own
		_resumePosition = saved.Pos;
		lock (_lock)
		{
			_state = "paused";
			_notice = "已恢复上次的播放列表，点播放继续";
		}
		_queueSignature = QueueKey();
	}

	/// <summary>The queue file stores ids, not art ([ScriptIgnore] on Track.CoverBytes). A
	/// restored local row keeps its path and gets its cover back from the file on demand; the
	/// index row is only consulted for the art_stamp, so replacing a sidecar still invalidates
	/// the cached texture. A NetEase row never had a local path and stays untouched.</summary>
	private static void AttachLocalCovers(List<Track> tracks, List<LocalTrack> local)
	{
		if (tracks == null || local == null || local.Count == 0)
		{
			return;
		}
		var byId = new Dictionary<string, LocalTrack>(StringComparer.Ordinal);
		foreach (LocalTrack item in local)
		{
			if (item != null && !string.IsNullOrEmpty(item.Id))
			{
				byId[item.Id] = item;
			}
		}
		foreach (Track track in tracks)
		{
			if (track == null || string.IsNullOrEmpty(track.LocalPath))
			{
				continue;
			}
			if (string.IsNullOrEmpty(track.CoverStamp)
				&& byId.TryGetValue(track.Id ?? "", out LocalTrack hit))
			{
				track.CoverStamp = hit.CoverStamp ?? "";
			}
		}
	}

	string QueueKey()
	{
		lock (_lock)
		{
			int count = _queueTracks.Count;
			return _accountUid + "|" + _currentListId + "|" + _index + "|" + _queueRevision + "|" + _trackFirst + "|" + count
				+ "|" + (count == 0 ? "" : _queueTracks[0].Id + "|" + _queueTracks[count - 1].Id);
		}
	}

	void PersistQueueIfChanged()
	{
		if (_lockedOut)
		{
			return;
		}
		string key = QueueKey();
		if (key == _queueSignature)
		{
			return;
		}
		_queueSignature = key;
		SaveQueue();
	}

	void SaveQueue()
	{
		if (_lockedOut)
		{
			return;
		}
		QueueSnapshot saved;
		lock (_lock)
		{
			saved = new QueueSnapshot
			{
				AccountUid = _accountUid,
				ListId = _currentListId,
				ListName = _currentList,
				Index = _index,
				TrackFirst = _trackFirst,
				Pos = ((Player != null) ? Math.Max(0.0, Player.Status.Pos) : 0.0),
				Volume = ((Player != null) ? Player.Volume : 65),
				Tracks = new List<Track>(_queueTracks)
			};
		}
		try
		{
			Util.AtomicWrite(QueueFile, Util.Serialize(saved));
		}
		catch
		{
		}
	}

	void ClearQueue(bool deleteSaved)
	{
		lock (_lock)
		{
			_queueTracks.Clear();
			_priorityNext = null;
			ResetShuffleLocked();
			_index = -1;
			_currentList = "";
			_currentListId = "";
			_trackFirst = 1;
			_state = "idle";
		}
		_queueSignature = QueueKey();
		if (deleteSaved)
		{
			try
			{
				File.Delete(QueueFile);
			}
			catch
			{
			}
		}
	}

	private void LoadSettings()
	{
		// The game/helper may reset the shared file at launch; the plugin's own pick file is
		// written by every user choice (including while locked out) and wins at startup.
		_quality = ReadSetting("ncm_quality_pick.txt", null);
		if (!Qualities.Contains(_quality))
		{
			_quality = ReadSetting("ncm_quality.txt", "standard");
		}
		if (!Qualities.Contains(_quality))
		{
			_quality = "standard";
		}
		_searchSource = ReadSetting("ncm_search_source_pick.txt", "netease") == "kugou" ? "kugou" : "netease";
		if (!_lockedOut)
		{
			WriteSetting("ncm_quality.txt", _quality);
			// Remember our own write: leaving the stamp at MinValue made the first Snapshot
			// with the game present read the file we just wrote and treat it as an external
			// change, which could undo the pick we had just loaded.
			try
			{
				_qualityFileStamp = File.GetLastWriteTimeUtc(Path.Combine(Root, "ncm_quality.txt"));
			}
			catch
			{
			}
		}
		_order = ReadSetting("ncm_order.txt", "order");
		if (!Orders.Contains(_order))
		{
			_order = "order";
		}
		_automix = ReadSetting("ncm_automix.txt", "1") != "0";
		string lyricsPick = ReadSetting("ncm_lyrics_pick.txt", null);
		_lyricsEnabled = lyricsPick == "1"
			|| (lyricsPick != "0" && ReadSetting("ncm_lyrics_enabled.txt", "1") != "0");
		if (!_lockedOut)
		{
			WriteSetting("ncm_lyrics_enabled.txt", _lyricsEnabled ? "1" : "0");
		}
		// The online-lyric opt-in is our own choice: restore it from its pick file on every
		// start (OFF when absent) and mirror it for NeteaseClient, without writing the file.
		// Only SetOnlineLyricMatch, reached from an explicit UI toggle, writes the pick.
		_onlineLyricMatch = ReadSetting("ncm_online_lyric_pick.txt", "0") == "1";
		UiState.OnlineLyricMatch = _onlineLyricMatch;
		// the helper owns the state file when it holds the lock; never follow from here
		_smtcFollow = !_lockedOut && ReadSetting("ncm_plugin_smtc.txt", "0") == "1";
		// 1.5.4 syncs the switch with the helper through the shared stop_on_game_exit.txt: the
		// plugin's pick file holds the listener's explicit choice and wins, the shared file is
		// the fallback (absent means ON, matching the mod default).
		SyncStopOnGameExit();
		SyncTranslation();
		SyncLyricOffsets();
		int savedVolume = 65;
		if (int.TryParse(ReadSetting("ncm_volume.txt", null), NumberStyles.Integer,
			CultureInfo.InvariantCulture, out int volume))
		{
			savedVolume = Math.Max(0, Math.Min(100, volume));
		}
		lock (_lock)
		{
			Player.Volume = savedVolume;
		}
	}

	/// <summary>Resolve and mirror the 1.5.4 "stop on game exit" switch from the plugin's pick
	/// file and the helper's shared file. Called at load and again after a retry takes the lock
	/// from a helper, so the helper's own change is not reverted to the startup value. While
	/// locked out the helper owns the shared file: it is read as fallback, never written.</summary>
	private void SyncStopOnGameExit()
	{
		string stopOnGameExitPick = ReadSetting("ncm_stop_on_game_exit_pick.txt", null);
		bool value = stopOnGameExitPick == "1"
			|| (stopOnGameExitPick != "0" && ReadSetting("stop_on_game_exit.txt", "1") != "0");
		lock (_lock)
		{
			_stopOnGameExit = value;
		}
		if (!_lockedOut)
		{
			WriteSetting("stop_on_game_exit.txt", value ? "1" : "0");
		}
	}

	private string ReadSetting(string name, string fallback)
	{
		try
		{
			string text = File.ReadAllText(Path.Combine(Root, name), Encoding.ASCII).Trim();
			return (text.Length == 0) ? fallback : text;
		}
		catch
		{
			return fallback;
		}
	}

	private void WriteSetting(string name, string value)
	{
		try
		{
			Util.AtomicWrite(Path.Combine(Root, name), value);
		}
		catch
		{
		}
	}

	DateTime _devicesAt;
	List<string> _deviceRows;
	DateTime _qualityFileStamp;

	/// <summary>Verify seam: true means "the game is present, so an external ncm_quality.txt
	/// change is a player action". Production answers from the game pid.</summary>
	internal static Func<bool> SettingsGameProbe;

	bool ExternalSettingsAllowed()
	{
		Func<bool> probe = SettingsGameProbe;
		if (probe != null)
		{
			return probe();
		}
		return Player != null && Player.GameWatch.Pid > 0;
	}

	/// <summary>Audio devices change when the player plugs something in, not every 300 ms.
	/// The status bar asks on each tick, so the WinMM enumeration is cached for five seconds.</summary>
	List<string> DeviceRows()
	{
		if (DateTime.UtcNow >= _devicesAt)
		{
			List<KeyValuePair<string, string>> devices = DeviceSource != null ? DeviceSource() : WaveOut.Devices();
			_deviceRows = devices.Select(x => x.Key + "\t" + Util.Clean(x.Value)).ToList();
			_devicesAt = DateTime.UtcNow.AddSeconds(5.0);
		}
		return _deviceRows ?? new List<string>();
	}

	public UiState Snapshot()
	{
		// The game's F7 and the helper change ncm_quality.txt behind our back. While we own
		// playback the cached _quality is otherwise only set by our own SetQuality, so the
		// dock label goes stale. The file is read only when its timestamp moves: a stat per
		// tick is cheap, a read per tick is not.
		if (!_lockedOut && ExternalSettingsAllowed())
		{
			string qualityPath = Path.Combine(Root, "ncm_quality.txt");
			DateTime stamp;
			try
			{
				stamp = File.GetLastWriteTimeUtc(qualityPath);
			}
			catch
			{
				stamp = DateTime.MinValue;
			}
			if (stamp != _qualityFileStamp)
			{
				_qualityFileStamp = stamp;
				string external = Util.ReadText(qualityPath)?.Trim();
				if (!string.IsNullOrEmpty(external) && Qualities.Contains(external))
				{
					string cached;
					lock (_lock)
					{
						cached = _quality;
						_quality = external;
					}
					if (!string.Equals(cached, external, StringComparison.Ordinal))
					{
						Util.Log("quality external -> " + external + " cached=" + cached);
					}
				}
			}
		}
		// Both are declared outside the lock so SnapshotRoom can run after it: see the comment
		// at the assignment below.
		UiState obj;
		bool lockedOut;
		lock (_lock)
		{
			// SnapshotRoom runs after this lock is released and still needs to know whether the
			// helper owns playback, so the flag is copied out while it is cheap to read.
			lockedOut = _lockedOut;
			PlaybackStatus playerStatus = (Player != null) ? Player.StatusSnapshot() : null;
			double num = playerStatus == null ? 0.0 : playerStatus.Pos;
			double num2 = playerStatus == null ? 0.0 : playerStatus.Dur;
			Track track = ((_index >= 0 && _index < _queueTracks.Count) ? _queueTracks[_index] : null);
			ManiaSession maniaNow = _mania != null && (_mania.Session.Phase == "playing" || _mania.Session.Phase == "ready")
				? _mania.Session : null;
			if (num2 <= 0.0 && track != null)
			{
				num2 = track.Duration;
			}
			obj = new UiState
			{
				Account = _account,
				Notice = _notice,
				ModVersion = _dataHub != null ? _dataHub.ModVersion : "",
				ModImportStage = _dataHub != null ? _dataHub.ImportStage : "",
				ModImportPercent = _dataHub != null ? _dataHub.ImportPercent : 0,
				PreviewListId = _previewId,
				PreviewListName = _previewName,
				PlaylistTracks = new List<Track>(_previewTracks),
				GameRunning = Player != null && Player.GameWatch != null && Player.GameWatch.Pid > 0,
				GameBeat = Player != null && Player.GameWatch != null && Player.GameWatch.Beat,
				ModInstalled = _dataHub != null && _dataHub.ModInstalled,
				ModHandshaked = _dataHub != null && _dataHub.Handshaked,
				ModManagerKnown = _dataHub != null && _dataHub.ModManagerKnown,
				ModInLibrary = _dataHub != null && _dataHub.ModInLibrary,
				ModEnabled = _dataHub != null && _dataHub.ModEnabled,
				ModDeployed = _dataHub != null && _dataHub.ModDeployed,
				State = _state,
				Title = maniaNow != null && !string.IsNullOrEmpty(maniaNow.Title) ? maniaNow.Title : ((track != null) ? track.Title : ""),
				Artist = maniaNow != null && !string.IsNullOrEmpty(maniaNow.Artist) ? maniaNow.Artist : ((track != null) ? track.Artist : ""),
				Album = maniaNow != null ? "" : ((track != null) ? track.Album : ""),
				CoverUrl = maniaNow != null && !string.IsNullOrEmpty(maniaNow.CoverUrl)
					? maniaNow.CoverUrl : ((track != null) ? track.CoverUrl : ""),
				PlaylistName = _currentList,
				Quality = _quality,
				Order = _order,
				QrMatrix = _matrix,
				QrResult = _qrResult,
				Key = _key,
				Index = _index,
				Count = _queueTracks.Count,
				TrackFirst = _trackFirst,
				QueueRevision = _queueRevision,
				QueueQuery = _queueQuery,
				QueueMatchFirst = _queueMatchFirst,
				QueueMatchCount = _queueMatchCount,
				SearchSerial = _searchSerial,
				SearchKeyword = _searchKeyword,
				SearchSource = _searchSource,
				NeteaseLoggedIn = Api != null && Api.Session != null && Api.Session.LoggedIn,
				KugouQrMatrix = _kgMatrix,
				KugouQrResult = _kgQrResult,
				KugouQrNotice = _kgQrNotice,
				KugouLoginNotice = _kgLoginNotice,
				KugouAccounts = new List<KugouAccountChoice>(_kgAccounts),
				KugouRiskEventId = _kgRiskEventId,
				KugouRiskStage = _kgRiskStage,
				KugouRiskNotice = _kgRiskNotice,
				KugouRiskType = _kgRiskType,
				KugouRiskTxAppId = _kgRiskTxAppId,
				SearchState = _searchState,
				SearchMore = _searchMore,
				SearchOffset = _searchOffset,
				RadioKeyword = _radioKeyword,
				PodcastFilter = _podcastFilter,
				PodcastFilterSerial = _podcastFilterSerial,
				PodcastSerial = _podcastSerial,
				RecommendMore = _recommendMore,
				AccountLoading = _accountLoading,
				RadioState = _radioState,
				PodcastState = _podcastState,
				RadioMore = _radioMore,
				PodcastMore = _podcastMore,
				PodcastSortKey = _podcastSortKey,
				PodcastSortDesc = _podcastSortDesc,
				RadioOffset = _radioOffset,
				PodcastOffset = _podcastOffset,
				RecommendState = _recommendState,
				SmsStage = _smsStage,
				SmsNotice = _smsNotice,
				PasswordNotice = _passwordNotice,
				Pos = num,
				Duration = num2,
				Volume = ((Player != null) ? Player.Volume : 65),
				LyricsEnabled = _lyricsEnabled,
				LyricOffsetMs = (int)Math.Round(ActiveLyricOffsetLocked()),
				Position = num,
				Automix = _automix,
				StopOnGameExit = _stopOnGameExit,
				Seeking = _seeking,
				Audition = _audition,
				LyricRows = new List<LyricLine>(_lyricsRows),
				SeekReady = (Player != null && Player.Active && !Player.AwaitingPlay && num2 > 0.0 && !_seeking),
				Lists = new List<Playlist>(_lists),
				Recommended = new List<Playlist>(_recommended),
				Queue = new List<Track>(_queueTracks),
				Upcoming = UpcomingLocked(),
				SearchResults = new List<Track>(_searchResults),
				Radios = new List<RadioChannel>(_radios),
				PodcastTracks = new List<Track>(_podcastTracks),
				Source = string.IsNullOrEmpty(_currentListId) ? "" : _currentListId,
				LocalNotice = _localNotice,
				PlaybackFault = _playbackFault
			};
			lock (_localGate)
			{
				obj.LocalBusy = _localBusy;
				obj.LocalReady = _localReady;
				obj.LocalFolder = _localFolder;
				obj.LocalRoot = _localFolders.FirstOrDefault() ?? LocalDefaultFolder;
				obj.LocalSerial = _localFirst.ToString(CultureInfo.InvariantCulture);
				obj.LocalFirst = _localFirst;
				obj.LocalTotal = _localTracks.Count;
				obj.LocalQuery = _localQuery;
				obj.LocalMode = _localMode;
				obj.LocalGroup = _localGroup;
				obj.LocalIndexing = _localIndexing;
				obj.LocalPlaying = _localPlaying;
				obj.LocalFolders = new List<string>(_localFolders);
			}
			obj.LocalRows = LocalRowsView();
			obj.ResumeTitle = _resumeTitle;
			obj.ResumePos = _resumePos;
			obj.RecentRows = _recent.Take(RecentLimit).Select(x => x.Id + "\t" + x.Title + "\t" + x.Artist).ToList();
			obj.RecentMissing = new List<string>(_recentMissing);
			obj.AudioPreference = string.IsNullOrEmpty(_audioDeviceKey) ? "default" : _audioDeviceKey;
			obj.AudioOutput = _audioOutput;
			obj.AudioFallback = _audioFallback;
			obj.AudioTest = _audioTest;
			obj.AudioTestDirection = _audioTestDirection;
			obj.AudioDeviceRows = new List<string>(DeviceRows());
			obj.SpatialAudio = _spatialState;
			if (_mania != null)
			{
				obj.ManiaNotice = _mania.Notice;
				obj.ManiaQuery = _mania.Query;
				obj.ManiaRun = _mania.RunPhase;
			obj.ManiaOnlineRows = _mania.OnlineResults.Take(40)
				.Select(x => x.Id + "\t" + x.Title + "\t" + x.Artist + "\t" + x.Creator).ToList();
			obj.ManiaAuto = _mania.Session.Automatic;
				obj.ManiaRows = _mania.Visible().Take(20)
					.Select(x => x.Id + "\t" + x.Title + "\t" + x.Artist + "\t" + x.Difficulty
					+ "\t" + x.Keys + "K\t" + x.Notes).ToList();
			}
			LyricLines(num + ActiveLyricOffsetLocked() / 1000.0, out var previous, out var current, out var next, out var prefix, out var index, out var translation);
			obj.PreviousLyric = previous;
			obj.Lyric = current;
			obj.NextLyric = next;
			obj.Translation = translation;
			obj.LyricPrefix = prefix ?? "";
			obj.LyricIndex = index;
			if (maniaNow != null)
			{
				obj.LyricRows.Clear();
				obj.Lyric = "";
				obj.PreviousLyric = "";
				obj.NextLyric = "";
				obj.Translation = "";
				obj.LyricIndex = -1;
			}
			obj.SmtcFollow = _smtcFollow;
			if (_smtcFollow)
			{
				SmtcSnapshot follow = _smtcSnapshot;
				obj.SmtcTitle = follow != null && follow.HasSession ? follow.Title : "";
				obj.SmtcArtist = follow != null && follow.HasSession ? follow.Artist : "";
				obj.SmtcAlbum = follow != null && follow.HasSession ? follow.Album : "";
				obj.SmtcSource = follow != null && follow.HasSession ? follow.Source : "";
				obj.SmtcCanToggle = follow != null && follow.HasSession && follow.CanToggle;
				obj.SmtcCanPrevious = follow != null && follow.HasSession && follow.CanPrevious;
				obj.SmtcCanNext = follow != null && follow.HasSession && follow.CanNext;
				obj.SmtcCanSeek = follow != null && follow.HasSession && follow.CanSeek;
				obj.SmtcState = follow != null && follow.HasSession ? (follow.State ?? "idle") : "idle";
				obj.SmtcPosition = follow != null && follow.HasSession ? follow.Position : 0.0;
				obj.SmtcDuration = follow != null && follow.HasSession ? follow.Duration : 0.0;
				obj.SmtcCoverBytes = follow != null && follow.HasSession ? follow.CoverBytes : null;
				obj.SmtcNotice = follow != null && follow.HasSession
					? "跟随外部播放器（只读）"
					: (follow != null && !string.IsNullOrEmpty(follow.Error)
						? (SmtcErrors.Unsupported(follow.Error) ? "系统不支持 SMTC" : "无法读取 SMTC 会话")
						: "未检测到正在播放的外部播放器");
				obj.SmtcLyricStatus = SmtcLyricStatusKey(follow != null && follow.HasSession,
					follow != null && follow.HasPlayerLyric, UiState.OnlineLyricMatch, _smtcOnlineState);
			}
			if (lockedOut)
			{
				MirrorHelper(obj);
			}
		}
		// The room view is published into the room gate, and the room worker holds that gate
		// while it calls back into the engine (Queue/Cue/Notice). Taking the two in that order
		// here — engine lock, then room gate — deadlocked the UI thread against the worker and
		// froze the window. SnapshotRoom only needs _lockedOut, so it runs after the lock.
		// While locked out MirrorHelper has just mirrored the helper's room into obj.Room; the
		// plugin's own session is empty there, so it must not overwrite the mirror.
		if (!lockedOut)
		{
			obj.Room = SnapshotRoom(lockedOut);
		}
		return obj;
	}

	private void LyricLines(double position, out string previous, out string current, out string next, out string prefix, out int index, out string translation)
	{
		previous = (current = (next = (prefix = (translation = ""))));
		index = -1;
		if (!string.IsNullOrEmpty(_blocked))
		{
			// the panel shows what the game shows: the reason, not the song before it
			current = _blocked;
			return;
		}
		if (!_lyricsEnabled || (_state != "playing" && _state != "paused" && _state != "buffering") || _lyricsRows.Count == 0)
		{
			return;
		}
		int num = -1;
		for (int i = 0; i < _lyricsRows.Count && _lyricsRows[i].At <= position; i++)
		{
			num = i;
		}
		index = num;
		if (num < 0)
		{
			return;
		}
		// The stream keeps reporting "playing" while the next song loads. Without this
		// the final line stays pinned in the game overlay until the next song's first
		// line arrives. Only the last line is cut short; a long gap before the next
		// line of the same song still keeps the current line on screen.
		if (num == _lyricsRows.Count - 1 && position - _lyricsRows[num].At > 4.0)
		{
			index = -1;
			return;
		}
		LyricLine lyricLine = _lyricsRows[num];
		current = lyricLine.Text;
		translation = lyricLine.Translation;
		previous = ((num > 0) ? _lyricsRows[num - 1].Text : "");
		for (int j = num + 1; j < _lyricsRows.Count; j++)
		{
			if (!string.IsNullOrEmpty(_lyricsRows[j].Text))
			{
				next = _lyricsRows[j].Text;
				break;
			}
		}
		if (lyricLine.Words == null)
		{
			return;
		}
		StringBuilder stringBuilder = new StringBuilder();
		foreach (LyricWord word in lyricLine.Words)
		{
			if (word.At <= position)
			{
				stringBuilder.Append(word.Text);
			}
		}
		prefix = Util.Clean(stringBuilder.ToString());
	}

	public void RefreshAccount()
	{
		if (_lockedOut)
		{
			return;
		}
		long generation;
		lock (_lock)
		{
			generation = _authGeneration;
		}
		Post(delegate
		{
			RefreshAccount(initial: false, generation: generation);
		});
	}

	private void RefreshAccount(bool initial, long generation)
	{
		string accountSource;
		lock (_lock)
		{
			_accountLoading = true;
			accountSource = _searchSource;
		}
		if (accountSource == "kugou")
		{
			RefreshKugouAccount(generation);
			return;
		}
		try
		{
			AccountInfo accountInfo = AccountRefreshSource != null
				? AccountRefreshSource() as AccountInfo
				: Api.Account();
			List<Playlist> list = null;
			if (!string.IsNullOrEmpty(accountInfo.Uid))
			{
				try
				{
					list = PlaylistsRefreshSource != null
						? PlaylistsRefreshSource(accountInfo.Uid) as List<Playlist>
						: Api.Playlists(accountInfo.Uid);
				}
				catch
				{
					list = null;
				}
			}
			lock (_lock)
			{
				// The account read above is slow. A newer QR/cookie/SMS sign-in bumps the shared
				// generation while it runs; its result must not overwrite the newer account.
				if (generation != _authGeneration)
				{
					_accountLoading = false;
					return;
				}
				string account = _account;
				_account = ((!string.IsNullOrEmpty(accountInfo.Nickname)) ? accountInfo.Nickname : (string.IsNullOrEmpty(accountInfo.Uid) ? "" : "网易云账号"));
				_accountUid = accountInfo.Uid ?? "";
				if (!string.IsNullOrEmpty(_restoredQueueUid) && !string.IsNullOrEmpty(_accountUid)
					&& _restoredQueueUid != _accountUid)
				{
					_restoredQueueUid = "";
					ClearQueue(true);
				}
				_lists.Clear();
				if (list != null)
				{
					_lists.AddRange(list);
				}
				if (string.IsNullOrEmpty(accountInfo.Uid))
				{
					_notice = "请扫码登录";
				}
				else if (list == null)
				{
					_notice = "已登录，歌单读取失败，请点刷新歌单";
				}
				else
				{
					_notice = "";
				}
				if (!string.IsNullOrEmpty(account) && account != _account)
				{
					ClearQueue(true);
				}
				_accountLoading = false;
			}
		}
		catch
		{
			lock (_lock)
			{
				_accountLoading = false;
				if (generation != _authGeneration)
				{
					return;
				}
				_notice = (initial ? "已保存的登录状态不可用，请重新登录" : "无法读取网易云账号，请稍后刷新");
				if (initial || !Api.Session.LoggedIn)
				{
					_account = "";
					_accountUid = "";
					ClearQueue(true);
				}
			}
		}
	}

	void RefreshKugouAccount(long generation)
	{
		KugouCredentialSlot slot = Kugou.Device.Slot(Kugou.Lite);
		bool loggedIn = !string.IsNullOrEmpty(slot.Token) && !string.IsNullOrEmpty(slot.UserId);
		string nickname = slot.Nickname ?? "";
		if (loggedIn && string.IsNullOrEmpty(nickname))
		{
			nickname = FetchKugouNickname(slot);
		}
		List<Playlist> lists = null;
		if (loggedIn)
		{
			try
			{
				lists = KugouUserPlaylists();
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _authGeneration; }, () => RefreshAccount()))
				{
					lock (_lock)
					{
						_accountLoading = false;
					}
					return;
				}
				lists = null;
			}
		}
		lock (_lock)
		{
			if (generation != _authGeneration)
			{
				_accountLoading = false;
				return;
			}
			_account = loggedIn ? (string.IsNullOrEmpty(nickname) ? "酷狗账号" : nickname) : "";
			_accountUid = loggedIn ? slot.UserId : "";
			_lists.Clear();
			if (lists != null)
			{
				_lists.AddRange(lists);
			}
			_notice = !loggedIn ? "请先登录酷狗音乐" : (lists == null ? "已登录，歌单读取失败，请点刷新歌单" : "");
			_accountLoading = false;
		}
	}

	/// <summary>The nickname is cached in the device slot after the first profile read; older
	/// logins only stored token/userid, so fetch /user/detail once and persist it.</summary>
	string FetchKugouNickname(KugouCredentialSlot slot)
	{
		try
		{
			Dictionary<string, object> body = Kugou.UserDetail();
			Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
			string nickname = "";
			if (data != null)
			{
				nickname = Util.Clean(Util.Str(data, "nickname", ""));
				if (string.IsNullOrEmpty(nickname))
				{
					nickname = Util.Clean(Util.Str(data, "user_name", Util.Str(data, "username", "")));
				}
			}
			if (!string.IsNullOrEmpty(nickname))
			{
				slot.Nickname = nickname;
				Kugou.Device.Save(Kugou.DevicePath);
				return nickname;
			}
		}
		catch
		{
		}
		return "";
	}

	public void BeginQrLogin()
	{
		if (_lockedOut)
		{
			return;
		}
		long generation;
		lock (_lock)
		{
			generation = ++_authGeneration;
			_key = "";
			_matrix = "";
			_qrResult = "";
			_notice = "正在获取网易云二维码…";
		}
		Post(delegate
		{
			try
			{
				string text = Api.Qr();
				Dictionary<string, string> values = new Dictionary<string, string> { { "codekey", text } };
				string matrix = QrCode.MakeMatrix("https://music.163.com/login" + HttpJson.Query(values));
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_key = text;
					_matrix = matrix;
					_qrResult = "";
					_notice = "请用网易云音乐 App 扫码";
					_qrExpires = Now() + 180.0;
					_nextScan = Now() + 2.0;
				}
			}
			catch (QrVerificationRequired qrVerificationRequired)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_key = "";
					_matrix = "";
					_qrResult = "verification";
					_notice = qrVerificationRequired.Message;
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_key = "";
					_matrix = "";
					_notice = "暂时无法获取网易云二维码，请稍后重试（" + ex.Message + "）";
				}
			}
		});
	}

	public void CancelLogin()
	{
		lock (_lock)
		{
			_authGeneration++;
			_key = "";
			_matrix = "";
			_qrResult = "";
			_notice = "";
		}
	}

	private void PollLogin()
	{
		string key;
		long generation;
		lock (_lock)
		{
			key = _key;
			generation = _authGeneration;
			double nextScan = _nextScan;
			double qrExpires = _qrExpires;
			if (string.IsNullOrEmpty(key) || Now() < nextScan)
			{
				return;
			}
			if (Now() >= qrExpires)
			{
				_authGeneration++;
				_key = "";
				_matrix = "";
				_notice = "二维码已过期，请重新登录";
				return;
			}
			_nextScan = Now() + 3.0;
		}
		Post(delegate
		{
			ScanLogin(key, generation);
		});
	}

	private void ScanLogin(string key, long generation)
	{
		try
		{
			object obj = QrScanSource != null ? QrScanSource(key) : Api.Scan(key);
			// The request may have been refreshed or cancelled while the network call was in
			// flight. Nothing from this callback may then touch the newer QR's state.
			lock (_lock)
			{
				if (generation != _authGeneration)
				{
					return;
				}
			}
			if (obj is QrLoginCookies || (obj is int && (int)obj == 803))
			{
				QrLoginCookies qr = obj as QrLoginCookies;
				if (qr != null)
				{
					// Same publishing order as CookieLogin: build a fresh session, validate,
					// re-check the generation, then save and accept. Nothing from the poll may
					// touch Api.Session or ncm_session.json before that re-check.
					Session candidate = new Session(Path.Combine(Root, "ncm_session.json"));
					candidate.ReplaceCookies(new Dictionary<string, string>());
					candidate.ReplaceCookies(qr.Cookies);
					if (!candidate.Cookies.ContainsKey("MUSIC_U"))
					{
						lock (_lock)
						{
							if (generation == _authGeneration)
							{
								_key = "";
								_matrix = "";
								_notice = "扫码已确认，但网易云未返回登录凭证";
							}
						}
						return;
					}
					NeteaseClient client = new NeteaseClient(candidate);
					AccountInfo accountInfo = AccountRefreshSource != null
						? AccountRefreshSource() as AccountInfo
						: client.Account();
					if (accountInfo == null || string.IsNullOrEmpty(accountInfo.Uid))
					{
						lock (_lock)
						{
							if (generation == _authGeneration)
							{
								_key = "";
								_matrix = "";
								_notice = "扫码已确认，但网易云未返回登录凭证";
							}
						}
						return;
					}
					List<Playlist> lists = null;
					try
					{
						lists = PlaylistsRefreshSource != null
							? PlaylistsRefreshSource(accountInfo.Uid) as List<Playlist>
							: client.Playlists(accountInfo.Uid);
					}
					catch
					{
					}
					lock (_lock)
					{
						if (generation != _authGeneration)
						{
							return;
						}
					}
					if (!AcceptSession(generation, candidate, accountInfo, lists))
					{
						return;
					}
				}
				else
				{
					// The QrScanSource seam yields a bare 803 with no cookies; its refresh path
					// already re-checks the generation and is kept for those callers.
					RefreshAccount(initial: false, generation: generation);
				}
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_key = "";
					_matrix = "";
					_qrResult = "success";
					_notice = "扫码登录成功，歌单已更新";
					return;
				}
			}
			if (obj is int && (int)obj == 801)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_notice = "请用网易云音乐 App 扫码";
					return;
				}
			}
			if (obj is int && (int)obj == 802)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_notice = "已扫码，请在手机上确认";
					return;
				}
			}
			if (obj is int && (int)obj == 800)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_key = "";
					_matrix = "";
					_notice = "二维码已过期，请重新登录";
					return;
				}
			}
			if (string.Equals(obj as string, "missing_cookie"))
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_key = "";
					_matrix = "";
					_notice = "扫码已确认，但网易云未返回登录凭证";
					return;
				}
			}
			lock (_lock)
			{
				if (generation != _authGeneration)
				{
					return;
				}
				_key = "";
				_matrix = "";
				_notice = "网易云登录未通过（状态 " + obj?.ToString() + "）";
			}
		}
		catch (QrVerificationRequired qrVerificationRequired)
		{
			lock (_lock)
			{
				if (generation != _authGeneration)
				{
					return;
				}
				_key = "";
				_matrix = "";
				_qrResult = "verification";
				_notice = qrVerificationRequired.Message;
			}
		}
		catch (Exception ex)
		{
			lock (_lock)
			{
				if (generation != _authGeneration)
				{
					return;
				}
				_notice = "暂时无法查询扫码状态：" + ex.Message;
			}
		}
	}

	public void CookieLogin(string raw)
	{
		if (_lockedOut)
		{
			return;
		}
		raw = (raw ?? "").Trim();
		if (raw.StartsWith("cookie:", StringComparison.OrdinalIgnoreCase))
		{
			raw = raw.Substring(7).Trim();
		}
		if (raw.Length == 0 || raw.Length > 8192 || raw.Any((char ch) => ch < ' ' || ch > '~'))
		{
			lock (_lock)
			{
				_cookieNotice = "Cookie 格式不正确";
				return;
			}
		}
		Session candidate = new Session(Path.Combine(Root, "ncm_session.json"));
		candidate.ReplaceCookies(new Dictionary<string, string>());
		candidate.SetCookie(raw);
		Dictionary<string, string> dictionary = new Dictionary<string, string>();
		string[] array = new string[3] { "MUSIC_U", "__csrf", "NMTID" };
		foreach (string key in array)
		{
			if (candidate.Cookies.TryGetValue(key, out var value))
			{
				dictionary[key] = value;
			}
		}
		if (!dictionary.ContainsKey("MUSIC_U"))
		{
			lock (_lock)
			{
				_cookieNotice = "缺少 MUSIC_U，请复制完整的请求 Cookie";
				return;
			}
		}
		candidate.ReplaceCookies(dictionary);
		long generation;
		lock (_lock)
		{
			generation = ++_authGeneration;
			_cookieNotice = "正在验证 Cookie…";
		}
		Post(delegate
		{
			try
			{
				AccountInfo accountInfo;
				List<Playlist> lists = null;
				if (CookieAccountSource != null)
				{
					accountInfo = CookieAccountSource(raw) as AccountInfo;
				}
				else
				{
					NeteaseClient neteaseClient = new NeteaseClient(candidate);
					accountInfo = neteaseClient.Account();
					if (!string.IsNullOrEmpty(accountInfo.Uid))
					{
						try
						{
							lists = neteaseClient.Playlists(accountInfo.Uid);
						}
						catch
						{
						}
					}
				}
				if (accountInfo == null || string.IsNullOrEmpty(accountInfo.Uid))
				{
					throw new ApiException("account required");
				}
				lock (_lock)
				{
					// Checked again after the network work: a newer cookie/SMS login invalidates
					// this callback, so neither its saved session nor its account may be published.
					if (generation != _authGeneration)
					{
						return;
					}
				}
				if (!AcceptSession(generation, candidate, accountInfo, lists))
				{
					return;
				}
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_cookieNotice = "登录成功";
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_cookieNotice = "Cookie 验证失败，原登录状态已保留（" + ex.Message + "）";
				}
			}
		});
	}

	public void NeteasePasswordLogin(string account, string password)
	{
		if (_lockedOut)
		{
			return;
		}
		string name = (account ?? "").Trim();
		if (name.Length == 0 || string.IsNullOrEmpty(password))
		{
			lock (_lock)
			{
				_passwordNotice = "请先输入账号和密码";
			}
			return;
		}
		Session candidate = new Session(Path.Combine(Root, "ncm_session.json"));
		candidate.ReplaceCookies(new Dictionary<string, string>());
		long generation;
		lock (_lock)
		{
			generation = ++_authGeneration;
			_passwordNotice = "正在登录…";
		}
		Post(delegate
		{
			try
			{
				NeteaseClient client = new NeteaseClient(candidate);
				client.PasswordLogin(candidate, name, password);
				AccountInfo accountInfo = client.Account();
				if (accountInfo == null || string.IsNullOrEmpty(accountInfo.Uid))
				{
					throw new ApiException("account required");
				}
				List<Playlist> lists = null;
				try
				{
					lists = client.Playlists(accountInfo.Uid);
				}
				catch
				{
				}
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
				}
				if (!AcceptSession(generation, candidate, accountInfo, lists))
				{
					return;
				}
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_passwordNotice = "登录成功";
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_passwordNotice = ex.Message;
				}
			}
		});
	}

	/// <summary>Save and publish a login candidate only while its generation is still the
	/// current auth request. The generation check, session file write and account/list switch
	/// all happen under _lock, so a newer QR/cookie/SMS login cannot interleave between the
	/// check and publish and then be overwritten by this older callback. Returns false when the
	/// request was superseded, leaving the saved session, account and notice untouched.</summary>
	private bool AcceptSession(long generation, Session session, AccountInfo account, List<Playlist> lists)
	{
		lock (_lock)
		{
			if (generation != _authGeneration)
			{
				return false;
			}
			session.Save();
			string account2 = _account;
			Api.Session = session;
			_account = (string.IsNullOrEmpty(account.Nickname) ? "网易云账号" : account.Nickname);
			_accountUid = account.Uid ?? "";
			_restoredQueueUid = "";
			_lists.Clear();
			if (lists != null)
			{
				_lists.AddRange(lists);
			}
			_key = "";
			_matrix = "";
			_qrResult = "success";
			_notice = ((lists == null) ? "已登录，歌单读取失败，请刷新" : "登录成功");
			if (!string.IsNullOrEmpty(account2) && account2 != _account)
			{
				Player.Close();
				ClearQueue(true);
			}
			return true;
		}
	}

	public void OpenPlaylist(Playlist playlist)
	{
		LoadPlaylist(playlist, play: true);
	}

	/// <summary>Fetch a playlist for browsing only. The live queue and the song are untouched.</summary>
	public void PreviewPlaylist(Playlist playlist)
	{
		if (_lockedOut)
		{
			return;
		}
		if (playlist == null)
		{
			return;
		}
		lock (_lock)
		{
			_previewId = playlist.Id;
			_previewName = playlist.Name;
			_previewTracks.Clear();
			_notice = "正在读取歌单…";
		}
		string id = playlist.Id;
		string previewSource = _searchSource;
		Post(delegate
		{
			try
			{
				List<Track> list = previewSource == "kugou" ? KugouPlaylistTracks(id) : Api.Tracks(id);
				lock (_lock)
				{
					if (_previewId != id)
					{
						return;
					}
					_previewTracks.Clear();
					_previewTracks.AddRange(list);
					_notice = list.Count == 0 ? "歌单中没有歌曲" : "";
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return _previewId == id; }, () => PreviewPlaylist(playlist)))
				{
					return;
				}
				lock (_lock)
				{
					if (_previewId != id)
					{
						return;
					}
					_notice = "歌单读取失败：" + ex.Message;
				}
			}
		});
	}

	/// <summary>Replace the playlist with the one being browsed and start from its first song.</summary>
	public void PlayPreview()
	{
		List<Track> copy;
		int epoch;
		lock (_lock)
		{
			if (_previewTracks.Count == 0)
			{
				return;
			}
			copy = _previewTracks.Where(t => t != null
				&& !string.IsNullOrEmpty(t.Title) && !string.IsNullOrEmpty(t.Artist)).ToList();
			if (copy.Count == 0)
			{
				_notice = "歌单中没有可播放的歌曲";
				return;
			}
			epoch = BeginPlayIntent();
			_queueTracks.Clear();
			_queueTracks.AddRange(copy);
			_queueRevision++;
			_priorityNext = null;
			ResetShuffleLocked();
			_currentList = _previewName;
			_currentListId = _previewId;
			_index = -1;
			_trackFirst = 1;
			_state = "idle";
			_notice = "";
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			StartPlay(0);
		});
	}

	/// <summary>Append the clicked playlist row to the queue that is already playing and start it.
	/// A single row click must not throw away the listener's queue; only 全部播放 (PlayPreview)
	/// replaces the whole queue with the browsed list.</summary>
	public void PlayPreviewTrack(Track track)
	{
		if (_lockedOut)
		{
			return;
		}
		if (track == null)
		{
			return;
		}
		int epoch = BeginPlayIntent();
		int at;
		lock (_lock)
		{
			at = _queueTracks.Count;
			_queueTracks.Add(track);
			_queueRevision++;
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			StartPlay(at);
		});
	}

	public void AddTrackToQueue(Track track)
	{
		if (_lockedOut)
		{
			return;
		}
		if (track == null)
		{
			return;
		}
		lock (_lock)
		{
			_queueTracks.Add(track);
			_queueRevision++;
			_notice = "已加入播放列表";
		}
	}

	/// <summary>Insert a browsed track right after the song playing and make it the next one.</summary>
	public void PlayNextTrack(Track track)
	{
		if (_lockedOut)
		{
			return;
		}
		if (track == null)
		{
			return;
		}
		lock (_lock)
		{
			int at = Math.Min(_queueTracks.Count, Math.Max(0, _index + 1));
			_queueTracks.Insert(at, track);
			ShiftShuffleHistoryLocked(at);
			_priorityNext = at;
			_queueRevision++;
			_notice = "已设为下一首：最近一次选择优先，随机模式也先播这首，播完恢复原播放模式";
		}
		// The insert moves every row from _index + 1 on down one: a prefetch armed for the old
		// next row still carries that row's index/id and would crossfade into it at EOF. Cancel it
		// outside _lock, since CancelNext can join the prefetch reader.
		ResetMix();
	}

	void LoadPlaylist(Playlist playlist, bool play)
	{
		if (_lockedOut)
		{
			return;
		}
		if (playlist == null)
		{
			return;
		}
		string playlistSource = _searchSource;
		int epoch = BeginPlayIntent();
		if (!play)
		{
			// browsing another playlist replaces the queue: stop what the old queue was playing.
			// The close is serialized with Player.Start/Stop under _playGate and only runs while
			// this browse intent is still current, so it cannot close a newer play's stream.
			lock (_playGate)
			{
				if (PlayEpochCurrent(epoch) && Player != null)
				{
					try
					{
						Player.Close();
					}
					catch
					{
					}
				}
			}
		}
		lock (_lock)
		{
			// A newer play or Stop may have bumped the epoch before this browse/play load got
			// here: abort silently instead of clearing a queue another intent owns.
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			_currentList = playlist.Name;
			_currentListId = playlist.Id;
			_trackFirst = 1;
			_state = "loading";
			_notice = "正在读取歌单…";
			_queueTracks.Clear();
			_priorityNext = null;
			ResetShuffleLocked();
			_index = -1;
			_lyricsRows.Clear();
			_lyricSource = "";
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				try
				{
					List<Track> list = playlistSource == "kugou" ? KugouPlaylistTracks(playlist.Id) : Api.Tracks(playlist.Id);
					if (!PlayEpochCurrent(epoch))
					{
						return;
					}
					lock (_lock)
					{
						// A Stop or newer play may land between the outer check and this lock:
						// a stale intent (play or browse) must not replace the queue another
						// intent owns.
						if (!PlayEpochCurrent(epoch))
						{
							return;
						}
						_queueTracks.Clear();
						_queueTracks.AddRange(list);
						_queueRevision++;
						_priorityNext = null;
						ResetShuffleLocked();
						_index = -1;
						_state = "idle";
						_notice = list.Count == 0 ? "歌单中没有歌曲"
							: play ? "" : "已读取歌单，选择歌曲播放";
					}
					if (play && list.Count > 0)
					{
						StartPlay(0);
					}
				}
				catch (Exception ex)
				{
					lock (_lock)
					{
						if (PlayEpochCurrent(epoch))
						{
							_state = "idle";
						}
					}
					if (HandleKugouRisk(ex, () => PlayEpochCurrent(epoch), () => LoadPlaylist(playlist, play)))
					{
						return;
					}
					lock (_lock)
					{
						if (PlayEpochCurrent(epoch))
						{
							_notice = "歌单读取失败，请重新选择（" + ex.Message + "）";
						}
					}
				}
			});
		});
	}

	KugouClient Kugou
	{
		get
		{
			lock (_lock)
			{
				return _kugou ?? (_kugou = new KugouClient(null, true, Path.Combine(Root, "kg_device.json")));
			}
		}
	}

	internal static bool IsKugouTrack(Track track)
	{
		return track != null && string.Equals(track.Source, "kugou", StringComparison.Ordinal);
	}

	/// <summary>Kugou stream URL for the anonymous free-listen path: album_audio_id=0 and
	/// free_part=1 (a real album_audio_id triggers the 35104 paywall). Only *.kugou.com CDN
	/// hosts are accepted, mirroring the NetEase host guard in NeteaseClient.Stream.</summary>
	static string[] KugouQualityChain(string quality)
	{
		switch (quality)
		{
			case "hires":
				return new[] { "high", "flac", "320", "128" };
			case "lossless":
				return new[] { "flac", "320", "128" };
			case "exhigh":
			case "higher":
				return new[] { "320", "128" };
			default:
				return new[] { "128" };
		}
	}

	/// <summary>Per-quality resource hashes from /privilege/lite (relate_goods); an empty
	/// map falls back to the track's own hash.</summary>
	Dictionary<string, string> KugouQualityHashes(string hash)
	{
		var map = new Dictionary<string, string>(StringComparer.Ordinal);
		try
		{
			Dictionary<string, object> body = Kugou.PrivilegeLite(hash, 0);
			List<object> data = Util.List(body.ContainsKey("data") ? body["data"] : null);
			Dictionary<string, object> item = data.Count > 0 ? Util.Obj(data[0]) : null;
			if (item == null)
			{
				return map;
			}
			foreach (object entry in Util.List(item.ContainsKey("relate_goods") ? item["relate_goods"] : null))
			{
				Dictionary<string, object> good = Util.Obj(entry);
				if (good == null)
				{
					continue;
				}
				string quality = Util.Str(good, "quality", "");
				string candidate = Util.Str(good, "hash", "");
				if (quality.Length > 0 && candidate.Length > 0 && !map.ContainsKey(quality))
				{
					map[quality] = candidate.ToLowerInvariant();
				}
			}
		}
		catch
		{
		}
		return map;
	}

	string KugouStream(Track track, string quality)
	{
		string[] chain = KugouQualityChain(quality);
		Dictionary<string, string> hashes = null;
		KugouCredentialSlot slot = null;
		try
		{
			slot = Kugou.Device.Slot(Kugou.Lite);
		}
		catch
		{
		}
		bool loggedIn = slot != null && !string.IsNullOrEmpty(slot.Token) && !string.IsNullOrEmpty(slot.UserId);
		foreach (string kugouQuality in chain)
		{
			if (kugouQuality != "128" && hashes == null)
			{
				hashes = KugouQualityHashes(track.Id);
			}
			string hash = track.Id;
			if (hashes != null && hashes.TryGetValue(kugouQuality, out string mapped) && mapped.Length > 0)
			{
				hash = mapped;
			}
			// Plain path first: anonymous free-listen, and with a signed-in account it serves
			// 320/flac/high directly (the response bitRate/extName reflect the real file).
			try
			{
				string url = KugouUrlFromBody(Kugou.SongUrl(hash, 0, 0, kugouQuality, true));
				if (url != null)
				{
					return url;
				}
			}
			catch
			{
			}
			if (!loggedIn)
			{
				continue;
			}
			// Signed-in auth chain (user_verify -> song/auth -> song/url/auth): the concept
			// client's full 128 kbps stream for songs the plain URL call refuses. Higher tiers
			// answer status 2 for non-VIP accounts, so a failure here falls through the chain.
			try
			{
				string auth = slot.Auth ?? "";
				if (string.IsNullOrEmpty(auth))
				{
					Kugou.UserVerify();
					auth = slot.Auth ?? "";
				}
				if (string.IsNullOrEmpty(auth))
				{
					continue;
				}
				string url = KugouStreamAuth(hash, auth, kugouQuality, out bool authInvalid);
				if (url == null && authInvalid)
				{
					// The cached auth may be stale: fetch a fresh one once and retry.
					Kugou.UserVerify();
					auth = slot.Auth ?? "";
					if (!string.IsNullOrEmpty(auth))
					{
						url = KugouStreamAuth(hash, auth, kugouQuality, out _);
					}
				}
				if (url != null)
				{
					return url;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	string KugouStreamAuth(string hash, string userAuth, string quality, out bool authInvalid)
	{
		authInvalid = false;
		try
		{
			Dictionary<string, object> authBody = Kugou.SongAuth(hash, 0, userAuth);
			Dictionary<string, object> data = Util.Obj(authBody.ContainsKey("data") ? authBody["data"] : null);
			string songAuth = data == null ? "" : Util.Str(data, "auth", "");
			long openTime = data == null ? 0L : Util.Long(data, "open_time", 0L);
			if (string.IsNullOrEmpty(songAuth) || openTime <= 0L)
			{
				authInvalid = true;
				return null;
			}
			return KugouUrlFromBody(Kugou.SongUrlAuth(hash, 0, songAuth, openTime, quality));
		}
		catch (KugouApiException)
		{
			authInvalid = true;
			return null;
		}
		catch
		{
			return null;
		}
	}

	/// <summary>First playable URL from a Kugou url response, restricted to *.kugou.com CDN hosts.</summary>
	static string KugouUrlFromBody(Dictionary<string, object> body)
	{
		List<object> urls = Util.List(body != null && body.ContainsKey("url") ? body["url"] : null);
		string url = urls.Count > 0 ? Convert.ToString(urls[0], CultureInfo.InvariantCulture) ?? "" : "";
		if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri))
		{
			return null;
		}
		if (uri.Scheme != "http" && uri.Scheme != "https")
		{
			return null;
		}
		if (!string.IsNullOrEmpty(uri.UserInfo))
		{
			return null;
		}
		string host = uri.Host;
		if (host != "kugou.com" && !host.EndsWith(".kugou.com", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		return url;
	}

	const int KugouSearchPageSize = 25;

	BrowsePage<Track> KugouSearchPage(string keyword, int offset)
	{
		int pageNumber = Math.Max(0, offset) / KugouSearchPageSize + 1;
		Dictionary<string, object> body = Kugou.SearchSongs(keyword, pageNumber, KugouSearchPageSize);
		Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		List<object> rows = Util.List(data != null && data.ContainsKey("lists") ? data["lists"] : null);
		var page = new BrowsePage<Track>();
		foreach (object item in rows)
		{
			Dictionary<string, object> row = Util.Obj(item);
			if (row == null)
			{
				continue;
			}
			string hash = Util.Str(row, "FileHash", "").ToLowerInvariant();
			string title = Util.Clean(Util.Str(row, "SongName", Util.Str(row, "OriSongName", "")));
			if (hash.Length == 0 || title.Length == 0)
			{
				continue;
			}
			string cover = Util.Str(row, "Image", "");
			if (!string.IsNullOrEmpty(cover))
			{
				cover = cover.Replace("{size}", "480");
			}
			page.Rows.Add(new Track
			{
				Id = hash,
				Title = title,
				Artist = Util.Clean(Util.Str(row, "SingerName", "")),
				Album = Util.Clean(Util.Str(row, "AlbumName", "")),
				Duration = Util.Double(row, "Duration", 0.0),
				CoverUrl = cover,
				Source = "kugou"
			});
		}
		page.Offset = Math.Max(0, offset) + rows.Count;
		long total = Util.Long(data, "total", 0L);
		page.More = page.Rows.Count > 0 && (total > 0 ? page.Offset < total : rows.Count >= KugouSearchPageSize);
		return page;
	}

	// The special_recommend endpoint ignores pagesize and always returns 40 rows per page
	// (has_next marks whether another page exists); the page size below must match that.
	const int KugouTopPageSize = 40;

	BrowsePage<Playlist> KugouTopPlaylistsPage(int offset, HashSet<string> exclude)
	{
		int pageNumber = Math.Max(0, offset) / KugouTopPageSize + 1;
		Dictionary<string, object> body = Kugou.TopPlaylists(pageNumber, KugouTopPageSize);
		Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		List<object> rows = Util.List(data != null && data.ContainsKey("special_list") ? data["special_list"] : null);
		var page = new BrowsePage<Playlist>();
		foreach (object item in rows)
		{
			Dictionary<string, object> row = Util.Obj(item);
			if (row == null)
			{
				continue;
			}
			string id = Util.Str(row, "global_collection_id", "");
			string name = Util.Clean(Util.Str(row, "specialname", ""));
			if (id.Length == 0 || name.Length == 0 || (exclude != null && exclude.Contains(id)))
			{
				continue;
			}
			page.Rows.Add(new Playlist
			{
				Id = id,
				Name = name.Length > 120 ? name.Substring(0, 120) : name,
				CoverUrl = Util.Str(row, "imgurl", "").Replace("{size}", "480")
			});
			if (exclude != null)
			{
				exclude.Add(id);
			}
		}
		page.Offset = Math.Max(0, offset) + rows.Count;
		page.More = Util.Bool(data, "has_next", rows.Count >= KugouTopPageSize) && page.Rows.Count > 0;
		return page;
	}

	List<Track> KugouPlaylistTracks(string id)
	{
		var tracks = new List<Track>();
		for (int page = 1; page <= 4; page++)
		{
			Dictionary<string, object> body = Kugou.PlaylistTracks(id, page, 300);
			Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
			List<object> rows = Util.List(data != null && data.ContainsKey("songs") ? data["songs"] : null);
			if (rows.Count == 0)
			{
				break;
			}
			foreach (object item in rows)
			{
				Dictionary<string, object> row = Util.Obj(item);
				if (row == null)
				{
					continue;
				}
				string hash = Util.Str(row, "hash", "").ToLowerInvariant();
				if (hash.Length == 0)
				{
					continue;
				}
				// Playlist rows carry "artist - title" in name; split like the reference client.
				string full = Util.Clean(Util.Str(row, "name", ""));
				string title = full;
				string artist = "";
				int split = full.IndexOf(" - ", StringComparison.Ordinal);
				if (split > 0)
				{
					artist = full.Substring(0, split).Trim();
					title = full.Substring(split + 3).Trim();
				}
				Dictionary<string, object> album = Util.Obj(row.ContainsKey("albuminfo") ? row["albuminfo"] : null);
				string cover = Util.Str(row, "cover", "");
				if (!string.IsNullOrEmpty(cover))
				{
					cover = cover.Replace("{size}", "480");
				}
				tracks.Add(new Track
				{
					Id = hash,
					Title = title,
					Artist = artist,
					Album = album == null ? "" : Util.Clean(Util.Str(album, "name", "")),
					Duration = Util.Double(row, "timelen", 0.0) / 1000.0,
					CoverUrl = cover,
					Source = "kugou"
				});
			}
			if (rows.Count < 300)
			{
				break;
			}
		}
		return tracks;
	}

	List<Track> KugouEverydayTracks()
	{
		Dictionary<string, object> body = Kugou.EverydayRecommend();
		Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		List<object> rows = Util.List(data != null && data.ContainsKey("song_list") ? data["song_list"] : null);
		var tracks = new List<Track>();
		foreach (object item in rows)
		{
			Dictionary<string, object> row = Util.Obj(item);
			if (row == null)
			{
				continue;
			}
			string hash = Util.Str(row, "hash", "").ToLowerInvariant();
			if (hash.Length == 0)
			{
				continue;
			}
			string cover = Util.Str(row, "sizable_cover", Util.Str(row, "cover", ""));
			if (!string.IsNullOrEmpty(cover))
			{
				cover = cover.Replace("{size}", "480");
			}
			double duration = Util.Double(row, "time_length", 0.0);
			if (duration <= 0.0)
			{
				duration = Util.Double(row, "timelen", 0.0) / 1000.0;
			}
			tracks.Add(new Track
			{
				Id = hash,
				Title = Util.Clean(Util.Str(row, "ori_audio_name", Util.Str(row, "audio_name", ""))),
				Artist = Util.Clean(Util.Str(row, "author_name", "")),
				Album = Util.Clean(Util.Str(row, "album_name", "")),
				Duration = duration,
				CoverUrl = cover,
				Source = "kugou"
			});
		}
		return tracks;
	}

	/// <summary>Joins module/audio.js rows (hash variants, audio_name, timelength) with the
	/// kmr/v2/audio detail rows (songname, author, album, cover) by audio_id.</summary>
	internal static Dictionary<string, Track> ParseKugouAudioMetadata(Dictionary<string, object> infoBody, Dictionary<string, object> detailBody)
	{
		var result = new Dictionary<string, Track>(StringComparer.Ordinal);
		var details = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
		foreach (object item in Util.List(detailBody != null && detailBody.ContainsKey("data") ? detailBody["data"] : null))
		{
			Dictionary<string, object> row = Util.Obj(item);
			Dictionary<string, object> baseInfo = row == null ? null : Util.Obj(row.ContainsKey("base") ? row["base"] : null);
			string audioId = baseInfo == null ? "" : Util.Str(baseInfo, "album_audio_id", "");
			if (audioId.Length > 0 && !details.ContainsKey(audioId))
			{
				details[audioId] = row;
			}
		}
		string[] variantFields = { "hash", "hash_128", "hash_320", "hash_flac", "hash_high", "hash_ape", "hash_super" };
		foreach (object item in Util.List(infoBody != null && infoBody.ContainsKey("data") ? infoBody["data"] : null))
		{
			Dictionary<string, object> row = Util.Obj(item);
			if (row == null)
			{
				continue;
			}
			string audioId = Util.Str(row, "audio_id", "");
			Dictionary<string, object> detail = null;
			if (audioId.Length > 0)
			{
				details.TryGetValue(audioId, out detail);
			}
			Dictionary<string, object> baseInfo = detail == null ? null : Util.Obj(detail.ContainsKey("base") ? detail["base"] : null);
			Dictionary<string, object> albumInfo = detail == null ? null : Util.Obj(detail.ContainsKey("album_info") ? detail["album_info"] : null);
			string title = baseInfo == null ? "" : Util.Clean(Util.Str(baseInfo, "songname", ""));
			string artist = baseInfo == null ? "" : Util.Clean(Util.Str(baseInfo, "author_name", ""));
			string album = baseInfo == null ? "" : Util.Clean(Util.Str(baseInfo, "album_name", ""));
			string cover = albumInfo == null ? "" : Util.Str(albumInfo, "cover", "");
			if (cover.Length > 0)
			{
				cover = cover.Replace("{size}", "480");
			}
			if (title.Length == 0 || artist.Length == 0)
			{
				string full = Util.Clean(Util.Str(row, "audio_name", ""));
				int split = full.IndexOf(" - ", StringComparison.Ordinal);
				if (split > 0)
				{
					if (artist.Length == 0)
					{
						artist = full.Substring(0, split).Trim();
					}
					if (title.Length == 0)
					{
						title = full.Substring(split + 3).Trim();
					}
				}
				else if (title.Length == 0)
				{
					title = full;
				}
			}
			double duration = Util.Double(row, "timelength", 0.0) / 1000.0;
			foreach (string field in variantFields)
			{
				string hash = Util.Str(row, field, "").ToLowerInvariant();
				if (hash.Length == 0 || result.ContainsKey(hash))
				{
					continue;
				}
				result[hash] = new Track
				{
					Id = hash,
					Title = title,
					Artist = artist,
					Album = album,
					Duration = duration,
					CoverUrl = cover,
					Source = "kugou"
				};
			}
		}
		return result;
	}

	Dictionary<string, Track> KugouTrackNames(IEnumerable<string> hashes)
	{
		var wanted = new List<string>();
		if (hashes != null)
		{
			foreach (string hash in hashes)
			{
				if (!string.IsNullOrEmpty(hash) && !wanted.Contains(hash))
				{
					wanted.Add(hash);
				}
			}
		}
		var result = new Dictionary<string, Track>(StringComparer.Ordinal);
		if (wanted.Count == 0)
		{
			return result;
		}
		Dictionary<string, object> info = Kugou.AudioInfo(wanted);
		var audioIds = new List<string>();
		foreach (object item in Util.List(info != null && info.ContainsKey("data") ? info["data"] : null))
		{
			Dictionary<string, object> row = Util.Obj(item);
			string audioId = row == null ? "" : Util.Str(row, "audio_id", "");
			if (audioId.Length > 0 && !audioIds.Contains(audioId))
			{
				audioIds.Add(audioId);
			}
		}
		Dictionary<string, object> detail = audioIds.Count > 0 ? Kugou.AudioDetail(audioIds) : null;
		Dictionary<string, Track> parsed = ParseKugouAudioMetadata(info, detail);
		foreach (string hash in wanted)
		{
			if (parsed.TryGetValue(hash.ToLowerInvariant(), out Track found) && found != null)
			{
				found.Id = hash;
				result[hash] = found;
			}
		}
		return result;
	}

	internal static List<Track> ParseKugouFmTracks(Dictionary<string, object> body)
	{
		var tracks = new List<Track>();
		Dictionary<string, object> data = Util.Obj(body != null && body.ContainsKey("data") ? body["data"] : null);
		foreach (object item in Util.List(data != null && data.ContainsKey("song_list") ? data["song_list"] : null))
		{
			Dictionary<string, object> row = Util.Obj(item);
			if (row == null)
			{
				continue;
			}
			string hash = Util.Str(row, "hash", "").ToLowerInvariant();
			if (hash.Length == 0)
			{
				continue;
			}
			string cover = Util.Str(row, "sizable_cover", Util.Str(row, "cover", ""));
			if (cover.Length > 0)
			{
				cover = cover.Replace("{size}", "480");
			}
			double duration = Util.Double(row, "time_length", 0.0);
			if (duration <= 0.0)
			{
				duration = Util.Double(row, "timelen", 0.0) / 1000.0;
			}
			tracks.Add(new Track
			{
				Id = hash,
				Title = Util.Clean(Util.Str(row, "songname", Util.Str(row, "ori_audio_name", ""))),
				Artist = Util.Clean(Util.Str(row, "author_name", "")),
				Album = Util.Clean(Util.Str(row, "album_name", "")),
				Duration = duration,
				CoverUrl = cover,
				Source = "kugou"
			});
		}
		return tracks;
	}

	List<Track> KugouFmTracks(bool first, string lastHash = "", long playTimeSec = 0)
	{
		Dictionary<string, object> body = Kugou.PersonalFm(first ? "login" : "play", "normal", lastHash ?? "", 0L, Math.Max(0L, playTimeSec), 0L);
		return ParseKugouFmTracks(body);
	}

	List<Playlist> KugouUserPlaylists()
	{
		try
		{
			const int pageSize = 50;
			var rows = new List<Dictionary<string, object>>();
			for (int page = 1; page <= 10; page++)
			{
				Dictionary<string, object> body = Kugou.UserPlaylists(page, pageSize);
				Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
				List<object> info = Util.List(data != null && data.ContainsKey("info") ? data["info"] : null);
				if (info.Count == 0)
				{
					break;
				}
				foreach (object item in info)
				{
					Dictionary<string, object> row = Util.Obj(item);
					if (row != null)
					{
						rows.Add(row);
					}
				}
				long total = Util.Long(data, "list_count", 0L) + Util.Long(data, "collect_count", 0L);
				if (info.Count < pageSize || (total > 0 && rows.Count >= total))
				{
					break;
				}
			}
			// The server returns the lists unsorted; the reference client orders by the
			// per-list sort value (0 = 我喜欢) and keeps the rest in response order.
			var ordered = rows.Select((row, index) => new { row, index })
				.OrderBy(x => Util.Long(x.row, "sort", 0L)).ThenBy(x => x.index).Select(x => x.row).ToList();
			var lists = new List<Playlist>();
			foreach (Dictionary<string, object> row in ordered)
			{
				// MoeKoeMusic opens a user playlist with list_create_gid first, then
				// global_collection_id; listid is only a fallback.
				string id = Util.Str(row, "list_create_gid", "");
				if (id.Length == 0)
				{
					id = Util.Str(row, "global_collection_id", "");
				}
				if (id.Length == 0)
				{
					id = Util.Str(row, "listid", "");
				}
				string name = Util.Clean(Util.Str(row, "name", ""));
				if (id.Length == 0 || name.Length == 0)
				{
					continue;
				}
				string cover = Util.Str(row, "pic", Util.Str(row, "cover", Util.Str(row, "imgurl", "")));
				if (!string.IsNullOrEmpty(cover))
				{
					cover = cover.Replace("{size}", "480");
				}
				lists.Add(new Playlist { Id = id, Name = name.Length > 120 ? name.Substring(0, 120) : name, CoverUrl = cover });
			}
			return lists;
		}
		catch (Exception ex)
		{
			if (!string.IsNullOrEmpty(KugouRiskEventId(ex)))
			{
				throw;
			}
			return null;
		}
	}

	public void SetSearchSource(string source)
	{
		string next = string.Equals(source, "kugou", StringComparison.OrdinalIgnoreCase) ? "kugou" : "netease";
		bool changed;
		string keyword;
		lock (_lock)
		{
			changed = !string.Equals(_searchSource, next, StringComparison.Ordinal);
			_searchSource = next;
			keyword = _searchKeyword;
		}
		if (!changed)
		{
			return;
		}
		WriteSetting("ncm_search_source_pick.txt", next);
		RefreshAccount();
		LoadRecommendations();
		if (!string.IsNullOrEmpty(keyword))
		{
			Search(keyword);
		}
	}

	public void Search(string keyword)
	{
		if (_lockedOut)
		{
			return;
		}
		keyword = Util.Clean(keyword).Trim();
		if (keyword.Length > 60)
		{
			keyword = keyword.Substring(0, 60);
		}
		int serial;
		string source;
		lock (_lock)
		{
			_searchSerial++;
			serial = _searchSerial;
			source = _searchSource;
			_searchKeyword = keyword;
			_searchResults.Clear();
			_searchState = ((keyword.Length == 0) ? "empty" : "loading");
			_searchMore = "";
			_searchOffset = 0;
		}
		if (keyword.Length == 0)
		{
			return;
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		Post(delegate
		{
			try
			{
				BrowsePage<Track> page = source == "kugou" ? KugouSearchPage(keyword, 0) : Api.SearchTracksPage(keyword, cookies, 0);
				lock (_lock)
				{
					if (_searchSerial == serial && _searchKeyword == keyword && _searchSource == source)
					{
						_searchResults.Clear();
						_searchResults.AddRange(page.Rows);
						_searchOffset = page.Offset;
						_searchMore = page.More ? "ready" : "end";
						_searchState = "ready";
						if (_notice.StartsWith("搜索失败：", StringComparison.Ordinal)
							|| _notice.StartsWith("加载更多失败：", StringComparison.Ordinal))
						{
							_notice = "";
						}
					}
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex,
					() => { lock (_lock) return _searchSerial == serial && _searchKeyword == keyword && _searchSource == source; },
					() => Search(keyword)))
				{
					lock (_lock)
					{
						if (_searchSerial == serial)
						{
							_searchState = "error";
							_searchMore = "error";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (_searchSerial == serial && _searchKeyword == keyword && _searchSource == source)
					{
						_searchState = "error";
						_searchMore = "error";
						_notice = "搜索失败：" + ex.Message;
					}
				}
			}
		});
	}

	public void SearchMore(string serial)
	{
		if (_lockedOut)
		{
			return;
		}
		string keyword;
		int offset;
		int currentSerial;
		string source;
		lock (_lock)
		{
			currentSerial = _searchSerial;
			keyword = _searchKeyword;
			offset = _searchOffset;
			source = _searchSource;
			if (string.IsNullOrEmpty(keyword) || !string.IsNullOrEmpty(serial)
				&& !string.Equals(serial, currentSerial.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
			{
				return;
			}
			if (_searchMore != "ready" && _searchMore != "error")
			{
				return;
			}
			_searchMore = "loading";
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		Post(delegate
		{
			try
			{
				BrowsePage<Track> page = source == "kugou" ? KugouSearchPage(keyword, offset) : Api.SearchTracksPage(keyword, cookies, offset);
				lock (_lock)
				{
					if (_searchKeyword == keyword && _searchSerial == currentSerial && _searchSource == source)
					{
						_searchResults.AddRange(page.Rows);
						_searchOffset = page.Offset;
						_searchMore = page.More ? "ready" : "end";
						if (_notice.StartsWith("加载更多失败：", StringComparison.Ordinal))
						{
							_notice = "";
						}
					}
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex,
					() => { lock (_lock) return _searchSerial == currentSerial && _searchKeyword == keyword && _searchSource == source; },
					() => SearchMore(currentSerial.ToString(CultureInfo.InvariantCulture))))
				{
					lock (_lock)
					{
						if (_searchSerial == currentSerial)
						{
							_searchMore = "error";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (_searchKeyword == keyword && _searchSerial == currentSerial && _searchSource == source)
					{
						_searchMore = "error";
						_notice = "加载更多失败：" + ex.Message;
					}
				}
			}
		});
	}

	public void RadioSearch(string keyword)
	{
		if (_lockedOut)
		{
			return;
		}
		keyword = Util.Clean(keyword ?? "").Trim();
		if (keyword.Length > 60)
		{
			keyword = keyword.Substring(0, 60);
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		int serial;
		lock (_lock)
		{
			_radioSerial++;
			serial = _radioSerial;
			_radioKeyword = keyword;
			_radioState = "loading";
			_radioOffset = 0;
			_radioMore = "";
			_radios.Clear();
		}
		if (keyword.Length == 0)
		{
			RadioDirectory();
			return;
		}
		Post(delegate
		{
			try
			{
				BrowsePage<RadioChannel> page = Api.SearchRadios(keyword, cookies, 0);
				lock (_lock)
				{
					if (_radioSerial == serial && _radioKeyword == keyword)
					{
						_radios.Clear();
						_radios.AddRange(page.Rows);
						_radioOffset = page.Offset;
						_radioMore = page.More ? "ready" : "end";
						_radioState = page.Rows.Count == 0 ? "empty" : "ready";
						if (_notice.StartsWith("电台搜索失败：", StringComparison.Ordinal)
							|| _notice.StartsWith("电台读取失败：", StringComparison.Ordinal)
							|| _notice == "正在获取电台…")
						{
							_notice = "";
						}
					}
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (_radioSerial == serial && _radioKeyword == keyword)
					{
						_radioState = "error";
						_notice = "电台搜索失败：" + ex.Message;
					}
				}
			}
		});
	}

	public void RadioClipboard()
	{
		string text = "";
		Thread thread = new Thread((ThreadStart)delegate
		{
			try
			{
				text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
			}
			catch
			{
			}
		});
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		thread.Join(1500);
		RadioSearch(text);
	}

	public void PodcastFilter(string text)
	{
		text = Util.Clean(text ?? "").Trim();
		if (text.Length > 80)
		{
			text = text.Substring(0, 80);
		}
		lock (_lock)
		{
			_podcastFilter = text;
			_podcastFilterSerial++;
		}
	}

	public void PodcastFilterClipboard()
	{
		string text = "";
		Thread thread = new Thread((ThreadStart)delegate
		{
			try
			{
				text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
			}
			catch
			{
			}
		});
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		thread.Join(1500);
		PodcastFilter(text);
	}

	public void SearchClipboard()
	{
		string text = "";
		try
		{
			Thread thread = new Thread((ThreadStart)delegate
			{
				text = (Clipboard.ContainsText() ? Clipboard.GetText() : "");
			});
			thread.SetApartmentState(ApartmentState.STA);
			thread.Start();
			thread.Join(1500);
		}
		catch
		{
		}
		if (!string.IsNullOrEmpty(text))
		{
			Search(text);
		}
	}

	public void Daily()
	{
		StartStation("daily");
	}

	public void Fm()
	{
		StartStation("fm");
	}

	void ResetStationOrder(string kind)
	{
		if (kind != "fm" || _lockedOut)
		{
			return;
		}
		bool changed = false;
		lock (_lock)
		{
			if (_order == "repeat" || _order == "loop")
			{
				_order = "order";
				changed = true;
			}
			// FM is a fresh stream: the previous queue's shuffle plan/history must never be
			// popped by Previous(), whatever order the station ends up in.
			ResetShuffleLocked();
		}
		if (changed)
		{
			ResetMix();
			WriteSetting("ncm_order.txt", "order");
		}
	}

	private void StartStation(string kind)
	{
		string stationSource = _searchSource;
		if (stationSource == "kugou")
		{
			StartKugouStation(kind);
			return;
		}
		if (_lockedOut)
		{
			SendCommand(kind);
			return;
		}
		if (!Api.Session.LoggedIn)
		{
			lock (_lock)
			{
				_notice = "请先登录网易云音乐";
				return;
			}
		}
		lock (_lock)
		{
			_notice = ((kind == "daily") ? "正在获取每日推荐…" : "正在获取私人 FM…");
			if (kind == "fm")
			{
				_fmKugou = false;
			}
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		int epoch = BeginPlayIntent();
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				try
				{
					List<Track> list = Api.PersonalizedTracks(kind, cookies);
					if (!PlayEpochCurrent(epoch))
					{
						return;
					}
					if (list.Count == 0)
					{
						lock (_lock)
						{
							if (!PlayEpochCurrent(epoch))
							{
								return;
							}
							_state = "idle";
							_notice = "暂时无法获取歌曲，请稍后重试";
							return;
						}
					}
					lock (_lock)
					{
						if (!PlayEpochCurrent(epoch))
						{
							return;
						}
						_queueTracks.Clear();
						_queueTracks.AddRange(list);
						_queueRevision++;
						_priorityNext = null;
						ResetShuffleLocked();
						_index = -1;
						_currentListId = kind;
						_currentList = ((kind == "daily") ? "每日推荐" : "私人 FM");
						_trackFirst = 1;
						_state = "idle";
						_notice = "";
					}
					// Only a successful station fetch may touch the order; an offline, empty or
					// failed fetch returns above and keeps the listener's loop/repeat setting.
					ResetStationOrder(kind);
					StartPlay(0);
				}
				catch (Exception ex)
				{
					lock (_lock)
					{
						if (PlayEpochCurrent(epoch))
						{
							_state = "idle";
							_notice = "获取失败：" + ex.Message;
						}
					}
				}
			});
		});
	}

	void StartKugouStation(string kind)
	{
		if (_lockedOut)
		{
			lock (_lock)
			{
				_notice = "酷狗曲目需要插件接管播放，请先退出网易云在线助手";
			}
			return;
		}
		bool fm = kind == "fm";
		lock (_lock)
		{
			_notice = fm ? "正在获取私人 FM…" : "正在获取每日推荐…";
		}
		int epoch = BeginPlayIntent();
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				try
				{
					List<Track> list = fm ? KugouFmTracks(true) : KugouEverydayTracks();
					if (!PlayEpochCurrent(epoch))
					{
						return;
					}
					if (list.Count == 0)
					{
						lock (_lock)
						{
							if (PlayEpochCurrent(epoch))
							{
								_state = "idle";
								_notice = "暂时无法获取歌曲，请稍后重试";
							}
						}
						return;
					}
					lock (_lock)
					{
						if (!PlayEpochCurrent(epoch))
						{
							return;
						}
						_queueTracks.Clear();
						_queueTracks.AddRange(list);
						_queueRevision++;
						_priorityNext = null;
						ResetShuffleLocked();
						_index = -1;
						_fmKugou = fm;
						_currentListId = fm ? "fm" : "daily";
						_currentList = fm ? "私人 FM" : "每日推荐";
						_trackFirst = 1;
						_state = "idle";
						_notice = "";
					}
					ResetStationOrder(kind);
					StartPlay(0);
				}
				catch (Exception ex)
				{
					if (HandleKugouRisk(ex, () => PlayEpochCurrent(epoch), () => StartKugouStation(kind)))
					{
						lock (_lock)
						{
							if (PlayEpochCurrent(epoch))
							{
								_state = "idle";
							}
						}
						return;
					}
					lock (_lock)
					{
						if (PlayEpochCurrent(epoch))
						{
							_state = "idle";
							_notice = "获取失败：" + ex.Message;
						}
					}
				}
			});
		});
	}

	public void BeginKugouQrLogin()
	{
		if (_lockedOut)
		{
			return;
		}
		long generation;
		lock (_lock)
		{
			generation = ++_kgGeneration;
			_kgKey = "";
			_kgMatrix = "";
			_kgQrResult = "";
			_kgQrNotice = "正在获取酷狗二维码…";
		}
		Post(delegate
		{
			try
			{
				Dictionary<string, object> body = Kugou.QrKey();
				Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
				string key = data == null ? "" : Util.Str(data, "qrcode", "");
				if (string.IsNullOrEmpty(key))
				{
					throw new ApiException("missing QR key");
				}
				string matrix = QrCode.MakeMatrix("https://h5.kugou.com/apps/loginQRCode/html/index.html?qrcode=" + key);
				lock (_lock)
				{
					if (generation != _kgGeneration)
					{
						return;
					}
					_kgKey = key;
					_kgMatrix = matrix;
					_kgQrResult = "";
					_kgQrNotice = "请用酷狗音乐 App 扫码";
					_kgQrExpires = Now() + 180.0;
					_kgNextScan = Now() + 2.0;
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _kgGeneration; }, () => BeginKugouQrLogin()))
				{
					lock (_lock)
					{
						if (generation == _kgGeneration)
						{
							_kgQrNotice = "酷狗要求安全验证，请完成验证后重试";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (generation != _kgGeneration)
					{
						return;
					}
					_kgKey = "";
					_kgMatrix = "";
					_kgQrNotice = "暂时无法获取酷狗二维码，请稍后重试（" + ex.Message + "）";
				}
			}
		});
	}

	public void CancelKugouLogin()
	{
		lock (_lock)
		{
			_kgGeneration++;
			_kgAuthGeneration++;
			_kgKey = "";
			_kgMatrix = "";
			_kgQrResult = "";
			_kgQrNotice = "";
			_kgLoginNotice = "";
			_kgSmsPhone = "";
		}
	}

	internal static string ParseKugouPhone(string input)
	{
		string text = (input ?? "").Trim();
		if (text.StartsWith("+86", StringComparison.Ordinal))
		{
			text = text.Substring(3).TrimStart();
		}
		else if (text.StartsWith("+", StringComparison.Ordinal))
		{
			return "";
		}
		return Regex.IsMatch(text, "^\\d{5,20}$") ? text : "";
	}

	internal static List<KugouAccountChoice> ParseKugouAccounts(Exception ex)
	{
		var result = new List<KugouAccountChoice>();
		KugouApiException api = ex as KugouApiException;
		Dictionary<string, object> body = api == null || api.Response == null ? null : api.Response.Body;
		Dictionary<string, object> data = body == null ? null : Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		if (data == null)
		{
			return result;
		}
		foreach (object entry in Util.List(data.ContainsKey("info_list") ? data["info_list"] : null))
		{
			Dictionary<string, object> row = Util.Obj(entry);
			if (row == null)
			{
				continue;
			}
			string userId = Util.Str(row, "userid", "");
			if (userId.Length == 0)
			{
				continue;
			}
			string nickname = Util.Clean(Util.Str(row, "nickname", Util.Str(row, "user_name", "")));
			string grade = Util.Str(row, "p_grade", Util.Str(row, "grade", ""));
			result.Add(new KugouAccountChoice { UserId = userId, Nickname = nickname, Grade = grade });
		}
		return result;
	}

	public void KugouSendSms(string phone)
	{
		if (_lockedOut)
		{
			return;
		}
		string raw = (phone ?? "").Trim();
		string digits = ParseKugouPhone(raw);
		if (digits.Length == 0)
		{
			lock (_lock)
			{
				_kgLoginNotice = raw.StartsWith("+", StringComparison.Ordinal) ? "酷狗短信登录仅支持中国大陆手机号（+86）" : "请输入手机号";
			}
			return;
		}
		long generation;
		lock (_lock)
		{
			generation = ++_kgAuthGeneration;
			_kgSmsPhone = digits;
			_kgSmsCode = "";
			_kgAccounts.Clear();
			_kgLoginNotice = "正在发送验证码…";
		}
		Post(delegate
		{
			try
			{
				Kugou.CaptchaSent(digits);
				lock (_lock)
				{
					if (generation == _kgAuthGeneration)
					{
						_kgLoginNotice = "验证码已发送，请输入手机收到的验证码";
					}
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _kgAuthGeneration; }, () => KugouSendSms(phone)))
				{
					lock (_lock)
					{
						if (generation == _kgAuthGeneration)
						{
							_kgLoginNotice = "酷狗要求安全验证，请完成验证后重试";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (generation == _kgAuthGeneration)
					{
						_kgLoginNotice = "验证码发送失败：" + ex.Message;
					}
				}
			}
		});
	}

	public void KugouLoginBySms(string code)
	{
		if (_lockedOut)
		{
			return;
		}
		string phone;
		long generation;
		lock (_lock)
		{
			phone = _kgSmsPhone;
			generation = _kgAuthGeneration;
			if (string.IsNullOrEmpty(phone))
			{
				_kgLoginNotice = "请先发送短信验证码";
				return;
			}
			if (!Regex.IsMatch((code ?? "").Trim(), "^\\d{4,8}$"))
			{
				_kgLoginNotice = "请输入正确的短信验证码";
				return;
			}
			_kgSmsCode = (code ?? "").Trim();
			_kgLoginNotice = "正在登录…";
		}
		string value = (code ?? "").Trim();
		Post(delegate
		{
			try
			{
				Dictionary<string, object> body = Kugou.LoginByVerifyCode(phone, value);
				KugouLoginOutcome(generation, body);
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _kgAuthGeneration; }, () => KugouLoginBySms(value)))
				{
					lock (_lock)
					{
						if (generation == _kgAuthGeneration)
						{
							_kgLoginNotice = "酷狗要求安全验证，请完成验证后重试";
						}
					}
					return;
				}
				List<KugouAccountChoice> choices = ParseKugouAccounts(ex);
				lock (_lock)
				{
					if (generation == _kgAuthGeneration)
					{
						if (choices.Count > 0)
						{
							_kgAccounts.Clear();
							_kgAccounts.AddRange(choices);
							_kgLoginNotice = "该手机号关联多个账号，请选择要登录的账号";
						}
						else
						{
							_kgLoginNotice = KugouLoginErrorMessage(ex);
						}
					}
				}
			}
		});
	}

	public void KugouChooseAccount(string userId)
	{
		if (_lockedOut)
		{
			return;
		}
		string phone;
		string code;
		long generation;
		lock (_lock)
		{
			phone = _kgSmsPhone;
			code = _kgSmsCode;
			generation = ++_kgAuthGeneration;
			_kgLoginNotice = "正在登录…";
		}
		if (string.IsNullOrEmpty(phone) || string.IsNullOrEmpty(code) || string.IsNullOrEmpty(userId))
		{
			lock (_lock)
			{
				_kgLoginNotice = "请先发送短信验证码";
			}
			return;
		}
		Post(delegate
		{
			try
			{
				Dictionary<string, object> body = Kugou.LoginByVerifyCode(phone, code, userId);
				KugouLoginOutcome(generation, body);
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _kgAuthGeneration; }, () => KugouChooseAccount(userId)))
				{
					lock (_lock)
					{
						if (generation == _kgAuthGeneration)
						{
							_kgLoginNotice = "酷狗要求安全验证，请完成验证后重试";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (generation == _kgAuthGeneration)
					{
						_kgLoginNotice = KugouLoginErrorMessage(ex);
					}
				}
			}
		});
	}

	public void KugouLoginByPassword(string username, string password)
	{
		if (_lockedOut)
		{
			return;
		}
		long generation;
		lock (_lock)
		{
			generation = ++_kgAuthGeneration;
			_kgLoginNotice = "正在登录…";
		}
		Post(delegate
		{
			try
			{
				Dictionary<string, object> body = Kugou.LoginByPassword(username, password);
				KugouLoginOutcome(generation, body);
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _kgAuthGeneration; }, () => KugouLoginByPassword(username, password)))
				{
					lock (_lock)
					{
						if (generation == _kgAuthGeneration)
						{
							_kgLoginNotice = "酷狗要求安全验证，请完成验证后重试";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (generation == _kgAuthGeneration)
					{
						_kgLoginNotice = KugouLoginErrorMessage(ex);
					}
				}
			}
		});
	}

	public void KugouTokenLogin(string userId, string token)
	{
		if (_lockedOut)
		{
			return;
		}
		string user = (userId ?? "").Trim();
		string tok = (token ?? "").Trim();
		if (user.Length == 0 || tok.Length == 0)
		{
			lock (_lock)
			{
				_kgLoginNotice = "请输入 userid 和 token";
			}
			return;
		}
		long generation;
		lock (_lock)
		{
			generation = ++_kgAuthGeneration;
			_kgLoginNotice = "正在登录…";
		}
		Post(delegate
		{
			try
			{
				Dictionary<string, object> body = Kugou.LoginByToken(user, tok);
				bool adopted = Kugou.LastLoginAdopted;
				if (Util.Long(body, "status", 0L) == 1L && adopted)
				{
					KugouLoginOutcome(generation, body);
				}
				else
				{
					lock (_lock)
					{
						if (generation == _kgAuthGeneration)
						{
							_kgLoginNotice = "酷狗登录失败：请检查 userid 和 token";
						}
					}
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _kgAuthGeneration; }, () => KugouTokenLogin(user, tok)))
				{
					lock (_lock)
					{
						if (generation == _kgAuthGeneration)
						{
							_kgLoginNotice = "酷狗要求安全验证，请完成验证后重试";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (generation == _kgAuthGeneration)
					{
						_kgLoginNotice = KugouLoginErrorMessage(ex);
					}
				}
			}
		});
	}

	/// <summary>34175 is the upstream code for a phone bound to several accounts; show the
	/// multi-account hint instead of the raw error code.</summary>
	static string KugouLoginErrorMessage(Exception ex)
	{
		KugouApiException api = ex as KugouApiException;
		if (api != null && (api.Code == 34175 || (api.Body != null && api.Body.Contains("info_list"))))
		{
			return "该手机号关联多个账号，请改用账号密码登录";
		}
		return "酷狗登录失败：" + ex.Message;
	}

	void KugouLoginOutcome(long generation, Dictionary<string, object> body)
	{
		KugouCredentialSlot slot = Kugou.Device.Slot(Kugou.Lite);
		bool ok = !string.IsNullOrEmpty(slot.Token) && !string.IsNullOrEmpty(slot.UserId);
		string message = "";
		if (!ok)
		{
			Dictionary<string, object> data = body != null && body.ContainsKey("data") ? Util.Obj(body["data"]) : null;
			if (data != null && data.ContainsKey("info_list"))
			{
				message = "该手机号关联多个账号，请改用账号密码登录";
			}
			else
			{
				string error = body == null ? "" : Util.Str(body, "error", Util.Str(body, "error_msg", Util.Str(body, "msg", "")));
				message = "酷狗登录失败：" + (string.IsNullOrEmpty(error) ? "请检查账号、验证码或密码" : error);
			}
		}
		lock (_lock)
		{
			if (generation != _kgAuthGeneration)
			{
				return;
			}
			if (ok)
			{
				_kgLoginNotice = "酷狗登录成功";
				_kgQrResult = "success";
				_kgQrNotice = "酷狗登录成功";
				_kgAccounts.Clear();
				_kgSmsCode = "";
			}
			else
			{
				_kgLoginNotice = message;
			}
		}
		if (ok)
		{
			RefreshAccount();
		}
	}

	void PollKugouLogin()
	{
		string key;
		long generation;
		lock (_lock)
		{
			key = _kgKey;
			generation = _kgGeneration;
			if (!string.IsNullOrEmpty(_kgRiskEventId))
			{
				return;
			}
			if (string.IsNullOrEmpty(key) || Now() < _kgNextScan)
			{
				return;
			}
			if (Now() >= _kgQrExpires)
			{
				_kgGeneration++;
				_kgKey = "";
				_kgMatrix = "";
				_kgQrResult = "expired";
				_kgQrNotice = "酷狗二维码已过期，请重新登录";
				return;
			}
			_kgNextScan = Now() + 3.0;
		}
		Post(delegate
		{
			try
			{
				Dictionary<string, object> body = Kugou.QrCheck(key);
				Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
				long status = data == null ? 1L : Util.Long(data, "status", 1L);
				lock (_lock)
				{
					if (generation != _kgGeneration)
					{
						return;
					}
					if (status == 0L)
					{
						_kgGeneration++;
						_kgKey = "";
						_kgMatrix = "";
						_kgQrResult = "expired";
						_kgQrNotice = "酷狗二维码已过期，请重新登录";
					}
					else if (status == 2L)
					{
						_kgQrResult = "scanned";
						_kgQrNotice = "已扫码，请在手机上确认";
					}
					else if (status == 4L)
					{
						_kgGeneration++;
						_kgKey = "";
						_kgMatrix = "";
						_kgQrResult = "success";
						_kgQrNotice = "酷狗登录成功";
					}
				}
				if (status == 4L)
				{
					RefreshAccount();
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return generation == _kgGeneration && key == _kgKey; }, () =>
				{
					lock (_lock)
					{
						if (generation == _kgGeneration && key == _kgKey)
						{
							_kgNextScan = 0.0;
						}
					}
					PollKugouLogin();
				}))
				{
					lock (_lock)
					{
						if (generation == _kgGeneration)
						{
							_kgQrNotice = "酷狗要求安全验证，请完成验证后重试";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (generation == _kgGeneration)
					{
						_kgQrNotice = "暂时无法查询酷狗扫码状态：" + ex.Message;
					}
				}
			}
		});
	}

	internal static string KugouRiskEventId(Exception ex)
	{
		KugouApiException api = ex as KugouApiException;
		if (api == null || api.Response == null)
		{
			return "";
		}
		if (!string.IsNullOrEmpty(api.Response.SsaCode))
		{
			return api.Response.SsaCode;
		}
		return api.Response.Body == null ? "" : Util.Str(api.Response.Body, "ssaCode", "");
	}

	/// <summary>verify chain: GetVerifyInfo -> SideDt; the retry only runs while stillCurrent holds.</summary>
	bool HandleKugouRisk(Exception ex, Func<bool> stillCurrent, Action retry)
	{
		string eventId = KugouRiskEventId(ex);
		if (string.IsNullOrEmpty(eventId))
		{
			return false;
		}
		int serial;
		lock (_lock)
		{
			if (eventId == _kgRiskEventId && !string.IsNullOrEmpty(_kgRiskStage) && _kgRiskStage != "failed")
			{
				return true;
			}
			serial = ++_kgRiskSerial;
			_kgRiskEventId = eventId;
			_kgRiskStage = "preparing";
			_kgRiskType = 0;
			_kgRiskTxAppId = "";
			_kgRiskNotice = "酷狗要求安全验证，请完成验证后重试";
			_kgRiskRetry = retry;
			_kgRiskStillCurrent = stillCurrent;
			_notice = _kgRiskNotice;
		}
		Post(delegate
		{
			LoadKugouRiskInfo(serial, eventId);
		});
		return true;
	}

	void LoadKugouRiskInfo(int serial, string eventId)
	{
		bool openPage = false;
		try
		{
			Dictionary<string, object> body = Kugou.GetVerifyInfo(eventId);
			Dictionary<string, object> data = Util.Obj(body != null && body.ContainsKey("data") ? body["data"] : null);
			int vType = (int)Util.Long(data, "v_type", 23L);
			string tx = Util.Str(data, "txappid", "");
			lock (_lock)
			{
				if (serial != _kgRiskSerial || eventId != _kgRiskEventId)
				{
					return;
				}
				_kgRiskType = vType;
				_kgRiskTxAppId = tx;
				if (vType == 32)
				{
					_kgRiskStage = "need_code";
					_kgRiskNotice = "请输入短信验证码";
				}
				else
				{
					_kgRiskStage = "need_captcha";
					_kgRiskNotice = "请在浏览器完成验证，然后把显示的验证字符串粘贴到这里";
					openPage = tx.Length > 0;
				}
				_notice = _kgRiskNotice;
			}
		}
		catch (Exception ex)
		{
			lock (_lock)
			{
				if (serial == _kgRiskSerial && eventId == _kgRiskEventId)
				{
					_kgRiskStage = "failed";
					_kgRiskNotice = "无法获取酷狗验证信息：" + ex.Message;
					_notice = _kgRiskNotice;
				}
			}
			return;
		}
		if (openPage)
		{
			OpenKugouRiskPage();
		}
	}

	public void KugouRiskSubmit(string code)
	{
		string eventId;
		int type;
		int serial;
		string value = (code ?? "").Trim();
		lock (_lock)
		{
			eventId = _kgRiskEventId;
			type = _kgRiskType;
			serial = _kgRiskSerial;
			if (string.IsNullOrEmpty(eventId))
			{
				return;
			}
			if (value.Length == 0)
			{
				_kgRiskStage = "failed";
				_kgRiskNotice = type == 32 ? "请输入短信验证码" : "请输入验证码";
				return;
			}
			_kgRiskStage = "verifying";
			_kgRiskNotice = "正在提交验证…";
		}
		Post(delegate
		{
			try
			{
				if (KugouSideDtSource != null)
				{
					KugouSideDtSource(eventId, type, value);
				}
				else
				{
					Kugou.SideDt(eventId, type, value);
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (serial == _kgRiskSerial && eventId == _kgRiskEventId)
					{
						_kgRiskStage = "failed";
						_kgRiskNotice = "酷狗验证失败：" + ex.Message;
						_notice = _kgRiskNotice;
					}
				}
				return;
			}
			Action retry;
			Func<bool> current;
			lock (_lock)
			{
				if (serial != _kgRiskSerial || eventId != _kgRiskEventId)
				{
					return;
				}
				retry = _kgRiskRetry;
				current = _kgRiskStillCurrent;
				ClearKugouRiskLocked();
				ClearKugouRiskNoticesLocked();
			}
			if (retry != null && (current == null || current()))
			{
				try
				{
					retry();
				}
				catch
				{
				}
			}
		});
	}

	public void KugouRiskCancel()
	{
		lock (_lock)
		{
			if (string.IsNullOrEmpty(_kgRiskEventId))
			{
				return;
			}
			ClearKugouRiskLocked();
			ClearKugouRiskNoticesLocked();
		}
	}

	void ClearKugouRiskNoticesLocked()
	{
		if (_notice == "酷狗验证成功，正在重试…" || _notice == "酷狗要求安全验证，请完成验证后重试"
			|| _notice == "正在获取酷狗验证信息…" || _notice == "请在浏览器完成验证，然后把显示的验证字符串粘贴到这里"
			|| _notice == "请输入短信验证码" || _notice == "正在提交验证…" || _notice == "请输入验证码"
			|| _notice.StartsWith("无法获取酷狗验证信息：", StringComparison.Ordinal)
			|| _notice.StartsWith("酷狗验证失败：", StringComparison.Ordinal))
		{
			_notice = "";
		}
		if (_kgLoginNotice == "酷狗要求安全验证，请完成验证后重试")
		{
			_kgLoginNotice = "";
		}
		if (_kgQrNotice == "酷狗要求安全验证，请完成验证后重试")
		{
			_kgQrNotice = "";
		}
	}

	void ClearKugouRiskLocked()
	{
		_kgRiskSerial++;
		_kgRiskEventId = "";
		_kgRiskStage = "";
		_kgRiskNotice = "";
		_kgRiskType = 0;
		_kgRiskTxAppId = "";
		_kgRiskRetry = null;
		_kgRiskStillCurrent = null;
	}

	public void OpenKugouRiskPage()
	{
		string tx;
		lock (_lock)
		{
			tx = _kgRiskTxAppId;
		}
		if (string.IsNullOrEmpty(tx))
		{
			return;
		}
		try
		{
			Util.AtomicWrite(RiskPagePath, RiskPageHtml(tx));
			Process.Start(new ProcessStartInfo(RiskPagePath) { UseShellExecute = true });
		}
		catch
		{
		}
	}

	string RiskPagePath => Path.Combine(Root, "kg_verify.html");

	internal static string RiskPageHtml(string txAppId)
	{
		var clean = new StringBuilder();
		foreach (char ch in txAppId ?? "")
		{
			if ((ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '_' || ch == '-')
			{
				clean.Append(ch);
			}
		}
		string appid = clean.ToString();
		return "<!doctype html>\n<meta charset=\"utf-8\">\n<title>Kugou verify</title>\n"
			+ "<body style=\"font-family:sans-serif;padding:24px\">\n"
			+ "<h3>Kugou verification</h3>\n"
			+ "<p>Complete the captcha. The code appears below and is copied to the clipboard.</p>\n"
			+ "<textarea id=\"out\" style=\"width:100%;height:90px\"></textarea>\n"
			+ "<script src=\"https://turing.captcha.qcloud.com/TCaptcha.js\"></script>\n"
			+ "<script>\n"
			+ "var appid = \"" + appid + "\";\n"
			+ "function run(){ new TencentCaptcha(appid, function(res){ if (res.ret === 0 && res.ticket && res.randstr) { var s = 'KGCodeTX|' + JSON.stringify({ticket: res.ticket, randstr: res.randstr, txappid: appid}); document.getElementById('out').value = s; try { document.getElementById('out').select(); document.execCommand('copy'); } catch(e){} } }).show(); }\n"
			+ "if (window.TencentCaptcha) run(); else window.addEventListener('load', run);\n"
			+ "</script></body>\n";
	}

	public void RadioDirectory()
	{
		if (_lockedOut)
		{
			return;
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		int serial;
		lock (_lock)
		{
			_radioSerial++;
			serial = _radioSerial;
			_radioState = "loading";
			_radioKeyword = "";
			_radioOffset = 0;
			_radioMore = "";
			_notice = "正在获取电台…";
		}
		Post(delegate
		{
			try
			{
				BrowsePage<RadioChannel> page = Api.RadioDirectory(cookies, 0);
				lock (_lock)
				{
					if (_radioSerial != serial)
					{
						return;
					}
					_radios.Clear();
					_radios.AddRange(page.Rows);
					_radioOffset = page.Offset;
					_radioMore = page.More ? "ready" : "end";
					_radioState = page.Rows.Count == 0 ? "empty" : "ready";
					_notice = "";
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (_radioSerial == serial)
					{
						_radioState = "error";
						_notice = "电台读取失败：" + ex.Message;
					}
				}
			}
		});
	}

	/// <summary>Append the next page of radios. An empty offset means "wherever the list is now",
	/// which is what the panel's own button sends.</summary>
	public void RadioMore(string offset)
	{
		if (_lockedOut)
		{
			return;
		}
		string keyword;
		int at;
		int serial;
		lock (_lock)
		{
			if (!string.IsNullOrEmpty(offset) && !string.Equals(offset, _radioOffset.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
			{
				return;
			}
			if (_radioMore != "ready" && _radioMore != "error")
			{
				return;
			}
			keyword = _radioKeyword;
			at = _radioOffset;
			serial = _radioSerial;
			_radioMore = "loading";
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		Post(delegate
		{
			try
			{
				BrowsePage<RadioChannel> page = string.IsNullOrEmpty(keyword)
					? Api.RadioDirectory(cookies, at)
					: Api.SearchRadios(keyword, cookies, at);
				lock (_lock)
				{
					if (_radioSerial != serial || _radioOffset != at)
					{
						return;
					}
					_radios.AddRange(page.Rows);
					_radioOffset = page.Offset;
					_radioMore = page.More && page.Offset > at ? "ready" : "end";
					if (_notice.StartsWith("加载更多电台失败：", StringComparison.Ordinal))
					{
						_notice = "";
					}
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (_radioSerial == serial && _radioOffset == at)
					{
						_radioMore = "error";
						_notice = "加载更多电台失败：" + ex.Message;
					}
				}
			}
		});
	}

	public void Podcast(string channelId)
	{
		if (_lockedOut)
		{
			return;
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		lock (_lock)
		{
			// A previous (possibly truncated) channel's notice must not survive into this load.
			_notice = "";
			_podcastState = "loading";
			if (_podcastChannel != channelId)
			{
				_podcastFilter = "";
				_podcastFilterSerial++;
			}
			_podcastChannel = channelId;
			_podcastOffset = 0;
			_podcastMore = "";
			_podcastTracks.Clear();
			_podcastRequested = channelId;
			_podcastSerial++;
		}
		PostPodcast(cookies);
	}

	/// <summary>Sort the loaded episodes in place; the caller holds _lock and there is no refetch.</summary>
	private void SortPodcastTracks()
	{
		_podcastTracks.Sort(delegate (Track a, Track b)
		{
			int result = string.Equals(_podcastSortKey, "title", StringComparison.Ordinal)
				? StringComparer.CurrentCultureIgnoreCase.Compare(a.Title ?? "", b.Title ?? "")
				: a.PublishTime.CompareTo(b.PublishTime);
			if (result == 0) result = string.Compare(a.Id ?? "", b.Id ?? "", StringComparison.Ordinal);
			return _podcastSortDesc ? -result : result;
		});
	}

	/// <summary>Same key toggles direction; a different key starts at its natural order
	/// (time descending, title ascending). An unknown key resets to the default.</summary>
	public void SetPodcastSort(string key)
	{
		lock (_lock)
		{
			if (string.Equals(key, "time", StringComparison.Ordinal))
			{
				if (string.Equals(_podcastSortKey, "time", StringComparison.Ordinal)) _podcastSortDesc = !_podcastSortDesc;
				else { _podcastSortKey = "time"; _podcastSortDesc = false; }
			}
			else if (string.Equals(key, "title", StringComparison.Ordinal))
			{
				if (string.Equals(_podcastSortKey, "title", StringComparison.Ordinal)) _podcastSortDesc = !_podcastSortDesc;
				else { _podcastSortKey = "title"; _podcastSortDesc = false; }
			}
			else
			{
				_podcastSortKey = "time";
				_podcastSortDesc = false;
			}
			SortPodcastTracks();
		}
	}

	private bool PodcastStillCurrent(int serial, string channelId)
	{
		lock (_lock) { return _podcastSerial == serial && _podcastChannel == channelId; }
	}

	/// <summary>Reserve a slot before a program request. A superseded channel never reaches the API.</summary>
	private bool WaitForPodcastSlot(int serial, string channelId)
	{
		while (true)
		{
			int wait;
			lock (_lock)
			{
				if (_podcastSerial != serial || _podcastChannel != channelId) return false;
				wait = PodcastRequestGapMs - unchecked(Environment.TickCount - _lastPodcastRequestAt);
				if (wait <= 0)
				{
					_lastPodcastRequestAt = Environment.TickCount;
					return true;
				}
			}
			Thread.Sleep(wait);
		}
	}

	/// <summary>RadioPlay is a separate command path; it shares the same program-request throttle.</summary>
	private void WaitForAnyPodcastSlot()
	{
		while (true)
		{
			int wait;
			lock (_lock)
			{
				wait = PodcastRequestGapMs - unchecked(Environment.TickCount - _lastPodcastRequestAt);
				if (wait <= 0)
				{
					_lastPodcastRequestAt = Environment.TickCount;
					return;
				}
			}
			Thread.Sleep(wait);
		}
	}

	private BrowsePage<Track> LoadProgramPage(string channelId, Dictionary<string, string> cookies, int at, int serial)
	{
		for (int attempt = 0; attempt < 2; attempt++)
		{
			if (!WaitForPodcastSlot(serial, channelId)) return null;
			try
			{
				return Api.RadioPrograms(channelId, cookies, at);
			}
			catch
			{
				if (attempt == 1) throw;
				Thread.Sleep(PodcastRetryDelayMs);
				if (!PodcastStillCurrent(serial, channelId)) return null;
			}
		}
		return null;
	}

	void PostPodcast(Dictionary<string, string> cookies)
	{
		string channelId;
		int serial;
		lock (_lock)
		{
			if (_podcastRequesting || string.IsNullOrEmpty(_podcastRequested)) return;
			channelId = _podcastRequested;
			serial = _podcastSerial;
			_podcastIssuedSerial = serial;
			_podcastRequesting = true;
		}
		Post(delegate
		{
			try
			{
				BrowsePage<Track> page = LoadProgramPage(channelId, cookies, 0, serial);
				if (page == null) return;
				lock (_lock)
				{
					if (_podcastSerial != serial || _podcastChannel != channelId) return;
					_podcastTracks.Clear();
					_podcastTracks.AddRange(page.Rows);
					SortPodcastTracks();
					_podcastOffset = page.Offset;
					_podcastMore = page.More ? "ready" : "end";
					_podcastState = "ready";
					_notice = "";
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					// A superseded channel request may fail because rapid clicks caused a burst.
					// Only the current serial may publish its error or touch the visible list.
					if (_podcastSerial == serial && _podcastChannel == channelId)
					{
						_podcastTracks.Clear();
						_podcastOffset = 0;
						_podcastMore = "end";
						_podcastState = "error";
						_notice = "播客读取失败：" + ex.Message;
					}
				}
			}
			finally
			{
				lock (_lock) { _podcastRequesting = false; }
				bool newer;
				lock (_lock) { newer = _podcastSerial != _podcastIssuedSerial; }
				if (newer) PostPodcast(cookies);
			}
		});
	}

	/// <summary>Append one 20-episode page when the episode list is scrolled to the bottom.</summary>
	public void PodcastMore(string channel, string offset)
	{
		if (_lockedOut)
		{
			return;
		}
		string channelId;
		string at;
		int serial;
		lock (_lock)
		{
			if (!string.IsNullOrEmpty(channel) && !string.Equals(channel, _podcastChannel, StringComparison.Ordinal)) return;
			if (!string.IsNullOrEmpty(offset) && !string.Equals(offset, _podcastOffset.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)) return;
			if (_podcastMore != "ready" && _podcastMore != "error") return;
			channelId = _podcastChannel;
			serial = _podcastSerial;
			at = _podcastOffset.ToString(CultureInfo.InvariantCulture);
			_podcastMore = "loading";
		}
		if (string.IsNullOrEmpty(channelId))
		{
			lock (_lock) { _podcastMore = "end"; }
			return;
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		int start = int.Parse(at, CultureInfo.InvariantCulture);
		Post(delegate
		{
			try
			{
				BrowsePage<Track> page = LoadProgramPage(channelId, cookies, start, serial);
				if (page == null) return;
				lock (_lock)
				{
					if (_podcastSerial != serial || _podcastChannel != channelId) return;
					foreach (Track row in page.Rows)
						if (!_podcastTracks.Any(track => string.Equals(track.Id, row.Id, StringComparison.Ordinal)))
							_podcastTracks.Add(row);
					SortPodcastTracks();
					_podcastOffset = page.Offset;
					_podcastMore = page.More && page.Offset > start ? "ready" : "end";
					_notice = "";
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (_podcastSerial == serial && _podcastChannel == channelId)
					{
						_podcastMore = "error";
						_notice = "加载更多节目失败：" + ex.Message;
					}
				}
			}
		});
	}

	public void RadioPlay(RadioChannel channel)
	{
		if (channel == null)
		{
			return;
		}
		if (_lockedOut)
		{
			SendCommand("radio_play " + channel.Id);
			return;
		}
		Dictionary<string, string> cookies = Api.Session.Cookies;
		lock (_lock)
		{
			_notice = "正在获取电台节目…";
		}
		int epoch = BeginPlayIntent();
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				try
				{
					WaitForAnyPodcastSlot();
					List<Track> list = Api.RadioPrograms(channel.Id, cookies, 0).Rows;
					if (!PlayEpochCurrent(epoch))
					{
						return;
					}
					if (list.Count == 0)
					{
						lock (_lock)
						{
							if (!PlayEpochCurrent(epoch))
							{
								return;
							}
							_notice = "电台没有可播放节目";
							return;
						}
					}
					lock (_lock)
					{
						if (!PlayEpochCurrent(epoch))
						{
							return;
						}
						_queueTracks.Clear();
						_queueTracks.AddRange(list);
						_queueRevision++;
						_priorityNext = null;
						ResetShuffleLocked();
						_index = -1;
						_currentListId = "radio_" + channel.Id;
						_currentList = channel.Name;
						_trackFirst = 1;
						_state = "idle";
						_notice = "";
						_podcastChannel = "";
					}
					StartPlay(0);
				}
				catch (Exception ex)
				{
					lock (_lock)
					{
						if (PlayEpochCurrent(epoch))
						{
							_notice = "电台读取失败：" + ex.Message;
						}
					}
				}
			});
		});
	}

	public void PodcastPlay(string channelId, string songId)
	{
		int index;
		lock (_lock)
		{
			index = _podcastTracks.FindIndex((Track t) => t.Id == songId);
			if (index < 0)
			{
				return;
			}
			_queueTracks.Clear();
			_queueTracks.AddRange(_podcastTracks);
			_queueRevision++;
			_priorityNext = null;
			ResetShuffleLocked();
			_currentListId = "radio_" + channelId;
			_currentList = "网易云播客";
			_trackFirst = 1;
			_index = -1;
			_podcastChannel = channelId;
		}
		// The bump must happen on the caller thread: the worker may be busy with up to six
		// sequential 8 s lyric requests before it reaches this posted StartPlay.
		Interlocked.Increment(ref _lyricRequestSerial);
		int epoch = BeginPlayIntent();
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (PlayEpochCurrent(epoch))
				{
					StartPlay(index);
				}
			});
		});
	}

	public void PodcastPlay(int index)
	{
		lock (_lock)
		{
			if (index < 0 || index >= _podcastTracks.Count)
			{
				return;
			}
			_queueTracks.Clear();
			_queueTracks.AddRange(_podcastTracks);
			_queueRevision++;
			_priorityNext = null;
			ResetShuffleLocked();
			_currentListId = "radio_" + _podcastChannel;
			_currentList = "网易云播客";
			_trackFirst = 1;
			_index = -1;
		}
		// The bump must happen on the caller thread: the worker may be busy with up to six
		// sequential 8 s lyric requests before it reaches this posted StartPlay.
		Interlocked.Increment(ref _lyricRequestSerial);
		int epoch = BeginPlayIntent();
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (PlayEpochCurrent(epoch))
				{
					StartPlay(index);
				}
			});
		});
	}

	public void LoadRecommendations()
	{
		LoadRecommendations(more: false);
	}

	public void LoadRecommendations(bool more)
	{
		if (_lockedOut)
		{
			return;
		}
		int offset;
		HashSet<string> exclude;
		int serial;
		string source;
		lock (_lock)
		{
			if (more && _recommendMore != "ready" && _recommendMore != "error")
			{
				return;
			}
			source = _searchSource;
			serial = ++_recommendSerial;
			_recommendState = "loading";
			if (more)
			{
				_recommendMore = "loading";
				offset = _recommendOffset;
				exclude = new HashSet<string>(_recommended.Select(row => row.Id), StringComparer.Ordinal);
			}
			else
			{
				_recommendMore = "ready";
				_recommendOffset = 0;
				offset = 0;
				exclude = new HashSet<string>(StringComparer.Ordinal);
			}
		}
		Post(delegate
		{
			try
			{
				BrowsePage<Playlist> page = source == "kugou"
					? KugouTopPlaylistsPage(offset, exclude)
					: (more
						? Api.RecommendationPage(offset, exclude)
						: new BrowsePage<Playlist> { Rows = Api.Recommendations(), Offset = 0, More = false });
				lock (_lock)
				{
					if (_recommendSerial != serial
						|| _recommendState != "loading"
						|| (more ? _recommendMore != "loading" : _recommendMore != "ready"))
					{
						return;
					}
					if (!more)
					{
						_recommended.Clear();
					}
					_recommended.AddRange(page.Rows);
					_recommendOffset = page.Offset;
					_recommendState = "ready";
					_recommendMore = more ? (page.More ? "ready" : "end") : "ready";
					if (_notice.StartsWith("推荐读取失败：", StringComparison.Ordinal))
					{
						_notice = "";
					}
				}
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => { lock (_lock) return _recommendSerial == serial; }, () => LoadRecommendations(more)))
				{
					lock (_lock)
					{
						if (_recommendSerial == serial)
						{
							_recommendState = "error";
							_recommendMore = "error";
						}
					}
					return;
				}
				lock (_lock)
				{
					if (_recommendSerial != serial
						|| _recommendState != "loading"
						|| (more ? _recommendMore != "loading" : _recommendMore != "ready"))
					{
						return;
					}
					_recommendState = "error";
					_recommendMore = "error";
					_notice = "推荐读取失败：" + ex.Message;
				}
			}
		});
	}

	private void ResetMix()
	{
		// UpdateMix reads and revalidates these on the state loop. Clear them under the same
		// lock, but keep CancelNext outside: it can join the prefetch reader and must never
		// hold up state readers waiting on _lock.
		lock (_lock)
		{
			_mixTask = null;
			_mixGame = null;
			_mixMarker = null;
			_mixAttempt = "";
		}
		if (Player != null)
		{
			Player.CancelNext();
		}
	}

	private static bool SameMarker(MixMarker a, MixMarker b)
	{
		if (a != null && b != null && a.Serial == b.Serial && a.List == b.List)
		{
			return a.Index == b.Index && string.Equals(a.TrackId, b.TrackId, StringComparison.Ordinal);
		}
		return false;
	}

	private void UpdateMix()
	{
		if (Player == null)
		{
			return;
		}
		// During a chart run the player belongs to the chart once it actually owns StreamPlayer:
		// no queue prefetch may be armed (PlayPcm would crossfade the chart's EOF into the
		// queue's next song) and the chart's transition marker is not ours to consume. While
		// the chart is only loading/ready it does not own the player yet, so the queue keeps
		// its own transition handling.
		if (ManiaOwnsPlayback && _mania.Session.PlayerOwned)
		{
			return;
		}
		MixMarker mixMarker = Player.TakeTransition() as MixMarker;
		if (mixMarker != null)
		{
			lock (_lock)
			{
				if (mixMarker.Serial == _seekSerial && mixMarker.List == _currentListId && mixMarker.Index >= 0 && mixMarker.Index < _queueTracks.Count
					&& string.Equals(_queueTracks[mixMarker.Index].Id, mixMarker.TrackId, StringComparison.Ordinal))
				{
					RecordPosition(mixMarker.Index);
					_index = mixMarker.Index;
					// a seamless prefetch transition never goes through StartPlayAt; it must
					// consume the shuffle plan too, or the preview loops over the first rows.
					NoteTrackStartedLocked(_index);
					_trackFirst = Math.Max(1, Math.Min(_index + 1, Math.Max(1, _queueTracks.Count - 4)));
					_seekSerial++;
					_resumePosition = null;
					_resumeAttempts = 0;
					_seeking = false;
					_lyricsRows.Clear();
					_lyricSource = "";
					_lyricsSong = "";
				}
				else
				{
					mixMarker = null;
				}
			}
			if (mixMarker != null)
			{
				Track lyricTrack = null;
				lock (_lock)
				{
					lyricTrack = ((_index >= 0 && _index < _queueTracks.Count) ? _queueTracks[_index] : null);
				}
				if (lyricTrack != null && !string.IsNullOrEmpty(lyricTrack.Id))
				{
					Post(delegate
					{
						LoadLyrics(lyricTrack);
					});
				}
			}
		}
		object token = Player.GameWatch.Token;
		if (_automix && _mixTask != null && _mixTask.IsCompleted)
		{
			Task<string> mixTask;
			object mixGame;
			MixMarker mixMarker2;
			lock (_lock)
			{
				// ResetMix clears these under this same lock. Consume the completed task, but
				// leave _mixMarker in place as the identity of this handoff: a queue edit or
				// automix off clears/replaces it, and the check below must be able to see that.
				mixTask = _mixTask;
				mixGame = _mixGame;
				mixMarker2 = _mixMarker;
				_mixTask = null;
				_mixGame = null;
			}
			if (mixGame == token && mixMarker2 != null && mixTask != null)
			{
				string text = null;
				try
				{
					text = mixTask.Result;
				}
				catch
				{
				}
				if (!string.IsNullOrEmpty(text))
				{
					lock (_lock)
					{
						int nextAt = NextPosition(manual: false);
						MixMarker b = new MixMarker
						{
							Serial = _seekSerial,
							List = _currentListId,
							Index = nextAt,
							TrackId = (nextAt >= 0 && nextAt < _queueTracks.Count) ? _queueTracks[nextAt].Id : ""
						};
						// SetAutomix(false) can land between the task completing and this handoff.
						// Re-read _automix, the marker identity and the row id under the lock
						// ResetMix uses, then hand the prefetch over while still holding it:
						// PrepareNext only starts a decoder/reader (CancelNext is the one that
						// joins), so a reset cannot slip between the check and the handoff.
						if (_automix && SameMarker(_mixMarker, mixMarker2) && SameMarker(mixMarker2, b))
						{
							double duration = 0.0;
							if (mixMarker2.Index >= 0 && mixMarker2.Index < _queueTracks.Count)
							{
								duration = _queueTracks[mixMarker2.Index].Duration;
							}
							Player.PrepareNext(text, token, mixMarker2, duration);
						}
					}
				}
			}
		}
		if (!_automix || token == null || !Player.Active || Player.AwaitingPlay || Player.Outcome.HasValue)
		{
			return;
		}
		string state;
		lock (_lock)
		{
			state = _state;
		}
		if (state != "playing")
		{
			return;
		}
		int num = NextPosition(manual: false);
		if (num < 0)
		{
			return;
		}
		string songId;
		double duration2;
		string currentListId;
		int seekSerial;
		Track nextTrack;
		lock (_lock)
		{
			if (_index < 0 || num >= _queueTracks.Count)
			{
				return;
			}
			nextTrack = _queueTracks[num];
			songId = nextTrack.Id;
			duration2 = nextTrack.Duration;
			currentListId = _currentListId;
			seekSerial = _seekSerial;
		}
		double pos = Player.Status.Pos;
		MixMarker mixMarker3 = new MixMarker
		{
			Serial = seekSerial,
			List = currentListId,
			Index = num,
			TrackId = songId
		};
		string text2 = mixMarker3.ToString();
		bool flag = ((duration2 > 0.0) ? (duration2 - pos <= 35.0) : (pos >= 4.0));
		lock (_lock)
		{
			if (_mixTask == null && _mixAttempt != text2 && flag)
			{
				_mixAttempt = text2;
				_mixMarker = mixMarker3;
				_mixGame = token;
				string quality = _quality;
				Dictionary<string, string> cookies = Api.Session.Cookies;
				_mixTask = Task.Run(() => IsKugouTrack(nextTrack) ? KugouStream(nextTrack, quality) : Api.PreferredStream(songId, quality, cookies));
			}
		}
	}

	private void MixTick()
	{
		try
		{
			UpdateMix();
		}
		catch
		{
		}
	}

	public void Play(int index)
	{
		// A fresh play request must invalidate an in-flight opt-in lyric chain on the caller's
		// thread, now — the worker may be busy with up to six sequential 8 s HTTP calls and the
		// queue behind it would otherwise keep painting stale rows onto the new song.
		Interlocked.Increment(ref _lyricRequestSerial);
		int epoch = BeginPlayIntent();
		if (_lockedOut)
		{
			lock (_lock)
			{
				if (index >= 0 && index < _queueTracks.Count && IsKugouTrack(_queueTracks[index]))
				{
					_notice = "酷狗曲目需要插件接管播放，请先退出网易云在线助手";
					return;
				}
				_notice = LockedOutNotice();
			}
			DelegateTrack(index);
			return;
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				StartPlayAt(index, 0.0);
			});
		});
	}

	public void StartPlay(int index)
	{
		// A scheduled/carried caller whose epoch was superseded by a Stop or newer play must not
		// touch shared state on its way to StartPlayAt's own rejection: canceling lyrics or
		// leaving audition here would disturb the new intent. Direct calls carry no epoch and
		// keep the fresh-intent path below.
		if (_hasCarriedPlayEpoch && !PlayEpochCurrent(CurrentPlayEpoch()))
		{
			return;
		}
		// StartPlay is reached directly from worker-side paths (radio/playlist/FM fills) as well
		// as from the two posted podcast entries below. Bump here so every one of them cuts an
		// in-flight opt-in lyric chain before any other work on this thread.
		Interlocked.Increment(ref _lyricRequestSerial);
		if (!_hasCarriedPlayEpoch)
		{
			// A direct call is a fresh play intent; posted/scheduled callers keep the epoch
			// their preceding load was queued under.
			Interlocked.Increment(ref _playEpoch);
		}
		if (_lockedOut)
		{
			lock (_lock)
			{
				if (index >= 0 && index < _queueTracks.Count && IsKugouTrack(_queueTracks[index]))
				{
					_notice = "酷狗曲目需要插件接管播放，请先退出网易云在线助手";
					return;
				}
				_notice = LockedOutNotice();
			}
			DelegateTrack(index);
			return;
		}
		StopAudition(restorePause: false);
		StartPlayAt(index, 0.0);
	}

	/// <summary>
	/// The official helper treats private FM as a station: radio/get hands back one track,
	/// and when the queue runs out it keeps the last twenty and appends the next one. Copy
	/// that here instead of replacing the queue with a single song and stopping.
	/// </summary>
	void RefillFm(bool keepResumeAttempts)
	{
		int epoch = CurrentPlayEpoch();
		if (_fmRefilling)
		{
			return;
		}
		_fmRefilling = true;
		try
		{
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			// several Next clicks and the proactive check can queue up together; one fetch
			// serves all of them. Hammering radio/get earns a 405 and freezes the console.
			if ((DateTime.UtcNow - _fmLastFetch).TotalSeconds < FmFetchIntervalSeconds)
			{
				Util.Log("fm refill skipped: within interval");
				lock (_lock)
				{
					if (PlayEpochCurrent(epoch))
					{
						// Result() closed the exhausted stream and Step() only resyncs _state
						// while the player is active: leaving "playing" here keeps a silent row
						// with a playing badge until a later skip opens the refill window.
						_state = "finished";
						_notice = "暂时无法获取歌曲，请稍后重试";
					}
				}
				return;
			}
			_fmLastFetch = DateTime.UtcNow;
			lock (_lock)
			{
				Util.Log("fm refill at idx=" + _index + " of " + _queueTracks.Count);
			}
			Util.Log("fm refill requested");
			lock (_lock)
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				_state = "loading";
				_notice = "正在获取私人 FM…";
			}
			List<Track> fresh = null;
			bool kugouFm = false;
			string lastHash = "";
			double playPos = 0.0;
			lock (_lock)
			{
				kugouFm = _fmKugou;
				if (_queueTracks.Count > 0)
				{
					Track lastTrack = _queueTracks[_queueTracks.Count - 1];
					lastHash = lastTrack.Id ?? "";
					if (IsKugouTrack(lastTrack))
					{
						kugouFm = true;
					}
				}
				playPos = Player != null ? Math.Max(0.0, Player.Status.Pos) : 0.0;
			}
			try
			{
				fresh = kugouFm
					? KugouFmTracks(false, lastHash, (long)Math.Round(playPos))
					: Api.PersonalizedTracks("fm", Api.Session.Cookies);
			}
			catch (Exception ex)
			{
				if (HandleKugouRisk(ex, () => PlayEpochCurrent(epoch), () =>
				{
					_fmLastFetch = DateTime.MinValue;
					RefillFm(keepResumeAttempts);
				}))
				{
					lock (_lock)
					{
						if (PlayEpochCurrent(epoch))
						{
							_state = "idle";
						}
					}
					Util.Log("fm refill risk pending");
					return;
				}
				Util.Log("fm refill error: " + ex.Message);
				lock (_lock)
				{
					if (PlayEpochCurrent(epoch))
					{
						_notice = "获取失败：" + ex.Message;
					}
				}
			}
			int first = -1;
			lock (_lock)
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				if (fresh != null && fresh.Count > 0)
				{
					int keep = Math.Min(20, Math.Max(0, _queueTracks.Count - 1));
					List<Track> tail = _queueTracks.GetRange(_queueTracks.Count - keep, keep);
					first = tail.Count;
					_queueTracks.Clear();
					_queueTracks.AddRange(tail);
					_queueTracks.AddRange(fresh);
					_queueRevision++;
					_currentListId = "fm";
					_currentList = "私人 FM";
					_trackFirst = 1;
					_priorityNext = null;
					ResetShuffleLocked();
				}
			}
			Util.Log("fm refill got " + (fresh == null ? 0 : fresh.Count) + " tracks");
			if (first < 0)
			{
				lock (_lock)
				{
					if (PlayEpochCurrent(epoch))
					{
						_state = "finished";
						_notice = "暂时无法获取歌曲，请稍后重试";
					}
				}
				return;
			}
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			// The retry flag belongs to the failed FM row that triggered this refill; a fresh
			// row from PersonalizedTracks is a real new play and must be counted.
			WithScheduledPlayEpoch(epoch, delegate
			{
				StartPlayAt(first, 0.0);
			});
		}
		finally
		{
			_fmRefilling = false;
		}
	}

	private void StartPlayAt(int index, double position, bool keepResumeAttempts = false)
	{
		// Posted playback carries the epoch captured at enqueue; direct callers use the current
		// epoch under their intent scope. A stale intent must not touch state a newer play, Stop
		// or SMTC enable has already published.
		int epoch = CurrentPlayEpoch();
		lock (_playGate)
		{
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			// pressing play means the listener wants the plugin's own audio, not the external player
			if (SmtcFollowEnabled)
			{
				SetSmtcFollow(false);
			}
		}
		if (_lockedOut)
		{
			return;
		}
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		_playbackFault = "";
		ResetMix();
		Track track = null;
		object token = null;
		bool refill = false;
		lock (_lock)
		{
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			if (index < 0 || index >= _queueTracks.Count)
			{
				if (_currentListId == "fm" && !_fmRefilling)
				{
					Util.Log("fm exhausted at " + index + " of " + _queueTracks.Count);
					refill = true;
				}
				else
				{
					_state = "finished";
					_notice = "歌单已播完或没有更多可播歌曲";
					return;
				}
			}
			else
			{
				track = _queueTracks[index];
				RecordPosition(index);
				_index = index;
				// 1.5.3's online.confirm_play only opens the Now page when seek_serial differs from
				// the serial it sent with the play, so every new play start needs a new serial.
				_seekSerial++;
				// a manual start (Next, a row click, F7) must consume the shuffle plan too; only
				// the seamless prefetch used to, so every Next picked the same plan head again.
				NoteTrackStartedLocked(_index);
				token = Player.GameWatch.Token;
				_state = "loading";
				_notice = "正在加载音源…";
				_blocked = null;
				_lyricsRows.Clear();
				_lyricSource = "";
				_lyricsSong = "";
				_seeking = false;
				_resumePosition = null;
				if (!keepResumeAttempts)
				{
					_resumeAttempts = 0;
					_unavailable.Clear();
					_playbackQuality = null;
					_playbackError = "";
				}
			}
		}
		if (refill)
		{
			RefillFm(keepResumeAttempts);
			return;
		}
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		string text;
		try
		{
			text = string.IsNullOrEmpty(track.LocalPath)
				? (IsKugouTrack(track) ? KugouStream(track, _playbackQuality ?? _quality) : Api.PreferredStream(track.Id, _playbackQuality ?? _quality))
				: track.LocalPath;
		}
		catch (Exception ex)
		{
			if (HandleKugouRisk(ex, () => PlayEpochCurrent(epoch), () => StartPlayAt(index, position, keepResumeAttempts)))
			{
				lock (_lock)
				{
					if (PlayEpochCurrent(epoch))
					{
						_state = "idle";
					}
				}
				return;
			}
			lock (_lock)
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				_state = "idle";
				_notice = "音源请求失败：" + ex.Message;
				return;
			}
		}
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		if (token != Player.GameWatch.Token)
		{
			lock (_lock)
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				_state = "idle";
				_notice = "播放已取消";
			}
			return;
		}
		if (string.IsNullOrEmpty(text))
		{
			// the service has no stream for this track at any quality: copyright, no licence,
			// VIP only. Nothing to retry, so say why and move on.
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			AnnounceUnplayable(index, epoch);
			return;
		}
		ApplyAudioDevice();
		bool started;
		lock (_playGate)
		{
			// Stop takes this gate before bumping the epoch and closing the player: either the
			// start wins and Stop closes it afterwards, or Stop wins and this intent aborts.
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			started = Player.Start(text, token, position, paused: false, track.Duration);
			if (!PlayEpochCurrent(epoch))
			{
				// A Stop or newer play superseded this intent while Start blocked on the gate:
				// close what we just started and leave state/notice to the new owner.
				if (started)
				{
					Player.Close();
				}
				return;
			}
			if (started)
			{
				// Publish the epoch that owns this stream alongside the playing state so Step()
				// attributes its outcome to this intent even if a newer play arrives later.
				Volatile.Write(ref _streamEpoch, epoch);
				lock (_lock)
				{
					_state = "playing";
					_notice = "";
					_seeking = false;
					_blockedCount = 0;
					if (_resumeAttempts > 0)
					{
						_recovery = "resumed:" + _resumeAttempts + ":" + Moment(position);
						Diagnostic("playback-recovered", "attempts=" + _resumeAttempts + ",position=" + Moment(position));
					}
				}
			}
			else
			{
				lock (_lock)
				{
					_state = "idle";
					_notice = string.IsNullOrEmpty(Player.LastError) ? "无法启动音频解码" : Player.LastError;
					_playbackError = _notice;
					Diagnostic("decoder-failed", "error=" + _notice);
				}
			}
		}
		if (!started || !PlayEpochCurrent(epoch))
		{
			return;
		}
		LoadLyrics(track, epoch);
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		RecordHistory(track, !keepResumeAttempts);
	}

	/// <summary>How many times a broken stream is retried before its track is given up on: one for
	/// a source that never made a sound (a dead URL, not a dropped one), three for a connection
	/// that broke mid-song, where losing the position would cost the listener real listening.</summary>
	private static int RetriesBeforeGivingUp(bool heard)
	{
		return heard ? 3 : 1;
	}

	/// <summary>Seconds with three decimals, the form the diagnostics line uses.</summary>
	private static string Moment(double value)
	{
		return Math.Max(0.0, value).ToString("0.###", CultureInfo.InvariantCulture);
	}

	/// <summary>The row order a queue edit produces, as old indices in their new sequence; null
	/// when the edit is not allowed. The playing row is never moved or removed: the player is
	/// reading from it.</summary>
	private static int[] QueueOrder(int length, int index, int current, string operation)
	{
		if (index < 0 || index >= length || index == current)
		{
			return null;
		}
		List<int> positions = new List<int>(length);
		for (int i = 0; i < length; i++)
		{
			positions.Add(i);
		}
		switch (operation)
		{
		case "remove":
			positions.RemoveAt(index);
			break;
		case "next":
			positions.RemoveAt(index);
			int after = positions.IndexOf(current);
			positions.Insert(after < 0 ? positions.Count : after + 1, index);
			break;
		case "up":
			if (index == 0)
			{
				return null;
			}
			positions[index - 1] = index;
			positions[index] = index - 1;
			break;
		case "down":
			if (index >= length - 1)
			{
				return null;
			}
			positions[index + 1] = index;
			positions[index] = index + 1;
			break;
		default:
			return null;
		}
		return positions.ToArray();
	}

	/// <summary>Rewrite the queue and every position that points into it, cancelling any
	/// prefetch only after _lock is released (CancelNext can join the prefetch reader).</summary>
	private void ApplyQueueEdit(int index, string operation)
	{
		bool changed;
		lock (_lock)
		{
			changed = ApplyQueueEditLocked(index, operation);
		}
		if (changed)
		{
			// The row order moved under any prefetch already handed to the player: its marker
			// still names the old index, so cancel that transition before EOF can crossfade into
			// a song that is no longer the row on screen. Outside _lock because CancelNext can
			// join the prefetch reader, which must not hold up state readers.
			ResetMix();
		}
	}

	/// <summary>Do the actual rewrite; the caller holds _lock.</summary>
	private bool ApplyQueueEditLocked(int index, string operation)
	{
		int[] order = QueueOrder(_queueTracks.Count, index, _index, operation);
		if (order == null)
		{
			return false;
		}
		Dictionary<int, int> remap = new Dictionary<int, int>(order.Length);
		List<Track> rows = new List<Track>(order.Length);
		for (int i = 0; i < order.Length; i++)
		{
			remap[order[i]] = i;
			rows.Add(_queueTracks[order[i]]);
		}
		_queueTracks.Clear();
		_queueTracks.AddRange(rows);
		int moved;
		_index = remap.TryGetValue(_index, out moved) ? moved : -1;
		List<int> history = new List<int>();
		foreach (int old in _shuffleHistory)
		{
			if (remap.TryGetValue(old, out moved))
			{
				history.Add(moved);
			}
		}
		_shuffleHistory.Clear();
		_shuffleHistory.AddRange(history);
		int priority = remap.TryGetValue(index, out moved) ? moved : -1;
		_priorityNext = (operation == "next" && priority >= 0) ? priority
			: ((_priorityNext.HasValue && remap.TryGetValue(_priorityNext.Value, out moved)) ? moved : (int?)null);
		_trackFirst = Math.Min(_trackFirst, Math.Max(1, _queueTracks.Count - 4));
		_queueRevision++;
		return true;
	}

	/// <summary>Move, drop or promote a queue row. The playing row is off limits: the decoder is
	/// reading from it, and an edit that moved it would desync the stream from the list.</summary>
	public void QueueEdit(int index, string operation)
	{
		if (_lockedOut)
		{
			Dictionary<string, string> helper = HelperState();
			if (Value(helper, "list_id") != _currentListId)
			{
				return;
			}
			SendCommand("queue_edit " + _currentListId + " " + (index + 1).ToString(CultureInfo.InvariantCulture)
				+ " " + Value(helper, "queue_revision") + " " + operation);
			return;
		}
		ApplyQueueEdit(index, operation);
	}

	/// <summary>Send a search hit to the front of the queue without interrupting the current song;
	/// with nothing queued it seeds the list and takes the first slot. Validate, append and reorder
	/// in one _lock scope so a refill cannot slip in between and strand the hit on the new list;
	/// CancelNext still runs after the lock is released.</summary>
	public void SearchEnqueue(int index)
	{
		if (_lockedOut)
		{
			Dictionary<string, string> helper = HelperState();
			if (Value(helper, "search_serial") != _searchSerial.ToString(CultureInfo.InvariantCulture))
			{
				return;
			}
			SendCommand("search_enqueue " + _searchSerial.ToString(CultureInfo.InvariantCulture)
				+ " " + (index + 1).ToString(CultureInfo.InvariantCulture));
			return;
		}
		bool changed = false;
		lock (_lock)
		{
			if (index < 0 || index >= _searchResults.Count || _state == "loading")
			{
				return;
			}
			Track track = _searchResults[index];
			if (_queueTracks.Count == 0)
			{
				_queueTracks.Add(track);
				_currentListId = "search-" + _searchSerial.ToString(CultureInfo.InvariantCulture);
				_currentList = "搜索结果";
				_trackFirst = 1;
				ResetShuffleLocked();
				_priorityNext = 0;
				_queueRevision++;
				return;
			}
			// Append and reorder before releasing the lock: a concurrent LoadPlaylist/FM refill
			// must not be able to replace the queue with the hit still unapplied.
			int added = _queueTracks.Count;
			_queueTracks.Add(track);
			changed = ApplyQueueEditLocked(added, "next");
		}
		if (changed)
		{
			ResetMix();
		}
	}

	/// <summary>The shared calibration file holds one offset per source (local / netease / smtc);
	/// a value outside the game's ±3 s range is clamped rather than trusted.</summary>
	internal static Dictionary<string, int> ParseLyricOffsets(string text)
	{
		var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (string source in LyricOffsetSources)
		{
			offsets[source] = 0;
		}
		if (string.IsNullOrEmpty(text))
		{
			return offsets;
		}
		foreach (string source in LyricOffsetSources)
		{
			Match match = Regex.Match(text, "(?m)^" + source + "=(-?[0-9]{1,5})");
			if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
			{
				offsets[source] = Math.Max(-3000, Math.Min(3000, ms));
			}
		}
		return offsets;
	}

	/// <summary>Legacy netease-only reader kept for existing callers.</summary>
	private static int LyricOffsetMs(string text)
	{
		return ParseLyricOffsets(text)["netease"];
	}

	static string LyricOffsetKey(string source)
	{
		if (string.Equals(source, "local", StringComparison.OrdinalIgnoreCase))
		{
			return "local";
		}
		if (string.Equals(source, "smtc", StringComparison.OrdinalIgnoreCase))
		{
			return "smtc";
		}
		return "netease";
	}

	/// <summary>Persist one source's lyric calibration, preserving the other two lines the mod
	/// writes to the same file.</summary>
	public int SetLyricOffsetForSource(string source, int ms)
	{
		string key = LyricOffsetKey(source);
		int clamped = Math.Max(-3000, Math.Min(3000, ms));
		if (_lockedOut)
		{
			// The helper owns ncm_lyric_offsets.txt while it holds the lock: keep the listener's
			// pick in the plugin's own file (Root) and never write the helper's data root.
			Dictionary<string, int> picked;
			string pickedText = ReadSetting("ncm_lyric_offsets_pick.txt", null);
			try
			{
				picked = ParseLyricOffsets(string.IsNullOrEmpty(pickedText)
					? (Util.ReadText(Path.Combine(StateRootWithFreshFile(), "ncm_lyric_offsets.txt")) ?? "")
					: pickedText);
			}
			catch
			{
				picked = ParseLyricOffsets("");
			}
			picked[key] = clamped;
			WriteSetting("ncm_lyric_offsets_pick.txt",
				"local=" + picked["local"].ToString(CultureInfo.InvariantCulture) + "\n"
				+ "netease=" + picked["netease"].ToString(CultureInfo.InvariantCulture) + "\n"
				+ "smtc=" + picked["smtc"].ToString(CultureInfo.InvariantCulture) + "\n");
			lock (_lock)
			{
				_lyricOffsets["local"] = picked["local"];
				_lyricOffsets["netease"] = picked["netease"];
				_lyricOffsets["smtc"] = picked["smtc"];
			}
			_lyricOffsetAt = DateTime.UtcNow;
			return clamped;
		}
		Dictionary<string, int> offsets;
		try
		{
			offsets = ParseLyricOffsets(Util.ReadText(ModPath("ncm_lyric_offsets.txt")) ?? "");
		}
		catch
		{
			offsets = ParseLyricOffsets("");
		}
		offsets[key] = clamped;
		try
		{
			Util.AtomicWrite(ModPath("ncm_lyric_offsets.txt"),
				"local=" + offsets["local"].ToString(CultureInfo.InvariantCulture) + "\n"
				+ "netease=" + offsets["netease"].ToString(CultureInfo.InvariantCulture) + "\n"
				+ "smtc=" + offsets["smtc"].ToString(CultureInfo.InvariantCulture) + "\n");
		}
		catch
		{
			lock (_lock)
			{
				return (int)Math.Round(ActiveLyricOffsetLocked());
			}
		}
		lock (_lock)
		{
			_lyricOffsets["local"] = offsets["local"];
			_lyricOffsets["netease"] = offsets["netease"];
			_lyricOffsets["smtc"] = offsets["smtc"];
		}
		_lyricOffsetAt = DateTime.UtcNow;
		return clamped;
	}

	/// <summary>Apply a locked-out lyric-offset pick to the shared file once the plugin owns
	/// playback again, then drop the pick so a later game-side change is not shadowed. While
	/// locked out the helper owns the shared file: it is read as fallback, never written.</summary>
	private void SyncLyricOffsets()
	{
		if (_lockedOut)
		{
			return;
		}
		string pick = ReadSetting("ncm_lyric_offsets_pick.txt", null);
		if (string.IsNullOrEmpty(pick) || !Regex.IsMatch(pick, "(?m)^(local|netease|smtc)=-?[0-9]{1,5}"))
		{
			return;
		}
		Dictionary<string, int> offsets = ParseLyricOffsets(pick);
		try
		{
			Util.AtomicWrite(ModPath("ncm_lyric_offsets.txt"),
				"local=" + offsets["local"].ToString(CultureInfo.InvariantCulture) + "\n"
				+ "netease=" + offsets["netease"].ToString(CultureInfo.InvariantCulture) + "\n"
				+ "smtc=" + offsets["smtc"].ToString(CultureInfo.InvariantCulture) + "\n");
		}
		catch
		{
			return;
		}
		try
		{
			File.Delete(Path.Combine(Root, "ncm_lyric_offsets_pick.txt"));
		}
		catch
		{
		}
	}

	/// <summary>Adjust the offset of the active playback source (local list -> local=, otherwise
	/// netease=).</summary>
	public int SetLyricOffsetMs(int ms)
	{
		string source;
		lock (_lock)
		{
			source = ActiveLyricOffsetSource(_currentListId);
		}
		return SetLyricOffsetForSource(source, ms);
	}

	/// <summary>Re-read the calibration at most once a second: the game writes it from its own
	/// settings page, and a refresh every 200 ms would be a file read per frame of lyric.</summary>
	private void RefreshLyricOffset()
	{
		DateTime now = DateTime.UtcNow;
		if ((now - _lyricOffsetAt).TotalMilliseconds < 900.0)
		{
			return;
		}
		_lyricOffsetAt = now;
		Dictionary<string, int> offsets;
		try
		{
			offsets = ParseLyricOffsets(Util.ReadText(ModPath("ncm_lyric_offsets.txt")) ?? "");
		}
		catch
		{
			offsets = ParseLyricOffsets("");
		}
		lock (_lock)
		{
			foreach (string source in LyricOffsetSources)
			{
				_lyricOffsets[source] = offsets[source];
			}
		}
	}

	private static string UnplayablePattern(Track track)
	{
		return string.IsNullOrEmpty(track.Artist) ? "歌曲「{0}」无法播放" : "歌曲「{0} - {1}」无法播放";
	}

	private static object[] UnplayableArgs(Track track)
	{
		string title = string.IsNullOrEmpty(track.Title) ? "未知歌曲" : track.Title;
		return string.IsNullOrEmpty(track.Artist) ? new object[] { title } : new object[] { track.Artist, title };
	}

	/// <summary>The sentence shown in place of a lyric, in the language the plugin is set to.
	/// Song and artist are never translated, only the sentence around them.</summary>
	private static string UnplayableText(Track track, string lang)
	{
		return Words.F(lang, UnplayablePattern(track), UnplayableArgs(track));
	}

	/// <summary>Say on the lyric line why a track cannot be played, then move on. The line is held
	/// for a moment because the game polls ncm_state.txt: a single 200 ms write would be missed.
	/// The announcing intent's epoch gates both the state writes and Player.Close under
	/// _playGate, so a stale worker that returns an empty stream after a newer play started
	/// cannot clobber that play's state or close its stream.</summary>
	private void AnnounceUnplayable(int index, int epoch)
	{
		lock (_playGate)
		{
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			lock (_lock)
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				if (index < 0 || index >= _queueTracks.Count)
				{
					return;
				}
				Track track = _queueTracks[index];
				_unavailable.Add(track.Id);
				_blockedCount++;
				if (_blockedCount > _queueTracks.Count)
				{
					// not one track of the queue plays: stop here rather than cycle for ever
					_blocked = null;
					_blockedIndex = -1;
					_blockedCount = 0;
					_state = "finished";
					_notice = "歌单中没有可播放的歌曲";
					return;
				}
				string line = UnplayableText(track, I18n.CurrentLang);
				_blocked = line;
				_blockedIndex = index;
				_blockedEpoch = epoch;
				_blockedUntil = DateTime.UtcNow.AddMilliseconds(AnnounceMs);
				_state = "buffering";
				// the lyric panel carries the sentence; the notice only explains the move
				_notice = I18n.Text("正在切到下一首…");
				// the state file only carries the sentence: keep the id and the level asked for,
				// or a report of "it will not play" cannot be told from a broken download
				Util.Log("unplayable id=" + track.Id + " quality=" + (_playbackQuality ?? _quality));
			}
			// The track being left must not keep playing under a "skipping" notice: left running,
			// it also reported "playing" on the next tick and the pending advance was dropped.
			if (PlayEpochCurrent(epoch) && Player != null)
			{
				Player.Close();
			}
		}
	}

	/// <summary>Whether the announced skip is due and still belongs to the track on screen.
	/// Judged on the queue index, never on _state: the stream being left reports "playing"
	/// until it is closed, and that status once cancelled every advance.</summary>
	private bool BlockedDue()
	{
		lock (_lock)
		{
			return _blocked != null && DateTime.UtcNow >= _blockedUntil && _index == _blockedIndex;
		}
	}

	/// <summary>Move on once the announcement has had its time on screen, unless something else
	/// (a stop, a click on another track, the game closing) already took the player away.</summary>
	private void AdvanceBlocked()
	{
		int epoch;
		lock (_lock)
		{
			if (!BlockedDue())
			{
				return;
			}
			epoch = _blockedEpoch;
			_blocked = null;
			_blockedIndex = -1;
		}
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		NextSkippingUnavailable(epoch);
	}

	private void NextSkippingUnavailable(int epoch)
	{
		StopAudition(restorePause: false);
		PostAtEpoch(epoch, delegate
		{
			// Reject a stale skip before NextPosition can rebuild/clear the shuffle plan.
			if (!PlayEpochCurrent(CurrentPlayEpoch()))
			{
				return;
			}
			int next = NextPosition(manual: true, skipUnavailable: true, epoch: CurrentPlayEpoch());
			if (next < 0)
			{
				return;
			}
			StartPlayAt(next, 0.0);
		});
	}

	private void LoadLyrics(Track track, int playEpoch = int.MinValue)
	{
		if (!_lyricsEnabled || track == null)
		{
			return;
		}
		string song = track.Id;
		string localPath = track.LocalPath ?? "";
		try
		{
			// A newer load or a Stop bumps the serial; every network step down the stack checks
			// this gate, and stale rows are dropped before they can touch _lyricsRows or the
			// preview file. A play-owned load also pins the playback epoch, so a Stop landing
			// before this serial bump cannot let the load publish lyrics for a stopped song.
			int serial = Interlocked.Increment(ref _lyricRequestSerial);
			if (playEpoch != int.MinValue && !PlayEpochCurrent(playEpoch))
			{
				return;
			}
			Func<bool> stillCurrent = () => Volatile.Read(ref _lyricRequestSerial) == serial
				&& (playEpoch == int.MinValue || PlayEpochCurrent(playEpoch));
			List<LyricLine> collection;
			string lyricSource = "";
			if (!string.IsNullOrEmpty(localPath))
			{
				string lrc = Path.ChangeExtension(localPath, ".lrc");
				if (File.Exists(lrc))
				{
					collection = Lyrics.Build("", File.ReadAllText(lrc, Encoding.UTF8), "");
					lyricSource = "local";
				}
				else
				{
					collection = new List<LyricLine>();
				}
			}
			else if (IsKugouTrack(track))
			{
				collection = Kugou.LyricsFor(song, (int)Math.Round(track.Duration), (track.Title + " " + track.Artist).Trim());
				if (collection.Count == 0 && UiState.OnlineLyricMatch && stillCurrent())
				{
					collection = OnlineLyricFallback.ResolveGated(track.Title, track.Artist, track.Album,
						(int)Math.Round(track.Duration), OnlineLyricFallback.HttpGet, stillCurrent);
				}
			}
			else
			{
				collection = Api.LyricsFor(song, stillCurrent);
				lyricSource = collection.Count > 0 ? (NeteaseClient.LastLyricsSource ?? "") : "";
			}
			if (!stillCurrent())
			{
				return;
			}
			List<LyricLine> previewLines = null;
			string revision = "";
			bool previewChanged = false;
			lock (_lock)
			{
				if (playEpoch != int.MinValue && !PlayEpochCurrent(playEpoch))
				{
					return;
				}
				if (_index >= 0 && _index < _queueTracks.Count && _queueTracks[_index].Id == song)
				{
					_lyricsRows.Clear();
					_lyricSource = "";
					_lyricsRows.AddRange(collection);
					_lyricSource = lyricSource;
					_lyricsSong = song;
					_lyricsRevisionTick++;
					// snapshot under the lock: Publish and the lyric renderer read the live list
					previewLines = new List<LyricLine>(_lyricsRows);
					revision = _lyricsSong + "|" + previewLines.Count.ToString(CultureInfo.InvariantCulture)
						+ "|" + _lyricsRevisionTick.ToString(CultureInfo.InvariantCulture);
					previewChanged = !string.Equals(revision, _lyricPreviewRevision, StringComparison.Ordinal);
				}
			}
			// A stale revision must not repaint the game's hover bubble with a different file.
			// The file is written first; only then is the revision published under the same lock
			// Publish reads, so the two sides always observe a consistent pair.
			if (previewChanged)
			{
				if (playEpoch != int.MinValue && !PlayEpochCurrent(playEpoch))
				{
					return;
				}
				Util.AtomicWrite(ModPath("ncm_lyric_preview.txt"), BuildLyricPreview(revision, previewLines, PreviewIncludesTranslation()));
				lock (_lock)
				{
					if (playEpoch != int.MinValue && !PlayEpochCurrent(playEpoch))
					{
						return;
					}
					_lyricPreviewRevision = revision;
				}
			}
		}
		catch
		{
		}
	}

	/// <summary>1.5.4's hover preview parses an optional third TAB column as the translation,
	/// while 1.5.3 reads the whole remainder after the timestamp as the original text. Only
	/// mods known to be 1.5.4 or newer get the column; unknown versions keep the legacy form.</summary>
	bool PreviewIncludesTranslation()
	{
		string version = _dataHub != null ? _dataHub.ModVersion : "";
		return Version.TryParse(version, out Version parsed) && parsed >= new Version(1, 5, 4);
	}

	/// <summary>The 1.5.3 game reads a revision line followed by "&lt;seconds F3&gt; TAB &lt;text&gt;"
	/// rows from ncm_lyric_preview.txt whenever preview_rev changes; 1.5.4 appends the
	/// translation as a third TAB-separated column. Hovering the progress bar picks the line at
	/// that time; nothing here seeks the player.</summary>
	internal static string BuildLyricPreview(string revision, IEnumerable<LyricLine> lines, bool includeTranslation = false)
	{
		var body = new StringBuilder();
		body.Append(revision ?? "").Append('\n');
		if (lines != null)
		{
			foreach (LyricLine line in lines)
			{
				if (line == null)
				{
					continue;
				}
				body.Append(line.At.ToString("F3", CultureInfo.InvariantCulture))
					.Append('\t').Append(line.Text ?? "");
				if (includeTranslation)
				{
					body.Append('\t').Append(line.Translation ?? "");
				}
				body.Append('\n');
			}
		}
		return body.ToString();
	}

	private void RecordPosition(int index)
	{
		if (_priorityNext.HasValue && index == _priorityNext.Value)
		{
			_priorityNext = null;
		}
		if (_shuffleHistory.Count == 0 || _shuffleHistory[_shuffleHistory.Count - 1] != index)
		{
			_shuffleHistory.Add(index);
			if (_shuffleHistory.Count > 80)
			{
				_shuffleHistory.RemoveAt(0);
			}
		}
	}

	private int NextPosition(bool manual, bool skipUnavailable = false, int epoch = int.MinValue)
	{
		HashSet<string> blocked = skipUnavailable ? _unavailable : null;
		lock (_lock)
		{
			// A stale caller must not rebuild or clear the shuffle plan for a newer intent.
			if (epoch != int.MinValue && !PlayEpochCurrent(epoch))
			{
				return -1;
			}
			if (_priorityNext.HasValue && !IsBlocked(_priorityNext.Value))
			{
				// a row the listener moved up to play next wins over the order, even shuffle
				return _priorityNext.Value;
			}
			// FM is a stream: always walk forward to the end so RefillFm can fetch the next
			if (_currentListId == "fm")
			{
				return _index + 1;
			}
			if (_order == "loop" && _queueTracks.Count > 0 && _index >= _queueTracks.Count - 1 && !IsBlocked(0))
			{
				return 0;
			}
			if (_order == "repeat" && !manual && _index >= 0 && !IsBlocked(_index))
			{
				return _index;
			}
			if (_order != "shuffle" || _queueTracks.Count < 2)
			{
				if (blocked == null)
				{
					return _index + 1;
				}
				for (int i = Math.Max(0, _index + 1); i < _queueTracks.Count; i++)
				{
					if (!IsBlocked(i))
					{
						return i;
					}
				}
				return _queueTracks.Count;
			}
			// One pass builds the id -> index map: re-fetching a playlist keeps the ids but
			// hands back new Track instances, so IndexOf(next) matched nothing and the plan
			// could never advance. Same map as UpcomingLocked.
			var byId = new Dictionary<string, int>(StringComparer.Ordinal);
			for (int i = 0; i < _queueTracks.Count; i++)
			{
				Track track = _queueTracks[i];
				if (track != null && track.Id != null && !byId.ContainsKey(track.Id))
				{
					byId[track.Id] = i;
				}
			}
			for (int pass = 0; pass < 2; pass++)
			{
				List<Track> plan = EnsureShufflePlanLocked();
				foreach (Track next in plan)
				{
					int at;
					if (next != null && next.Id != null && byId.TryGetValue(next.Id, out at)
						&& at != _index && !IsBlocked(at))
					{
						return at;
					}
				}
				// one full shuffled round is used up: start another. Peeking must never
				// consume the plan: the automix prefetch asks for the next row on every tick.
				_shufflePlan = null;
			}
			return _queueTracks.Count;
		}

		bool IsBlocked(int i)
		{
			return blocked != null && i >= 0 && i < _queueTracks.Count && blocked.Contains(_queueTracks[i].Id);
		}
	}

	public void Next()
	{
		// See Play(): cancel any opt-in lyric lookup before the worker queues this track.
		Interlocked.Increment(ref _lyricRequestSerial);
		int epoch = BeginPlayIntent();
		if (_lockedOut)
		{
			SendCommand("next");
			return;
		}
		StopAudition(restorePause: false);
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				// The posted delegate carries the scheduled epoch: reject a stale Next before
				// NextPosition can rebuild/clear the shuffle plan for a newer intent. The epoch
				// gate inside NextPosition covers a Stop landing after this check.
				if (!PlayEpochCurrent(CurrentPlayEpoch()))
				{
					return;
				}
				int next = NextPosition(manual: true, epoch: CurrentPlayEpoch());
				if (next < 0)
				{
					return;
				}
				StartPlayAt(next, 0.0);
			});
		});
	}

	public void Previous()
	{
		// See Play(): cancel any opt-in lyric lookup before the worker queues this track.
		Interlocked.Increment(ref _lyricRequestSerial);
		int epoch = BeginPlayIntent();
		if (_lockedOut)
		{
			SendCommand("prev");
			return;
		}
		StopAudition(restorePause: false);
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				// The posted delegate carries the scheduled epoch: reject a stale Previous before
				// it can pop _shuffleHistory for a newer intent.
				if (!PlayEpochCurrent(CurrentPlayEpoch()))
				{
					return;
				}
				int index;
				lock (_lock)
				{
					if (_order == "shuffle" && _shuffleHistory.Count > 1)
					{
						_shuffleHistory.RemoveAt(_shuffleHistory.Count - 1);
						index = _shuffleHistory[_shuffleHistory.Count - 1];
					}
					else
					{
						index = Math.Max(0, _index - 1);
					}
				}
				StartPlayAt(index, 0.0);
			});
		});
	}

	public void Toggle()
	{
		if (_lockedOut)
		{
			SendCommand("toggle");
			return;
		}
		// Observed before reading the transport: a Stop or newer play that lands between this
		// snapshot and the play path below must win instead of being overwritten by this click.
		int observedEpoch = CurrentPlayEpoch();
		StopAudition(restorePause: false);
		bool cancel = false;
		double position = 0.0;
		int attempts = 0;
		lock (_lock)
		{
			if (_state == "playing" || _state == "paused")
			{
				bool flag = _state == "playing";
				if (flag || (Player != null && Player.Active))
				{
					Player.Pause(flag);
					// the transport follows the click even when there is no mixer to suspend
					_state = (flag ? "paused" : "playing");
					return;
				}
				// a restored paused session has no decoder: pressing Play starts it at the
				// saved position, and the transport must flip on this click, not when the
				// decoder eventually reports ready
				position = _resumePosition.GetValueOrDefault();
				_state = "playing";
			}
			else if (_state == "buffering" && _resumePosition.HasValue)
			{
				// the user wants the retries to stop, not another attempt at them
				cancel = true;
				position = _resumePosition.Value;
				attempts = _resumeAttempts;
			}
			else if (_resumePosition.HasValue)
			{
				// play again picks the track up where the stream broke
				position = _resumePosition.Value;
			}
		}
		if (cancel)
		{
			lock (_playGate)
			{
				Interlocked.Increment(ref _playEpoch);
				if (Player != null)
				{
					Player.Close();
				}
				lock (_lock)
				{
					_state = "idle";
					_notice = "已取消续播，点播放可继续";
					_recovery = "cancelled:" + attempts + ":" + Moment(position);
				}
			}
			return;
		}
		if (!TryBeginPlayIntent(observedEpoch, out int epoch))
		{
			return;
		}
		double from = position;
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				int num;
				lock (_lock)
				{
					num = ((_index >= 0) ? _index : 0);
				}
				StartPlayAt((num >= 0) ? num : 0, from);
			});
		});
	}

	/// <summary>A user seek restarts the decoder on the same stream and must invalidate any
	/// Recover queued for the old break point, even when some other thread happens to be inside
	/// WithScheduledPlayEpoch. Room drift seeks pass carriedEpoch: true to keep the stream intent
	/// their cue published; the default false covers every user-facing caller.</summary>
	public void Seek(double position, bool carriedEpoch = false)
	{
		Seek(position, carriedEpoch, null);
	}

	/// <summary>Seek with an optional mod echo: the list, row and serial the game was shown. The
	/// echo is matched again under _lock immediately before Player.Seek so a worker starting the
	/// next row between Command's check and this call cannot receive the old row's position.</summary>
	private void Seek(double position, bool carriedEpoch, string[] echo)
	{
		if (_lockedOut)
		{
			Dictionary<string, string> state = HelperState();
			string listId = Value(state, "list_id");
			if (!string.IsNullOrEmpty(listId))
			{
				SendCommand("seek " + listId + " " + Value(state, "index") + " " + Value(state, "seek_serial") + " " + Number(position));
			}
			return;
		}
		if (echo != null)
		{
			lock (_lock)
			{
				if (!SeekFieldsMatch(echo))
				{
					return;
				}
			}
		}
		ResetMix();
		StopAudition(restorePause: false);
		lock (_lock)
		{
			if (echo != null && !SeekFieldsMatch(echo))
			{
				return;
			}
			if (_state != "playing" && _state != "paused")
			{
				return;
			}
			double num = TrackDuration();
			if (!(num <= 0.0))
			{
				position = Math.Max(0.0, Math.Min(position, num - 0.15));
				// Seek restarts the decoder and StreamPlayer builds a new WaveOut from DeviceIndex:
				// refresh it, or a device picked mid-playback stays on the old output.
				ApplyAudioDevice();
				if (Player.Seek(position))
				{
					// A user seek restarts this decoder at a new position but keeps the same stream.
					// Give it a fresh play intent and republish the epoch that owns the stream, so a
					// Recover queued for the pre-seek break point fails PlayEpochCurrent instead of
					// restarting at the old position or marking the seeked song unplayable. Use the
					// explicit caller flag, not the process-wide _hasCarriedPlayEpoch: another
					// thread's scheduled work must not suppress this user seek's intent. Keep the
					// local name distinct: StartPlayAt's pinned writes use exactly
					// "Volatile.Write(ref _streamEpoch, epoch)".
					if (!carriedEpoch)
					{
						int seekEpoch = BeginPlayIntent();
						Volatile.Write(ref _streamEpoch, seekEpoch);
					}
					_seekSerial++;
					_seeking = true;
				}
			}
		}
	}

	/// <summary>Repeat one lyric sentence so the listener can hear it again without hunting for
	/// its start: the stream jumps back to the sentence's own first moment, for ninety seconds
	/// or until they do something else.</summary>
	public void Audition(double start, double end)
	{
		if (_lockedOut)
		{
			Dictionary<string, string> state = HelperState();
			string listId = Value(state, "list_id");
			if (!string.IsNullOrEmpty(listId))
			{
				SendCommand("audition " + listId + " " + Value(state, "index") + " " + Value(state, "seek_serial")
					+ " " + Number(start) + " " + Number(end));
			}
			return;
		}
		ResetMix();
		lock (_lock)
		{
			if (_state != "playing" && _state != "paused")
			{
				return;
			}
			double duration = TrackDuration();
			if (duration <= 0.0)
			{
				return;
			}
			end = Math.Min(end, duration - 0.15);
			if (end - start < 0.45)
			{
				// a fragment shorter than a syllable is not worth a decoder restart
				return;
			}
			ApplyAudioDevice();
			if (!Player.Seek(start))
			{
				return;
			}
			_seekSerial++;
			_seeking = true;
			_audition = true;
			_auditionStart = start;
			_auditionEnd = end;
			_auditionPaused = _state == "paused";
			_auditionUntil = DateTime.UtcNow.AddSeconds(90.0);
		}
	}

	/// <summary>Stop repeating, and put the song back the way the listener had it.</summary>
	public void StopAudition(bool restorePause = true)
	{
		bool paused;
		lock (_lock)
		{
			if (!_audition)
			{
				return;
			}
			_audition = false;
			paused = _auditionPaused;
			_auditionPaused = false;
		}
		if (!restorePause || !paused || Player == null || !Player.Active)
		{
			return;
		}
		if (Player.Pause(true))
		{
			lock (_lock)
			{
				_state = "paused";
			}
		}
	}

	/// <summary>Keep the sentence looping: the decoder does not know it is inside a fragment, so
	/// the engine puts it back at the start each time it reaches the end.</summary>
	private void CheckAudition()
	{
		if (!_audition)
		{
			return;
		}
		if (DateTime.UtcNow >= _auditionUntil)
		{
			StopAudition();
			return;
		}
		if (Player == null || !Player.Active || Player.AwaitingPlay || Player.Status.State != "playing")
		{
			return;
		}
		if (Player.Status.Pos < _auditionEnd)
		{
			return;
		}
		ApplyAudioDevice();
		if (Player.Seek(_auditionStart))
		{
			_seekSerial++;
			_seeking = true;
		}
	}

	/// <summary>Open or close the game's lyric window. The row is clamped rather than rejected:
	/// a window at the end of the song still has something to show.</summary>
	public void LyricWindow(int? center)
	{
		lock (_lock)
		{
			_lyricWindow = (!center.HasValue || _lyricsRows.Count == 0)
				? (int?)null
				: Math.Max(0, Math.Min(center.Value, _lyricsRows.Count - 1));
		}
	}

	private double TrackDuration()
	{
		if (_index >= 0 && _index < _queueTracks.Count)
		{
			double duration = _queueTracks[_index].Duration;
			if (duration > 0.0)
			{
				return duration;
			}
		}
		if (Player == null)
		{
			return 0.0;
		}
		return Player.Status.Dur;
	}

	/// <summary>1.5.4's game exit: the mod sends "stop" from on_disable, and a crash or forced
	/// close shows up as the watched pid disappearing. Only the enabled switch ends playback;
	/// it never touches an external player in SMTC follow mode.</summary>
	private void DetectGameExit()
	{
		int pid = Player != null && Player.GameWatch != null ? Player.GameWatch.Pid : 0;
		int previous = _gamePidSeen;
		if (pid == previous)
		{
			return;
		}
		_gamePidSeen = pid;
		if (previous > 0)
		{
			HandleGameExit();
		}
	}

	private void HandleGameExit()
	{
		if (!StopOnGameExit)
		{
			return;
		}
		bool playing;
		lock (_lock)
		{
			playing = _state == "playing" || _state == "paused" || _state == "buffering";
		}
		if (!SmtcFollowEnabled)
		{
			// The game exiting ends any chart run too: tear its session down before stopping so
			// the keep deadline cannot restore the displaced queue song after the exit stop.
			if (_mania != null && (ManiaOwnsPlayback || _mania.Session.PlayerOwned
				|| !string.IsNullOrEmpty(_mania.Session.QueueMedia)))
			{
				EndManiaRun(false);
			}
			StopPlayback();
		}
		bool inRoom = _session != null && _session.InRoom;
		if (inRoom)
		{
			RoomAct("leave");
		}
		if (playing || inRoom)
		{
			Diagnostic("game-exit", SmtcFollowEnabled ? "external" : "stopped");
		}
	}

	public void StopPlayback()
	{
		// Any in-flight opt-in lyric look-up must stop before its rows can repaint a stopped player.
		Interlocked.Increment(ref _lyricRequestSerial);
		if (_lockedOut)
		{
			SendCommand("stop");
			return;
		}
		lock (_playGate)
		{
			Interlocked.Increment(ref _playEpoch);
			ResetMix();
			StopAudition(restorePause: false);
			if (Player != null)
			{
				Player.Close();
			}
			lock (_lock)
			{
				_state = "idle";
				_notice = "";
				// a stop cancels the announced skip: otherwise the pending advance would start
				// playing again two seconds after the user asked for silence
				_blocked = null;
				_blockedIndex = -1;
				_lyricsRows.Clear();
				_lyricSource = "";
				_lyricsSong = "";
				_seeking = false;
				_resumePosition = null;
				_resumeAttempts = 0;
			}
		}
	}

	public void SetVolume(int volume)
	{
		if (_lockedOut)
		{
			SendCommand("vol_set " + volume.ToString(CultureInfo.InvariantCulture));
			return;
		}
		if (Player != null)
		{
			Player.SetVolume(volume);
			SaveQueue();
			// DragVolume fires per mouse move; keep the restart fallback without a file write
			// on every pixel.
			if (DateTime.UtcNow >= _volumeSavedAt)
			{
				WriteSetting("ncm_volume.txt", Player.Volume.ToString(CultureInfo.InvariantCulture));
				_volumeSavedAt = DateTime.UtcNow.AddMilliseconds(500);
			}
		}
	}

	/// <summary>Write the current volume now. SetVolume throttles its file write so a drag
	/// does not rewrite ncm_volume.txt on every pixel; the last value of a drag lands between
	/// two windows, so the slider's mouse-up and mute call this once to persist it.</summary>
	public void FlushVolume()
	{
		if (_lockedOut || Player == null)
		{
			return;
		}
		WriteSetting("ncm_volume.txt", Player.Volume.ToString(CultureInfo.InvariantCulture));
		_volumeSavedAt = DateTime.UtcNow.AddMilliseconds(500);
	}

	public void SetQuality(string quality)
	{
		if (_lockedOut)
		{
			if (Qualities.Contains(quality))
			{
				// persist the player's own pick even while the helper owns playback
				WriteSetting("ncm_quality_pick.txt", quality);
				SendCommand("quality " + quality);
			}
			return;
		}
		if (Qualities.Contains(quality))
		{
			ResetMix();
			lock (_lock)
			{
				_quality = quality;
			}
			WriteSetting("ncm_quality_pick.txt", quality);
			WriteSetting("ncm_quality.txt", quality);
		}
	}
	public void SetOrder(string order)
	{
		if (!Orders.Contains(order))
		{
			return;
		}
		if (_lockedOut)
		{
			SendCommand("order " + order);
			return;
		}
		ResetMix();
		lock (_lock)
		{
			_order = order;
			_shufflePlan = null;
			_shuffleHistory.Clear();
			if (_index >= 0)
			{
				RecordPosition(_index);
			}
		}
		WriteSetting("ncm_order.txt", order);
	}

	/// <summary>Opt-in, read-only follow of an external player. The plugin stops its own
	/// playback and publishes only the SMTC rows; the mod treats source=smtc as display-only.</summary>
	public bool SmtcFollowEnabled
	{
		get
		{
			lock (_lock)
			{
				return _smtcFollow;
			}
		}
	}

	/// <summary>Returns false when the official helper holds the lock: it owns the state file
	/// and has its own SMTC mode, so the plugin must not fight it for the same rows.</summary>
	public bool SetSmtcFollow(bool enabled)
	{
		// only enabling is refused: turning the mode off must always work, or a helper that
		// starts later would leave the plugin stuck publishing nothing
		if (enabled && _lockedOut)
		{
			lock (_lock)
			{
				_notice = "在线助手已在运行，SMTC 由助手接管";
			}
			return false;
		}
		if (enabled == SmtcFollowEnabled)
		{
			return true;
		}
		if (enabled)
		{
			StopPlayback();
			lock (_lock)
			{
				_smtcFollow = true;
				_notice = "跟随外部播放器（只读）";
				ResetSmtcOnlineLocked();
			}
			WriteSetting("ncm_plugin_smtc.txt", "1");
			// the mod would otherwise keep drawing the plugin's last spectrum/browse rows
			foreach (string name in new[] { "ncm_spectrum.txt", "ncm_browser.txt" })
			{
				try
				{
					File.Delete(Path.Combine(EffectiveModRoot, name));
				}
				catch
				{
				}
			}
			// the card would otherwise keep the last song's texture behind empty SMTC rows
			try
			{
				foreach (string path in Directory.GetFiles(EffectiveModRoot, "ncm_cover_*.dat"))
				{
					File.Delete(path);
				}
				File.Delete(ModPath("ncm_mini_cover.dat"));
				File.Delete(ModPath("ncm_island_current.dat"));
				File.Delete(ModPath("ncm_island_next.dat"));
			}
			catch
			{
			}
			// both publishers skip while the signature still matches; without this the files
			// are never recreated after leaving follow and F7's browse page stays empty.
			// The cover files were deleted above too, and UpdateCovers trusts the texture /
			// preview / mini keys: an unchanged key means it never writes those files again.
			lock (_lock)
			{
				_browserSignature = "";
				_spectrumKey = "";
				_coverPreviewKey = "";
				_coverTextureKey = "";
				_miniKey = "";
				_coverLoading = false;
				_islandCoverKey = "";
				_islandCoverId = "";
				_islandNextKey = "";
				_islandNextId = "";
			}
			_nextSmtcTry = DateTime.MinValue;
		}
		else
		{
			lock (_lock)
			{
				_smtcFollow = false;
				_notice = "";
				ResetSmtcOnlineLocked();
			}
			WriteSetting("ncm_plugin_smtc.txt", "0");
			_smtcSnapshot = null;
			// the ini is a per-follow-session setting: dropping the reader makes the next enable
			// build a new session that parses smtc-lyrics.ini again instead of reusing the cache
			if (_smtc != null)
			{
				_smtc.Dispose();
				_smtc = null;
			}
		}
		return true;
	}

	/// <summary>Clears the SMTC online-lyric cache/state and invalidates any in-flight lookup.
	/// Caller holds _lock.</summary>
	void ResetSmtcOnlineLocked()
	{
		_smtcOnlineKey = "";
		_smtcOnlineState = "";
		_smtcOnlineRows = null;
		_smtcOnlineProvider = "";
		_smtcOnlineSerial++;
	}

	/// <summary>One SMTC poll tick: decides whether the current song needs the opt-in online
	/// lyric lookup, starts it off the loop once per song key, and overlays cached rows onto the
	/// fresh snapshot. Missing player lyrics are the normal case; player-provided lyrics and a
	/// disabled switch never send anything.</summary>
	SmtcSnapshot StepSmtcOnline(SmtcSnapshot snapshot)
	{
		if (snapshot == null || !snapshot.HasSession)
		{
			lock (_lock)
			{
				ResetSmtcOnlineLocked();
			}
			return snapshot;
		}
		string key = SmtcOnlineKey(snapshot);
		bool enabled = UiState.OnlineLyricMatch;
		bool start = false;
		int serial = 0;
		string title = "", artist = "", album = "";
		int duration = 0;
		List<LyricLine> rows = null;
		string provider = "";
		lock (_lock)
		{
			if (!enabled || snapshot.HasPlayerLyric)
			{
				_smtcOnlineKey = "";
				_smtcOnlineRows = null;
				_smtcOnlineProvider = "";
				_smtcOnlineState = snapshot.HasPlayerLyric ? "player" : "off";
				_smtcOnlineSerial++;
			}
			else if (!string.Equals(key, _smtcOnlineKey, StringComparison.Ordinal))
			{
				_smtcOnlineKey = key;
				_smtcOnlineRows = null;
				_smtcOnlineProvider = "";
				_smtcOnlineState = "querying";
				serial = ++_smtcOnlineSerial;
				title = snapshot.Title;
				artist = snapshot.Artist;
				album = snapshot.Album;
				duration = (int)Math.Round(Math.Max(0.0, snapshot.Duration));
				start = true;
			}
			else
			{
				rows = _smtcOnlineRows;
				provider = _smtcOnlineProvider;
			}
		}
		if (start)
		{
			ThreadPool.QueueUserWorkItem(delegate
			{
				Func<bool> current = delegate
				{
					lock (_lock)
					{
						return _smtcFollow && UiState.OnlineLyricMatch
							&& _smtcOnlineSerial == serial
							&& string.Equals(_smtcOnlineKey, key, StringComparison.Ordinal);
					}
				};
				List<LyricLine> found = OnlineLyricFallback.ResolveGated(title, artist, album, duration,
					SmtcLyricTransport ?? OnlineLyricFallback.HttpGet, current);
				string foundProvider = found != null && found.Count > 0 ? (OnlineLyricFallback.LastProvider ?? "") : "";
				lock (_lock)
				{
					if (_smtcOnlineSerial == serial
						&& string.Equals(_smtcOnlineKey, key, StringComparison.Ordinal))
					{
						_smtcOnlineRows = found ?? new List<LyricLine>();
						_smtcOnlineProvider = foundProvider;
						_smtcOnlineState = _smtcOnlineRows.Count > 0 ? "hit" : "miss";
					}
				}
			});
		}
		if (rows != null && rows.Count > 0)
		{
			ApplySmtcOnlineLyrics(snapshot, rows);
			snapshot.OnlineLyricRows = rows;
			snapshot.OnlineLyricSource = provider;
		}
		else
		{
			// A snapshot reused from SmtcFollow's timeout cache must not keep old online rows
			// when the next poll no longer applies them (player lyrics / switch off / miss).
			snapshot.OnlineLyricRows = null;
			snapshot.OnlineLyricSource = "";
		}
		return snapshot;
	}

	/// <summary>Song identity for the SMTC online lyric lookup: the metadata the lookup sends.</summary>
	internal static string SmtcOnlineKey(SmtcSnapshot snapshot)
	{
		return Util.Clean(snapshot.Title) + "\n" + Util.Clean(snapshot.Artist) + "\n"
			+ Util.Clean(snapshot.Album) + "\n"
			+ ((int)Math.Round(Math.Max(0.0, snapshot.Duration))).ToString(CultureInfo.InvariantCulture);
	}

	/// <summary>Overlays timed lyric rows on an SMTC snapshot at its current position: the
	/// current line, its translation, the previous/next cues and their start times, matching
	/// the row shape the mod's SMTC reader consumes.</summary>
	internal static void ApplySmtcOnlineLyrics(SmtcSnapshot snapshot, List<LyricLine> rows)
	{
		if (snapshot == null || rows == null || rows.Count == 0)
		{
			return;
		}
		double position = snapshot.Position;
		int index = -1;
		for (int i = 0; i < rows.Count; i++)
		{
			if (rows[i] == null)
			{
				continue;
			}
			if (rows[i].At <= position + 0.0005)
			{
				index = i;
			}
			else
			{
				break;
			}
		}
		snapshot.LyricIndex = index;
		snapshot.Lyric = index >= 0 ? (rows[index].Text ?? "") : "";
		snapshot.LyricTranslation = index >= 0 ? (rows[index].Translation ?? "") : "";
		snapshot.LyricAt = index >= 0 ? rows[index].At : -1;
		snapshot.LyricUntil = -1;
		snapshot.HasPrevious = false;
		snapshot.PreviousLyric = "";
		snapshot.PreviousTranslation = "";
		snapshot.PreviousAt = 0.0;
		if (index > 0 && rows[index - 1] != null)
		{
			snapshot.HasPrevious = true;
			snapshot.PreviousLyric = rows[index - 1].Text ?? "";
			snapshot.PreviousTranslation = rows[index - 1].Translation ?? "";
			snapshot.PreviousAt = rows[index - 1].At;
		}
		snapshot.HasNext = false;
		snapshot.NextLyric = "";
		snapshot.NextTranslation = "";
		snapshot.NextAt = 0.0;
		int next = index + 1;
		if (next < rows.Count && rows[next] != null)
		{
			snapshot.HasNext = true;
			snapshot.NextLyric = rows[next].Text ?? "";
			snapshot.NextTranslation = rows[next].Translation ?? "";
			snapshot.NextAt = rows[next].At;
		}
		if (index >= 0)
		{
			snapshot.LyricUntil = snapshot.HasNext
				? snapshot.NextAt
				: (snapshot.Duration > snapshot.LyricAt ? snapshot.Duration : snapshot.LyricAt + 1.0);
		}
	}

	/// <summary>Plain-language status key for the SMTC card: what supplies the lyric right now
	/// and, when the opt-in lookup runs, where it stands.</summary>
	internal static string SmtcLyricStatusKey(bool hasSession, bool playerLyric, bool enabled, string state)
	{
		if (!hasSession)
		{
			return "";
		}
		if (playerLyric)
		{
			return "歌词：播放器提供";
		}
		if (!enabled)
		{
			return "联网补词：已关闭";
		}
		if (state == "querying")
		{
			return "联网补词：查询中…";
		}
		if (state == "hit")
		{
			return "联网补词：已匹配";
		}
		if (state == "miss")
		{
			return "联网补词：未找到歌词";
		}
		return "";
	}

	/// <summary>The overlay's transport commands reach the external player only while
	/// following: with the switch off the plugin owns playback, and with the helper holding
	/// the lock it owns SMTC. False means "nothing happened", so the overlay ignores it.</summary>
	public bool SmtcToggle()
	{
		return SmtcCommand(session => session.Toggle());
	}

	public bool SmtcPrevious()
	{
		return SmtcCommand(session => session.Previous());
	}

	public bool SmtcNext()
	{
		return SmtcCommand(session => session.Next());
	}

	public bool SmtcSeek(double seconds)
	{
		return SmtcCommand(session => session.Seek(seconds));
	}

	bool SmtcCommand(Func<SmtcSession, bool> command)
	{
		SmtcSession session;
		lock (_lock)
		{
			if (!_smtcFollow || _lockedOut)
			{
				return false;
			}
			session = _smtc;
		}
		return session != null && command(session);
	}

	public void SetAutomix(bool enabled)
	{
		if (_lockedOut)
		{
			SendCommand("automix " + (enabled ? "1" : "0"));
			return;
		}
		lock (_lock)
		{
			_automix = enabled;
		}
		if (!enabled)
		{
			// Gating new prefetches is not enough: a transition prepared before the untick would
			// still crossfade at EOF. Drop it now, outside _lock because CancelNext can join the
			// prefetch reader.
			ResetMix();
		}
		WriteSetting("ncm_automix.txt", enabled ? "1" : "0");
	}

	/// <summary>1.5.4's "退出游戏时停止播放" setting. Default ON; the plugin's own pick file
	/// holds the listener's choice so a game reset or helper handoff cannot erase it.</summary>
	public bool StopOnGameExit
	{
		get
		{
			lock (_lock)
			{
				return _stopOnGameExit;
			}
		}
	}

	public void SetStopOnGameExit(bool enabled)
	{
		lock (_lock)
		{
			_stopOnGameExit = enabled;
		}
		WriteSetting("ncm_stop_on_game_exit_pick.txt", enabled ? "1" : "0");
		if (_lockedOut)
		{
			// the helper owns the shared state while locked out: drive its switch by command
			SendCommand("stop_on_game_exit " + (enabled ? "1" : "0"));
		}
		else
		{
			WriteSetting("stop_on_game_exit.txt", enabled ? "1" : "0");
		}
		Diagnostic("stop-on-game-exit", enabled ? "1" : "0");
	}

	/// <summary>The decoder the player spawns: chosen once on the settings page, kept in
	/// ncm_ffmpeg.txt beside the manager's other settings.</summary>
	public void SetFfmpeg(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}
		FfmpegPath = path;
		if (Player != null)
		{
			Player.Executable = path;
		}
		WriteSetting("ncm_ffmpeg.txt", path);
	}

	/// <summary>Plugin-owned online-lyric opt-in, restored from ncm_online_lyric_pick.txt on
	/// start. NeteaseClient reads the mirrored UiState.OnlineLyricMatch flag.</summary>
	public bool OnlineLyricMatch
	{
		get
		{
			lock (_lock)
			{
				return _onlineLyricMatch;
			}
		}
	}

	/// <summary>The only writer of the online-lyric pick file: an explicit toggle from the
	/// settings sheet. Loading, Snapshot and programmatic sync never save a choice, so an
	/// external edit or a reflected flag change cannot become a persisted user pick.</summary>
	public void SetOnlineLyricMatch(bool enabled)
	{
		// Turning the opt-in off mid-flight must cut an in-progress QQ/LRCLIB chain short.
		Interlocked.Increment(ref _lyricRequestSerial);
		lock (_lock)
		{
			_onlineLyricMatch = enabled;
		}
		UiState.OnlineLyricMatch = enabled;
		WriteSetting("ncm_online_lyric_pick.txt", enabled ? "1" : "0");
	}

	public void SetLyrics(bool enabled)
	{
		Interlocked.Increment(ref _lyricRequestSerial);
		if (_lockedOut)
		{
			WriteSetting("ncm_lyrics_pick.txt", enabled ? "1" : "0");
			SendCommand("lyrics " + (enabled ? "1" : "0"));
			return;
		}
		lock (_lock)
		{
			_lyricsEnabled = enabled;
			_lyricsRows.Clear();
			_lyricSource = "";
			_lyricsSong = "";
		}
		WriteSetting("ncm_lyrics_pick.txt", enabled ? "1" : "0");
		WriteSetting("ncm_lyrics_enabled.txt", enabled ? "1" : "0");
		if (enabled && _index >= 0 && _index < _queueTracks.Count && (_state == "playing" || _state == "paused"))
		{
			Track lyricTrack = _queueTracks[_index];
			Post(delegate
			{
				LoadLyrics(lyricTrack);
			});
		}
	}
	/// <summary>Automatic advance after a broken stream: it belongs to the epoch that failed, so
	/// a Stop or newer play while the worker was busy cancels it instead of reviving playback.</summary>
	private void QueueAutoNext(int epoch)
	{
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		Interlocked.Increment(ref _lyricRequestSerial);
		StopAudition(restorePause: false);
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				if (!PlayEpochCurrent(CurrentPlayEpoch()))
				{
					return;
				}
				int next = NextPosition(manual: true, epoch: epoch);
				if (next < 0)
				{
					return;
				}
				StartPlayAt(next, 0.0);
			});
		});
	}

	private void Recover()
	{
		int epoch = CurrentPlayEpoch();
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		int index;
		double endedPosition;
		int resumeAttempts;
		bool heard;
		bool giveUp;
		lock (_lock)
		{
			if (!PlayEpochCurrent(epoch))
			{
				return;
			}
			index = _index;
			endedPosition = Player.EndedPosition;
			resumeAttempts = _resumeAttempts;
			heard = endedPosition - Player.Offset > 0.5;
			string error = Player.LastError;
			if (!string.IsNullOrEmpty(error))
			{
				_playbackError = error;
				Diagnostic("audio-failed", "error=" + error);
			}
			if (endedPosition <= 0.0 && _playbackQuality == null && _quality != "standard")
			{
				// a source that never made a sound may simply be unavailable at the saved
				// quality; retry once at standard before spending a resume attempt
				_playbackQuality = "standard";
			}
			if (index < 0 || index >= _queueTracks.Count)
			{
				_state = "idle";
				_notice = "";
				return;
			}
			giveUp = resumeAttempts >= RetriesBeforeGivingUp(heard);
			if (giveUp)
			{
				_state = "idle";
				_playbackFault = _audioFallback ? "output" : "audio";
				_notice = heard
					? (string.IsNullOrEmpty(_playbackError) ? "续播失败，点播放从原处重试" : "续播失败：" + _playbackError)
					: (string.IsNullOrEmpty(_playbackError) ? "" : "播放启动失败：" + _playbackError);
				if (heard)
				{
					// keep the break point: pressing play picks the track up where it stopped
					_resumePosition = endedPosition;
				}
				_recovery = "failed:" + resumeAttempts + ":" + Moment(endedPosition);
				Diagnostic("playback-fault", "attempts=" + resumeAttempts + ",position=" + Moment(endedPosition)
					+ ",error=" + _playbackError);
			}
			else
			{
				_resumeAttempts = resumeAttempts + 1;
				_state = "buffering";
				int total = RetriesBeforeGivingUp(heard);
				_notice = (endedPosition <= 0.0 && _playbackQuality == "standard")
					? Words.F(I18n.CurrentLang, "正在用标准音质重试播放（{0}/{1}）…", resumeAttempts + 1, total)
					: Words.F(I18n.CurrentLang, "正在从断开位置续播（{0}/{1}）…", resumeAttempts + 1, total);
				_recovery = "retry:" + (resumeAttempts + 1) + ":" + Moment(endedPosition);
				Diagnostic("playback-retry", "attempts=" + (resumeAttempts + 1) + ",position=" + Moment(endedPosition));
			}
		}
		if (giveUp)
		{
			if (!heard)
			{
				if (!PlayEpochCurrent(epoch))
				{
					return;
				}
				// a socket that never delivered a note is a dead source, not a dropped one
				AnnounceUnplayable(index, epoch);
			}
			return;
		}
		double duration = TrackDuration();
		double ended = endedPosition;
		if (ended <= 0.0 && Player != null && Player.Status != null)
		{
			ended = Player.Status.Pos;
		}
		if (duration > 0.0 && ended >= duration - Math.Max(1.5, Math.Min(5.0, duration * 0.025)))
		{
			// the stream ended just before its declared duration: advance instead of
			// replaying the last half-second over and over
			QueueAutoNext(epoch);
			return;
		}
		Thread.Sleep(450 * (resumeAttempts + 1));
		if (!PlayEpochCurrent(epoch))
		{
			return;
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			StartPlayAt(index, Math.Max(0.0, endedPosition), keepResumeAttempts: true);
		});
	}

	public void SearchPlay(int index)
	{
		if (_lockedOut)
		{
			bool kugou;
			lock (_lock)
			{
				kugou = index >= 0 && index < _searchResults.Count && IsKugouTrack(_searchResults[index]);
			}
			if (kugou)
			{
				Notice(I18n.Text("酷狗曲目需要插件接管播放，请先退出网易云在线助手"));
				return;
			}
			DelegateSearchPlay(index);
			return;
		}
		int epoch;
		lock (_lock)
		{
			if (index < 0 || index >= _searchResults.Count)
			{
				return;
			}
			Interlocked.Increment(ref _lyricRequestSerial);
			epoch = BeginPlayIntent();
			_queueTracks.Clear();
			_queueTracks.AddRange(_searchResults);
			_queueRevision++;
			_priorityNext = null;
			ResetShuffleLocked();
			_currentList = "搜索结果";
			_currentListId = "search-" + _searchSerial.ToString(CultureInfo.InvariantCulture);
			_trackFirst = 1;
			_index = -1;
		}
		WithScheduledPlayEpoch(epoch, delegate
		{
			Post(delegate
			{
				StartPlayAt(index, 0.0);
			});
		});
	}

	public void SetTrackFirst(int first)
	{
		lock (_lock)
		{
			_trackFirst = Math.Max(1, Math.Min(first, Math.Max(1, _queueTracks.Count - 4)));
		}
	}

	public void SendSms(string entered)
	{
		if (_lockedOut)
		{
			return;
		}
		Match match = Regex.Match((entered ?? "").Trim(), "^(?:\\+(\\d{1,3})\\s*)?(\\d{5,20})$");
		if (!match.Success)
		{
			lock (_lock)
			{
				_smsStage = "";
				_smsNotice = "请输入手机号，例如 13800000000 或 +86 13800000000";
				return;
			}
		}
		string country = (match.Groups[1].Success ? match.Groups[1].Value : "86");
		string phone = match.Groups[2].Value;
		Session candidate = new Session(Path.Combine(Root, "ncm_session.json"));
		candidate.ReplaceCookies(new Dictionary<string, string>());
		PasswordCredentials sms = new PasswordCredentials
		{
			Country = country,
			Phone = phone,
			Session = candidate
		};
		long generation;
		lock (_lock)
		{
			generation = ++_authGeneration;
			_sms = sms;
			_smsStage = "sending";
			_smsNotice = "正在发送验证码…";
		}
		Post(delegate
		{
			try
			{
				if (SmsSendSource != null)
				{
					SmsSendSource(country, phone);
				}
				else
				{
					Api.SendSms(candidate, country, phone);
				}
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_smsStage = "code";
					_smsNotice = "验证码已发送，请输入手机收到的验证码";
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_smsStage = "";
					_smsNotice = ex.Message;
				}
			}
		});
	}

	public void SubmitSms(string code)
	{
		if (_lockedOut)
		{
			return;
		}
		PasswordCredentials sms;
		long generation;
		lock (_lock)
		{
			sms = _sms;
			generation = _authGeneration;
			if (sms == null || _smsStage != "code")
			{
				_smsNotice = "请先发送短信验证码";
				return;
			}
			if (string.IsNullOrWhiteSpace(code) || !Regex.IsMatch(code.Trim(), "^\\d{4,8}$"))
			{
				_smsNotice = "请输入正确的短信验证码";
				return;
			}
			_smsStage = "checking";
			_smsNotice = "正在登录…";
		}
		string value = code.Trim();
		Post(delegate
		{
			lock (_lock)
			{
				if (generation != _authGeneration)
				{
					return;
				}
			}
			try
			{
				AccountInfo accountInfo;
				List<Playlist> lists = null;
				if (SmsValidateSource != null)
				{
					accountInfo = SmsValidateSource(sms.Phone) as AccountInfo;
				}
				else
				{
					NeteaseClient neteaseClient = new NeteaseClient(sms.Session);
					neteaseClient.ValidateSms(sms.Session, sms.Country, sms.Phone, value);
					accountInfo = neteaseClient.Account();
					if (!string.IsNullOrEmpty(accountInfo.Uid))
					{
						try
						{
							lists = neteaseClient.Playlists(accountInfo.Uid);
						}
						catch
						{
						}
					}
				}
				if (accountInfo == null || string.IsNullOrEmpty(accountInfo.Uid))
				{
					throw new ApiException("无法读取账号信息");
				}
				lock (_lock)
				{
					// The check before validation is not enough: a resend to another phone bumps
					// the generation while validation is in flight. Nothing after this point may
					// publish the old session, switch accounts or set _qrResult="success".
					if (generation != _authGeneration)
					{
						return;
					}
				}
				if (!AcceptSession(generation, sms.Session, accountInfo, lists))
				{
					return;
				}
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_sms = null;
					_smsStage = "";
					_smsNotice = "短信登录成功";
				}
			}
			catch (Exception ex)
			{
				lock (_lock)
				{
					if (generation != _authGeneration)
					{
						return;
					}
					_smsStage = "code";
					_smsNotice = ex.Message;
				}
			}
		});
	}

	// SMTC artwork keys are written by the loop thread only; no other publisher owns them
	// while follow is on. They are cleared on leaving follow so normal covers rebuild.
	private byte[] _smtcCoverBytes;
	private string _smtcCoverKey = "";
	private string _smtcCoverTextureKey = "";
	private string _smtcCoverMiniKey = "";

	private void PublishSmtcCover(SmtcSnapshot snapshot)
	{
		byte[] image = snapshot.CoverBytes;
		if (image == null || image.Length == 0)
		{
			snapshot.HasCover = false;
			snapshot.CoverKey = "";
			snapshot.CoverTextureKey = "";
			snapshot.MiniKey = "";
			_smtcCoverBytes = null;
			_smtcCoverKey = "";
			return;
		}
		if (ReferenceEquals(_smtcCoverBytes, image) && !string.IsNullOrEmpty(_smtcCoverKey))
		{
			snapshot.HasCover = true;
			snapshot.CoverKey = _smtcCoverKey;
			snapshot.CoverTextureKey = _smtcCoverTextureKey;
			snapshot.MiniKey = _smtcCoverMiniKey;
			return;
		}
		CoverArt art = CoverService.LoadBytes(image, 160, thumbnail: false);
		string textureKey = TextureKey(art.Texture);
		if (string.IsNullOrEmpty(textureKey))
		{
			_smtcCoverBytes = null;
			_smtcCoverKey = "";
			snapshot.HasCover = false;
			return;
		}
		try
		{
			Util.AtomicWrite(ModPath("ncm_cover_texture.dat"), art.Texture);
			if (!string.IsNullOrEmpty(art.Preview))
			{
				Util.AtomicWrite(ModPath("ncm_cover_preview.dat"),
					"key=" + textureKey + "\ncover=" + art.Preview + "\ncover_tiles=" + art.Tiles + "\n");
			}
			string miniKey = TextureKey(art.Mini);
			if (!string.IsNullOrEmpty(miniKey))
			{
				Util.AtomicWrite(ModPath("ncm_mini_cover.dat"), art.Mini);
			}
		}
		catch
		{
			_smtcCoverBytes = null;
			_smtcCoverKey = "";
			snapshot.HasCover = false;
			return;
		}
		_smtcCoverBytes = image;
		_smtcCoverKey = textureKey;
		_smtcCoverTextureKey = textureKey;
		_smtcCoverMiniKey = TextureKey(art.Mini);
		snapshot.HasCover = true;
		snapshot.CoverKey = textureKey;
		snapshot.CoverTextureKey = textureKey;
		snapshot.MiniKey = _smtcCoverMiniKey;
	}

	static void SetStateRow(List<string> rows, string key, string value)
	{
		string prefix = key + "=";
		for (int i = 0; i < rows.Count; i++)
		{
			if (rows[i].StartsWith(prefix, StringComparison.Ordinal))
			{
				rows[i] = prefix + value;
				return;
			}
		}
		rows.Add(prefix + value);
	}

	ManiaSession ActiveManiaSession()
	{
		return _mania != null && (_mania.Session.Phase == "playing" || _mania.Session.Phase == "ready")
			? _mania.Session : null;
	}

	/// <summary>The chart's now-playing identity is what both published files must agree on: the
	/// mod reads ncm_state.txt for the card and ncm_browser.txt while F7 is open.</summary>
	void OverrideManiaNowPlayingRows(List<string> rows, ManiaSession session)
	{
		SetStateRow(rows, "title", Util.Clean(session.Title));
		SetStateRow(rows, "artist", Util.Clean(session.Artist));
		SetStateRow(rows, "playlist", "Mania 谱面");
		SetStateRow(rows, "duration", (session.End / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
		// These are transient now-playing rows for the chart's lifetime only. Never stamp the
		// chart keys into _coverTextureKey/_miniKey: those describe the queue's cover files, and
		// RestoreQueueCovers must be able to rewrite them when the run ends.
		if (!string.IsNullOrEmpty(session.CoverKey))
		{
			SetStateRow(rows, "cover_key", session.CoverKey);
			SetStateRow(rows, "cover_texture_key", session.CoverKey);
		}
		if (!string.IsNullOrEmpty(session.MiniKey))
		{
			SetStateRow(rows, "mini_texture_key", session.MiniKey);
		}
	}

	/// <summary>F7 reads ncm_browser.txt instead of ncm_state.txt, so the chart's title, artist
	/// and cover have to be stamped there as well or the F7 card keeps showing the queue song.
	/// Queue rows are left alone: the mod pages its own queue_hit/track list from that file.</summary>
	private void OverrideManiaBrowserRows(List<string> rows)
	{
		ManiaSession session = ActiveManiaSession();
		if (session == null)
		{
			return;
		}
		OverrideManiaNowPlayingRows(rows, session);
	}

	void OverrideManiaStateRows(List<string> rows)
	{
		ManiaSession session = ActiveManiaSession();
		if (session == null)
		{
			return;
		}
		OverrideManiaNowPlayingRows(rows, session);
		rows.RemoveAll(line =>
			line.StartsWith("lyric=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_pos=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_index=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_at=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_until=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_total=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_prefix=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_marks=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_translation=", StringComparison.Ordinal)
			|| line.StartsWith("previous_lyric=", StringComparison.Ordinal)
			|| line.StartsWith("next_lyric=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_context=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_context_at=", StringComparison.Ordinal)
			|| line.StartsWith("world_cue=", StringComparison.Ordinal)
			|| line.StartsWith("world_timed=", StringComparison.Ordinal)
			|| line.StartsWith("world_expiry=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_cue=", StringComparison.Ordinal)
			|| line.StartsWith("smtc_cue=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_fast=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_next_fast=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_next_until=", StringComparison.Ordinal)
			|| line.StartsWith("lyric_source=", StringComparison.Ordinal)
			|| line.StartsWith("smtc_album=", StringComparison.Ordinal));
	}

	private void Publish()
	{
		if (_lockedOut)
		{
			return;
		}
		if (SmtcFollowEnabled)
		{
			// read-only follow: the external player is the only source, so only its rows go out
			SmtcSnapshot snapshot = _smtcSnapshot ?? new SmtcSnapshot();
			PublishSmtcCover(snapshot);
			try
			{
				List<string> smtcRows = SmtcStateLines.Build(snapshot, Epoch());
				smtcRows.Add("stop_on_game_exit=" + (StopOnGameExit ? "1" : "0"));
				Util.AtomicWrite(ModPath("ncm_state.txt"),
					string.Join("\n", smtcRows) + "\n");
			}
			catch
			{
			}
			return;
		}
		// Directory.Exists for the local roots stays outside _lock: a sleeping drive or an
		// unreachable share would otherwise freeze Snapshot()/LocalCmd on the UI thread.
		RefreshLocalRootExists();
		RefreshLyricOffset();
		UpdateCovers();
		string value = "";
		string value2 = "";
		double num = 0.0;
		double num2 = 0.0;
		int num3 = 65;
		string value3 = "";
		string value4 = "";
		string value5 = "";
		string value6 = "";
		int index = -1;
		string text = "";
		string text2 = "";
		string text3 = "";
		string text4 = "";
		bool coverLoading = false;
		string islandTrackId = "";
		string islandNextId = "";
		string islandCoverKey = "";
		string islandNextKey = "";
		string lyricSource = "";
		string previewRevision = "";
		string state;
		string account;
		string notice;
		string currentList;
		string currentListId;
		int index2;
		int trackFirst;
		int count;
		bool lyricsEnabled;
		bool stopOnGameExit;
		bool automix;
		string quality;
		string order;
		string matrix;
		List<Playlist> list;
		List<Playlist> list2;
		List<Track> list3;
		List<Track> list4;
		List<RadioChannel> list5;
		List<Track> list6;
		List<LyricLine> list7;
		int searchSerial;
		string searchKeyword;
		string searchState;
		string searchMore;
		int searchOffset;
		string radioState;
		string radioKeyword;
		string radioMore;
		int radioOffset;
		int radioSerial;
		string podcastState;
		string podcastMore;
		int podcastOffset;
		string recommendState;
		string podcastChannel;
		string podcastFilter;
		int podcastFilterSerial;
		string recommendMore;
		bool accountLoading;
		string blocked;
		double offset;
		string recovery;
		int? lyricWindow;
		Dictionary<string, string> dictionary;
		Dictionary<string, string> dictionary2;
		Dictionary<string, string> dictionary3;
		Dictionary<string, string> dictionary4;
		HashSet<string> hashSet;
		bool flag;
		string localMode;
		string localQuery;
		// the helper's own vocabulary, not the list id (see the assignment below)
		string source;
		// queue/query/recent rows are built from these copies: the worker mutates the live lists,
		// and enumerating one mid-edit throws inside the frame, silently dropping it
		string queueQuery;
		int queueFirst;
		List<RecentEntry> recentRows;
		List<string> missingIds;
		string uiRev;
		List<string> localStateRows;
		List<string> localRowLines;
		List<string> localFavoriteLines;
		int queueMatchCount;
		lock (_lock)
		{
			// 1.5.6 only consumes new browser rows when status.ui_rev equals the file's ui_rev.
			// Compute the browser body and bump ui_rev under the same lock that snapshots the
			// state rows, after UpdateCovers may have flipped cover_loading: an async browse
			// writeback cannot land between the sync and the snapshot, so the state never
			// carries new rows/offset under the old revision. _localGate is held across the whole
			// snapshot too: the local rows are written from the UI thread and the scan worker
			// (which only takes _localGate), so the browser body, the local rows and ui_rev must
			// all describe the same local state.
			lock (_localGate)
			{
				SyncBrowserRevision();
				state = _state;
				account = _account;
				notice = _notice;
				currentList = _currentList;
				currentListId = _currentListId;
				// 1.5.3 compares source to the helper's own vocabulary before it confirms a play and
				// opens the Now page; publishing the list id here made that confirm never fire.
				source = string.Equals(currentListId, "local", StringComparison.Ordinal) ? "local" : "online";
				index2 = _index;
				trackFirst = _trackFirst;
				count = _queueTracks.Count;
				lyricsEnabled = _lyricsEnabled;
				stopOnGameExit = _stopOnGameExit;
				automix = _automix;
				quality = _quality;
				order = _order;
				_ = _key;
				matrix = _matrix;
				list = new List<Playlist>(_lists);
				list2 = new List<Playlist>(_recommended);
				list3 = new List<Track>(_queueTracks);
				list4 = new List<Track>(_searchResults);
				list5 = new List<RadioChannel>(_radios);
				list6 = new List<Track>(_podcastTracks);
				list7 = new List<LyricLine>(_lyricsRows);
				previewRevision = _lyricPreviewRevision;
				searchSerial = _searchSerial;
				searchKeyword = _searchKeyword;
				searchState = _searchState;
				searchMore = _searchMore;
				searchOffset = _searchOffset;
				radioState = _radioState;
				radioKeyword = _radioKeyword;
				radioMore = _radioMore;
				radioOffset = _radioOffset;
				radioSerial = _radioSerial;
				podcastState = _podcastState;
				podcastMore = _podcastMore;
				podcastOffset = _podcastOffset;
				recommendState = _recommendState;
				text2 = _coverPreviewKey;
				text3 = _coverTextureKey;
				text4 = _miniKey;
				coverLoading = _coverLoading;
				islandTrackId = IslandTrackIdLocked();
				islandNextId = _islandNextId;
				islandCoverKey = string.Equals(_islandCoverId, islandTrackId, StringComparison.Ordinal)
					? _islandCoverKey : "";
				islandNextKey = _islandNextKey;
				lyricSource = _lyricSource;
				podcastChannel = _podcastChannel;
				podcastFilter = _podcastFilter;
				podcastFilterSerial = _podcastFilterSerial;
				recommendMore = _recommendMore;
				accountLoading = _accountLoading;
				blocked = _blocked;
				offset = ActiveLyricOffsetLocked();
				recovery = _recovery;
				lyricWindow = _lyricWindow;
				dictionary = new Dictionary<string, string>(_recommendTiles, StringComparer.Ordinal);
				dictionary2 = new Dictionary<string, string>(_recommendKeys, StringComparer.Ordinal);
				dictionary3 = new Dictionary<string, string>(_listTiles, StringComparer.Ordinal);
				dictionary4 = new Dictionary<string, string>(_listKeys, StringComparer.Ordinal);
				hashSet = new HashSet<string>(_visibleLists, StringComparer.Ordinal);
				queueQuery = _queueQuery;
				queueFirst = _queueMatchFirst;
				recentRows = new List<RecentEntry>(_recent);
				missingIds = new List<string>(_recentMissing);
				if (index2 >= 0 && index2 < list3.Count)
				{
					value = list3[index2].Title;
					value2 = list3[index2].Artist;
					num2 = list3[index2].Duration;
				}
				if (Player != null)
				{
					PlaybackStatus playerStatus = Player.StatusSnapshot();
					num3 = Player.Volume;
					num = playerStatus.Pos;
					if (num2 <= 0.0)
					{
						num2 = playerStatus.Dur;
					}
					flag = Player.Active && !Player.AwaitingPlay && !_seeking && TrackDuration() > 0.0;
				}
				else
				{
					flag = false;
				}
				if (lyricsEnabled)
				{
					switch (state)
					{
					case "playing":
					case "paused":
					case "buffering":
					{
						double num4 = num + offset / 1000.0;
						int num5 = -1;
						for (int i = 0; i < list7.Count && list7[i].At <= num4; i++)
						{
							num5 = i;
						}
						index = num5;
						if (num5 < 0)
						{
							break;
						}
						LyricLine lyricLine = list7[num5];
						value3 = lyricLine.Text;
						value6 = lyricLine.Translation;
						value4 = ((num5 > 0) ? list7[num5 - 1].Text : "");
						for (int j = num5 + 1; j < list7.Count; j++)
						{
							if (!string.IsNullOrEmpty(list7[j].Text))
							{
								value5 = list7[j].Text;
								break;
							}
						}
						text = Marks(lyricLine, num4);
						break;
					}
					}
				}
				// The local rows and the queue-filter rows must be fixed before ui_rev is read:
				// a command landing between SyncBrowserRevision and these snapshots would otherwise
				// pair its new rows with the old revision in ncm_state.txt.
				localMode = _localMode;
				localQuery = _localQuery;
				localStateRows = new List<string>
				{
					"source=" + source,
					"local_notice=" + Util.Clean(_localNotice),
					"local_busy=" + (_localBusy ? 1 : 0),
					"local_ready=" + (_localReady ? 1 : 0),
					"local_folder=" + Util.Clean(_localFolder),
					"local_root=" + Util.Clean(_localFolders.FirstOrDefault() ?? LocalDefaultFolder),
					"local_serial=" + _localFirst.ToString(CultureInfo.InvariantCulture),
					"local_first=" + _localFirst.ToString(CultureInfo.InvariantCulture),
					"local_total=" + _localTracks.Count.ToString(CultureInfo.InvariantCulture),
					"local_query=" + Util.Clean(_localQuery),
					"local_mode=" + Util.Clean(_localMode),
					"local_group=" + Util.Clean(_localGroup),
					"local_indexing=" + (_localIndexing ? 1 : 0),
					"local_playing=" + (_localPlaying ? 1 : 0)
				};
				List<LocalTrack> visibleLocal = localMode == "favorites" ? FavoriteBrowseRows(localQuery) : LocalVisible();
				// The mod's reader stops at ten local_row rows and re-parses this file five times a
				// second, so only the first page goes out: the whole library (up to 5000 rows) bought
				// nothing but a 0.1-0.4 MB write on every tick. A mod without ui_rev still finds its
				// first ten rows here; ncm_browser.txt keeps paging the F7 view.
				localRowLines = new List<string>();
				foreach (LocalTrack local in visibleLocal.Take(LocalUiPageSize))
				{
					localRowLines.Add("local_row=" + local.Id + "\t" + Util.Clean(local.Title) + "\t" + Util.Clean(local.Artist) + "\t" + Util.Clean(local.Album));
				}
				localFavoriteLines = new List<string>();
				AppendLocalFavoriteRows(localFavoriteLines, visibleLocal.Take(LocalUiPageSize));
				queueMatchCount = queueQuery.Length == 0 ? 0 : list3.Count(t => QueueMatch(t, queueQuery));
				_queueMatchCount = queueMatchCount;
				// Read ui_rev last: SyncBrowserRevision above may have bumped it for the browser body
				// built from these same rows, and every row this frame carries is already snapshotted.
				uiRev = UiRev;
			}
		}
		if (!string.IsNullOrEmpty(blocked))
		{
			// the announcement takes the whole lyric block: the timed lines still in memory
			// describe the track that could not be played
			value3 = blocked;
			value4 = "";
			value5 = "";
			value6 = "";
			text = "";
			index = -1;
		}
		List<string> lyricCueRows = new List<string>();
		string lyricFast = "";
		string lyricNextFast = "";
		string lyricNextUntil = "";
		if (lyricsEnabled && string.IsNullOrEmpty(blocked) && index >= 0 && index < list7.Count)
		{
			int[] fastFlags = LyricFastFlags(list7, num2);
			lyricFast = fastFlags[index] == 0 ? "" : fastFlags[index].ToString(CultureInfo.InvariantCulture);
			if (index + 1 < list7.Count)
			{
				lyricNextFast = fastFlags[index + 1] == 0 ? ""
					: fastFlags[index + 1].ToString(CultureInfo.InvariantCulture);
				lyricNextUntil = LyricLineUntil(list7, index + 1, num2).ToString("0.000", CultureInfo.InvariantCulture);
			}
			lyricCueRows = LyricCueRows(list7, index, num2, "lyric_cue");
		}
		List<string> list8 = new List<string>
		{
			"time=" + Epoch().ToString(CultureInfo.InvariantCulture),
			"account=" + Util.Clean(account),
			"notice=" + Util.Clean(notice),
			"account_notice=" + Util.Clean(_cookieNotice),
			// the helper writes this on every frame, outside the search block: 1.2.7's own reader
			// is hidden in the runtime-delivered chunk, so the writer follows the helper
			"account_loading=" + (accountLoading ? 1 : 0),
			"state=" + state,
			"qr=" + matrix,
			"playlist=" + Util.Clean(currentList),
			"title=" + Util.Clean(value),
			"artist=" + Util.Clean(value2),
			"index=" + Math.Max(0, index2 + 1),
			"count=" + count,
			"pos=" + Number(num),
			"duration=" + Number(num2),
			"volume=" + num3,
			"lyric=" + Util.Clean(value3),
			"lyric_pos=" + Number(num + offset / 1000.0),
			"lyric_offset=" + offset.ToString("0", CultureInfo.InvariantCulture),
			"seek_ready=" + (flag ? 1 : 0),
			"seek_serial=" + _seekSerial,
			"audition=" + (_audition ? 1 : 0),
			"lyrics_on=" + (lyricsEnabled ? 1 : 0),
			"stop_on_game_exit=" + (stopOnGameExit ? 1 : 0),
			"quality=" + quality,
			"automix=" + (automix ? 1 : 0),
			"order=" + order,
			"next_lyric=" + Util.Clean(value5),
			"previous_lyric=" + Util.Clean(value4),
			"lyric_index=" + index,
			"lyric_prefix=" + Util.Clean(Prefix(list7, index, num + offset / 1000.0)),
			"lyric_marks=" + text,
			"list_id=" + Util.Clean(currentListId),
			"track_first=" + trackFirst,
			"queue_revision=" + _queueRevision.ToString(CultureInfo.InvariantCulture),
			"lyric_translation=" + Util.Clean(value6),
			// the helper prints its session verdict here on every frame; the mod's diagnostics
			// page shows it, and anything but "verified" reads as "not ready"
			"deployment=" + ((Player.GameWatch.Beat || (_dataHub != null && _dataHub.Handshaked)) ? "verified" : "waiting"),
			"lyric_at=" + ((index >= 0 && index < list7.Count) ? list7[index].At.ToString("0.000", CultureInfo.InvariantCulture) : ""),
			"lyric_until=" + ((index >= 0 && index < list7.Count)
				? ((index + 1 < list7.Count && list7[index + 1].At > list7[index].At)
					? list7[index + 1].At : (num2 > list7[index].At ? num2 : list7[index].At + 1.0))
					.ToString("0.000", CultureInfo.InvariantCulture)
				: ""),
			"lyric_total=" + list7.Count.ToString(CultureInfo.InvariantCulture),
			"lyric_fast=" + lyricFast,
			"lyric_next_fast=" + lyricNextFast,
			"lyric_next_until=" + lyricNextUntil,
			"lyric_source=" + Util.Clean(lyricSource),
			"diagnostic_recovery=" + Util.Clean(recovery),
			"diagnostic_audio=" + Util.Clean(_playbackError),
			"cover_key=" + text2,
			"cover_texture_key=" + text3,
			"mini_texture_key=" + text4,
			"cover_loading=" + (coverLoading ? "1" : "0"),
			"island_track_id=" + Util.Clean(islandTrackId),
			"island_next_id=" + Util.Clean(islandNextId),
			"island_cover_key=" + islandCoverKey,
			"island_next_key=" + islandNextKey
		};
		list8.AddRange(lyricCueRows);
		list8.AddRange(localStateRows);
		list8.Add("resume_title=" + Util.Clean(_resumeTitle));
		list8.Add("resume_pos=" + Math.Max(0.0, _resumePos).ToString("0.000", CultureInfo.InvariantCulture));
		list8.Add("playback_fault=" + Util.Clean(_playbackFault));
		list8.Add("ui_protocol=2");
		list8.Add("ui_open=" + (_uiOpen ? 1 : 0));
		list8.Add("ui_rev=" + uiRev);
		list8.Add("queue_query=" + Util.Clean(queueQuery));
		list8.Add("queue_match_count=" + queueMatchCount.ToString(CultureInfo.InvariantCulture));
		list8.Add("queue_match_first=" + queueFirst.ToString(CultureInfo.InvariantCulture));
		foreach (Track hit in list3.Where(t => queueQuery.Length > 0 && QueueMatch(t, queueQuery)).Take(15))
		{
			list8.Add("queue_hit=" + hit.Id + "\t" + Util.Clean(hit.Title) + "\t" + Util.Clean(hit.Artist));
		}
		foreach (RecentEntry recent in recentRows)
		{
			list8.Add("recent_track=" + recent.Id + "\t" + Util.Clean(recent.Title) + "\t" + Util.Clean(recent.Artist));
		}
		foreach (string id in missingIds)
		{
			list8.Add("recent_missing=" + Util.Clean(id));
		}
		list8.AddRange(localRowLines);
		list8.AddRange(localFavoriteLines);
		list8.Add("audio_preference=" + (string.IsNullOrEmpty(_audioDeviceKey) ? "default" : Util.Clean(_audioDeviceKey)));
		list8.Add("audio_output=" + Util.Clean(_audioOutput));
		list8.Add("audio_fallback=" + (_audioFallback ? 1 : 0));
		list8.Add("audio_test=" + Util.Clean(_audioTest));
		list8.Add("audio_test_direction=" + Util.Clean(_audioTestDirection));
		list8.Add("spatial_audio=" + Util.Clean(_spatialState));
		if (_mania != null)
		{
			foreach (string row in _mania.StateRows())
			{
				list8.Add(row);
			}
		}
		foreach (string device in DeviceRows())
		{
			list8.Add("audio_device_row=" + device);
		}
		if (string.IsNullOrEmpty(blocked) && lyricsEnabled && index >= 0)
		{
			// the panel shows two lines before and three after the current one: the new mod
			// draws its lyric column from these rows, not from previous/next alone
			for (int offset2 = -2; offset2 <= 3; offset2++)
			{
				int row = index + offset2;
				if (offset2 == 0 || row < 0 || row >= list7.Count || string.IsNullOrEmpty(list7[row].Text))
				{
					continue;
				}
				list8.Add("lyric_context=" + offset2 + "\t" + Util.Clean(list7[row].Text) + "\t" + Util.Clean(list7[row].Translation));
				list8.Add("lyric_context_at=" + offset2 + "\t" + list7[row].At.ToString("0.000", CultureInfo.InvariantCulture));
			}
		}
		if (lyricWindow.HasValue && list7.Count > 0)
		{
			// the game's own lyric window: nine rows around the one it asked for, so it can
			// scroll without another round trip
			int center = Math.Max(0, Math.Min(lyricWindow.Value, list7.Count - 1));
			list8.Add("lyric_window_center=" + center);
			for (int row2 = Math.Max(0, center - 4); row2 < Math.Min(list7.Count, center + 5); row2++)
			{
				list8.Add("lyric_window_row=" + row2 + "\t" + list7[row2].At.ToString("0.000", CultureInfo.InvariantCulture)
					+ "\t" + Util.Clean(list7[row2].Text) + "\t" + Util.Clean(list7[row2].Translation));
			}
		}
		if (lyricsEnabled && string.IsNullOrEmpty(blocked))
		{
			switch (state)
			{
			case "playing":
			case "paused":
			case "buffering":
				list8.Add("world_timing=1");
				AppendWorldRows(list8, list7, index, num + offset / 1000.0);
				break;
			}
		}
		foreach (Playlist item in list)
		{
			list8.Add("list=" + item.Id + "\t" + Util.Clean(item.Name));
		}
		foreach (Playlist item2 in list)
		{
			if (hashSet.Contains(item2.Id))
			{
				if (dictionary3.TryGetValue(item2.Id, out var value7))
				{
					list8.Add("list_art=" + item2.Id + "\t" + value7);
				}
				if (dictionary4.TryGetValue(item2.Id, out var value8))
				{
					list8.Add("list_key=" + item2.Id + "\t" + value8);
				}
			}
		}
		if (!string.IsNullOrEmpty(recommendState))
		{
			list8.Add("recommend_state=" + recommendState);
			list8.Add("recommend_more=" + recommendMore);
		}
		foreach (Playlist item3 in list2)
		{
			dictionary.TryGetValue(item3.Id, out var value9);
			string recommendName = Util.Clean(item3.Name);
			// the mod's row pattern needs one character of name; an empty one would drop the card
			list8.Add("recommend=" + item3.Id + "\t" + (recommendName.Length == 0 ? item3.Id : recommendName) + "\t" + value9);
			if (dictionary2.TryGetValue(item3.Id, out var value10))
			{
				list8.Add("recommend_key=" + item3.Id + "\t" + value10);
			}
		}
		if (!string.IsNullOrEmpty(podcastChannel))
		{
			list8.Add("podcast_id=" + podcastChannel);
			list8.Add("podcast_filter=" + Util.Clean(podcastFilter));
			list8.Add("podcast_filter_serial=" + podcastFilterSerial.ToString(CultureInfo.InvariantCulture));
		}
		if (!string.IsNullOrEmpty(radioState))
		{
			list8.Add("radio_state=" + radioState);
			list8.Add("radio_keyword=" + Util.Clean(radioKeyword));
			list8.Add("radio_more=" + radioMore);
			list8.Add("radio_offset=" + radioOffset.ToString(CultureInfo.InvariantCulture));
			list8.Add("radio_serial=" + radioSerial.ToString(CultureInfo.InvariantCulture));
			foreach (RadioChannel item4 in list5)
			{
				string radioName = Util.Clean(item4.Name);
				// same one-character rule as recommend=: a nameless channel would vanish in game
				list8.Add("radio=" + item4.Id + "\t" + (radioName.Length == 0 ? item4.Id : radioName) + "\t" + Util.Clean(item4.Description));
			}
		}
		if (!string.IsNullOrEmpty(podcastState))
		{
			list8.Add("podcast_state=" + podcastState);
			list8.Add("podcast_more=" + podcastMore);
			list8.Add("podcast_offset=" + podcastOffset.ToString(CultureInfo.InvariantCulture));
			foreach (Track item5 in list6)
			{
				int num6 = ((item5.Duration > 0.0) ? ((int)item5.Duration) : 0);
				list8.Add("podcast_episode=" + item5.Id + "\t" + Util.Clean(item5.Title) + "\t" + num6);
			}
		}
		if (!string.IsNullOrEmpty(searchState))
		{
			list8.Add("search_state=" + searchState);
			list8.Add("search_serial=" + searchSerial);
			list8.Add("search_keyword=" + Util.Clean(searchKeyword));
			list8.Add("search_more=" + searchMore);
			list8.Add("search_offset=" + searchOffset.ToString(CultureInfo.InvariantCulture));
			for (int k = 0; k < list4.Count; k++)
			{
				list8.Add("search_result=" + (k + 1) + "\t" + Util.Clean(list4[k].Title) + "\t" + Util.Clean(list4[k].Artist));
			}
		}
		for (int l = Math.Max(0, trackFirst - 1); l < Math.Min(trackFirst + 6, list3.Count); l++)
		{
			string text5 = Util.Clean(list3[l].Title);
			if (string.IsNullOrEmpty(text5))
			{
				text5 = "第 " + (l + 1) + " 首";
			}
			list8.Add("track=" + (l + 1) + "\t" + text5 + "\t");
		}
		list8.Add("play_ticket_protocol=1");
		if (!string.IsNullOrEmpty(_playAck))
		{
			list8.Add("play_ack=" + Util.Clean(_playAck));
		}
		if (!string.IsNullOrEmpty(previewRevision))
		{
			// the mod reads ncm_lyric_preview.txt only when this revision changes
			list8.Add("preview_rev=" + Util.Clean(previewRevision));
		}
		MusicSnapshot stats = MusicStats.Snapshot();
		if (stats.Total > 0)
		{
			// The 1.5.3 mod renders the "年度常听" label and gates its F7 stats block on these
			// rows, so omit them entirely until there is at least one play.
			list8.Add("music_stats=" + MusicStats.FormatSummary(stats.Today, stats.Year, stats.Total));
			string top = MusicStats.FormatTop(stats.Top);
			if (!string.IsNullOrEmpty(top))
			{
				list8.Add("music_top=" + top);
			}
		}
		OverrideManiaStateRows(list8);
		AppendRoomRows(list8, index2 + 1);
		try
		{
			Util.AtomicWrite(ModPath("ncm_state.txt"), string.Join("\n", list8) + "\n");
		}
		catch
		{
		}
	}

	/// <summary>Diagnostics are read by the game's F7 page from the mod's state root. In a 1.5.0
	/// session that root is HD2Music, not the plugin's HD2Phone settings folder, so publish to
	/// both. The legacy path is always written first to keep older mod versions unchanged.</summary>
	private string WriteRootFile(string name, string content)
	{
		string file = Path.Combine(Root, name);
		Util.AtomicWrite(file, content);
		if (!string.Equals(EffectiveModRoot, Root, StringComparison.OrdinalIgnoreCase))
		{
			Util.AtomicWrite(ModPath(name), content);
		}
		return file;
	}

	/// <summary>Append one plugin-side event to the file the game's diagnostics page labels
	/// "助手最近日志". The upstream helper writes the same path when it is the one playing; in a
	/// helper-free run these lines are the only evidence the page has. Never throws: playback,
	/// handshake and room paths must not break because a log write failed.</summary>
	internal void Diagnostic(string eventName, string detail = null)
	{
		// while the helper holds the lock it owns this file too; the plugin is read-only there
		if (_lockedOut)
		{
			return;
		}
		try
		{
			DateTime now = DateTime.Now;
			string line = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
				+ "." + now.Millisecond.ToString("000", CultureInfo.InvariantCulture)
				+ " " + Util.Clean(eventName);
			if (!string.IsNullOrEmpty(detail))
			{
				line += " | " + Util.Clean(detail);
			}
			lock (_diagnosticLog)
			{
				_diagnosticLog.Add(line);
				while (_diagnosticLog.Count > DiagnosticLineLimit)
				{
					_diagnosticLog.RemoveAt(0);
				}
				while (_diagnosticLog.Count > 1
					&& Encoding.UTF8.GetByteCount(string.Join("\n", _diagnosticLog)) >= DiagnosticByteLimit)
				{
					_diagnosticLog.RemoveAt(0);
				}
				WriteRootFile("ncm_helper_diagnostics.txt", string.Join("\n", _diagnosticLog) + "\n");
			}
		}
		catch
		{
		}
	}

	/// <summary>The upstream helper's rolling log, when it is the one running. Bounded so a large
	/// log cannot inflate a bug report; a missing file is a normal state, not a failure.</summary>
	internal static string ReadHelperLog(string root)
	{
		string path = Path.Combine(root ?? "", "ncm_helper_diagnostics.txt");
		try
		{
			byte[] bytes = File.ReadAllBytes(path);
			return Encoding.UTF8.GetString(bytes, 0, Math.Min(32768, bytes.Length));
		}
		catch
		{
			return "未读取到助手日志";
		}
	}

	/// <summary>The game's own F7 translation switch, mirrored from ncm_player_appearance.txt.</summary>
	internal static bool ReadTranslation(string root)
	{
		try
		{
			foreach (string line in File.ReadAllLines(Path.Combine(root ?? "", "ncm_player_appearance.txt")))
			{
				if (line.StartsWith("translation=", StringComparison.OrdinalIgnoreCase))
				{
					return line.Substring("translation=".Length).Trim() != "0";
				}
			}
		}
		catch
		{
		}
		return true;
	}

	public bool TranslationEnabled
	{
		get
		{
			if (_lockedOut)
			{
				string pick = ReadSetting("ncm_translation_pick.txt", null);
				if (pick == "0" || pick == "1")
				{
					return pick == "1";
				}
				// The helper's 1.5.x appearance file lives in the rust mod root even when no
				// rust2 marker resolved _dataHub.ModRoot; prefer it over the legacy copy.
				string root = EffectiveRustModRoot;
				if (File.Exists(Path.Combine(root, "ncm_player_appearance.txt")))
				{
					return ReadTranslation(root);
				}
			}
			return ReadTranslation(EffectiveModRoot);
		}
	}

	/// <summary>Flip only translation= in the game's appearance file: theme, opacity, hue and the
	/// rest belong to the game's own appearance page. The mod reads this on (re)enable, so the
	/// plugin does not pretend the change is live in a running game. While the helper holds the
	/// lock the appearance file belongs to its data root: the choice goes to the plugin's own
	/// pick file instead and is applied when the plugin takes the lock back.</summary>
	public void SetTranslation(bool on)
	{
		if (_lockedOut)
		{
			WriteSetting("ncm_translation_pick.txt", on ? "1" : "0");
			return;
		}
		WriteAppearanceTranslation(on);
		Diagnostic("translation", "value=" + (on ? "1" : "0"));
	}

	private void WriteAppearanceTranslation(bool on)
	{
		string path = ModPath("ncm_player_appearance.txt");
		List<string> lines = new List<string>();
		bool found = false;
		try
		{
			if (File.Exists(path))
			{
				foreach (string line in File.ReadAllLines(path))
				{
					if (line.StartsWith("translation=", StringComparison.OrdinalIgnoreCase))
					{
						lines.Add("translation=" + (on ? "1" : "0"));
						found = true;
					}
					else
					{
						lines.Add(line);
					}
				}
			}
		}
		catch
		{
		}
		if (!found)
		{
			lines.Add("translation=" + (on ? "1" : "0"));
		}
		Util.AtomicWrite(path, string.Join("\n", lines) + "\n");
	}

	/// <summary>Apply a locked-out translation pick to the game's appearance file once the plugin
	/// owns the lock again, then drop the pick so a later game-side F7 change is not shadowed.</summary>
	private void SyncTranslation()
	{
		if (_lockedOut)
		{
			return;
		}
		string pick = ReadSetting("ncm_translation_pick.txt", null);
		if (pick != "0" && pick != "1")
		{
			return;
		}
		try
		{
			WriteAppearanceTranslation(pick == "1");
		}
		catch
		{
			return;
		}
		try
		{
			File.Delete(Path.Combine(Root, "ncm_translation_pick.txt"));
		}
		catch
		{
		}
	}

	/// <summary>Write everything a bug report needs into one file next to the state file: what the
	/// plugin thinks it is doing, what the decoder is doing, and whether the files the game reads
	/// are being written at all.</summary>
	public string ExportDiagnostics()
	{
		List<string> list = new List<string>();
		string track = "";
		lock (_lock)
		{
			list.Add("time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
			list.Add("version=" + typeof(Engine).Assembly.GetName().Version);
			list.Add("edition=standard");
			list.Add("decoder=" + (PcmSource.MfAvailable ? "media-foundation" : "ffmpeg-only") + " last=" + PcmSource.LastDecoder);
			list.Add("ffmpeg=" + FfmpegPath + " exists=" + (File.Exists(FfmpegPath) ? "yes" : "no"));
			list.Add("state_file=" + ModPath("ncm_state.txt"));
			list.Add("mod_state_root=" + EffectiveModRoot);
			list.Add("data_dir_note=" + I18n.Text("助手首次启动会把 HD2Music/HD2Phone 的数据补迁到新目录并保留原文件；插件设置仍在 HD2Phone，游戏状态在 MODSTATE。").Replace("MODSTATE", Path.GetFileName(EffectiveModRoot)));
			list.Add("smtc_online_lyrics=opt-in");
			list.Add("smtc_online_note=" + I18n.Text("SMTC 联网补词是插件的可选开关（默认关闭）；开启后缺词时会把歌名、歌手、专辑和时长发送给 QQ 音乐和 LRCLIB，可随时在设置里关闭。"));
			list.Add("account=" + Masked(_account));
			list.Add("locked_out=" + (_lockedOut ? "yes" : "no"));
			list.Add("lock_holder=" + ((_lockHolder > 0) ? (_lockHolder.ToString(CultureInfo.InvariantCulture) + " " + HolderName(_lockHolder)) : "-"));
			DataHub hub = _dataHub;
			list.Add("hub_handshaked=" + ((hub != null && hub.Handshaked) ? "yes" : "no") + " hub_note=" + ((hub != null && hub.Note != null) ? hub.Note : "-"));
			list.Add("game_pid=" + Player.GameWatch.Pid.ToString(CultureInfo.InvariantCulture) + " heartbeat=" + (Player.GameWatch.Beat ? "yes" : "no") + " game=" + ((Player.GameWatch.Pid > 0) ? "yes" : "no") + " playback_token=stable");
			list.Add("log=" + Path.Combine(Root, "ncm_plugin.log"));
			list.Add("state=" + _state + " notice=" + _notice);
			list.Add("list=" + _currentList + " (" + _currentListId + ")");
			if (_index >= 0 && _index < _queueTracks.Count)
			{
				track = _queueTracks[_index].Artist + " - " + _queueTracks[_index].Title;
			}
			list.Add("track=" + track);
			list.Add("position=" + (_index + 1) + "/" + _queueTracks.Count + " revision=" + _queueRevision);
			list.Add("quality=" + _quality + " order=" + _order + " automix=" + (_automix ? "on" : "off"));
			list.Add("lyrics=" + (_lyricsEnabled ? "on" : "off") + " rows=" + _lyricsRows.Count + " offset=" + ActiveLyricOffsetLocked());
			list.Add("seek_serial=" + _seekSerial + " audition=" + (_audition ? "on" : "off") + " trying=" + (_seeking ? "yes" : "no"));
			list.Add("recovery=" + _recovery + " resume_at=" + (_resumePosition.HasValue ? Moment(_resumePosition.Value) : "-")
				+ " attempts=" + _resumeAttempts);
			list.Add("radio=" + _radioState + " more=" + (_radioMore.Length == 0 ? "-" : _radioMore) + " offset=" + _radioOffset);
			list.Add("podcast=" + _podcastState + " more=" + (_podcastMore.Length == 0 ? "-" : _podcastMore) + " offset=" + _podcastOffset);
			list.Add("search=" + _searchState + " results=" + _searchResults.Count + " more=" + (_searchMore.Length == 0 ? "-" : _searchMore));
			if (Player != null)
			{
				PlaybackStatus status = Player.StatusSnapshot();
				list.Add("decoder=active:" + (Player.Active ? "yes" : "no") + " awaiting:" + (Player.AwaitingPlay ? "yes" : "no")
					+ " state:" + status.State + " pos:" + Number(status.Pos) + " dur:" + Number(status.Dur)
					+ " outcome:" + (Player.Outcome.HasValue ? Player.Outcome.Value.ToString(CultureInfo.InvariantCulture) : "-"));
				list.Add("audio_error=" + Util.Clean(Player.LastError) + " output_error=" + (Player.OutputError ? "yes" : "no")
					+ " decoder_exit=" + (Player.LastDecoderExit.HasValue ? Player.LastDecoderExit.Value.ToString(CultureInfo.InvariantCulture) : "-")
					+ " attempts=" + Util.Clean(Player.OutputAttempts));
				list.Add("diagnostic_audio=" + Util.Clean(_playbackError));
			}
		}
		string file = null;
		list.Add("helper_log=" + Util.Clean(ReadHelperLog(EffectiveModRoot)));
		try
		{
			FileInfo info = new FileInfo(ModPath("ncm_state.txt"));
			list.Add("state_file_written=" + (info.Exists ? info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "never"));
			file = WriteRootFile("ncm_diagnostics.txt", string.Join("\n", list) + "\n");
			lock (_lock)
			{
				_notice = "已导出诊断：" + file;
			}
		}
		catch (Exception ex)
		{
			lock (_lock)
			{
				_notice = "诊断导出失败：" + ex.Message;
			}
		}
		return file;
	}

	/// <summary>Enough of an account name to recognise your own report, not enough to leak it.</summary>
	private static string Masked(string value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return "-";
		}
		return value.Length <= 2 ? "***" : value.Substring(0, 2) + "***";
	}

	private static string Number(double value)
	{
		if (double.IsNaN(value) || double.IsInfinity(value))
		{
			value = 0.0;
		}
		return value.ToString("0.###", CultureInfo.InvariantCulture);
	}

	private static long Epoch()
	{
		return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
	}

	/// <summary>The end of a lyric row: the next row's start when it advances, else the track
	/// duration, else one second after the row (mirrors the published lyric_until).</summary>
	internal static double LyricLineUntil(List<LyricLine> rows, int index, double duration)
	{
		if (rows == null || index < 0 || index >= rows.Count)
		{
			return -1.0;
		}
		double at = rows[index] == null ? 0.0 : rows[index].At;
		if (index + 1 < rows.Count && rows[index + 1] != null && rows[index + 1].At > at)
		{
			return rows[index + 1].At;
		}
		if (duration > at)
		{
			return duration;
		}
		return at + 1.0;
	}

	/// <summary>1.5.7 rapid-line flag per row: 0 normal, 1 short (until - at &lt;= 0.56 s),
	/// 2 follows a fast row within 0.56 s (module3 prepare_lyric_timing rule).</summary>
	internal static int[] LyricFastFlags(List<LyricLine> rows, double duration)
	{
		int[] flags = new int[rows == null ? 0 : rows.Count];
		for (int i = 0; i < flags.Length; i++)
		{
			if (rows[i] == null)
			{
				continue;
			}
			double at = rows[i].At;
			double until = LyricLineUntil(rows, i, duration);
			if (until >= at && until - at <= 0.560001)
			{
				flags[i] = 1;
			}
			else if (i > 0 && rows[i - 1] != null && flags[i - 1] == 1
				&& at >= rows[i - 1].At && at - rows[i - 1].At <= 0.560001)
			{
				flags[i] = 2;
			}
		}
		return flags;
	}

	/// <summary>Sanitize one TAB-separated cue column (no controls, bounded UTF-8 bytes).</summary>
	static string CueField(string text, int maxBytes)
	{
		if (string.IsNullOrEmpty(text))
		{
			return "";
		}
		var builder = new StringBuilder(text.Length);
		foreach (char c in text)
		{
			builder.Append((c < ' ' || c == '\u007f') ? ' ' : c);
		}
		string value = builder.ToString();
		if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
		{
			return value;
		}
		int bytes = 0;
		int i = 0;
		while (i < value.Length)
		{
			int length = char.IsSurrogatePair(value, i) ? 2 : 1;
			int add = Encoding.UTF8.GetByteCount(value.Substring(i, length));
			if (bytes + add > maxBytes)
			{
				break;
			}
			bytes += add;
			i += length;
		}
		return value.Substring(0, i);
	}

	/// <summary>Upcoming lyric rows after <paramref name="index"/> as 1.5.7 cue rows
	/// (<c>field=i\tt\tstop\tmotion\ttext\ttr\tmarks</c>): consecutive indexes, non-decreasing
	/// times, at most 48 rows and 16 KiB of packet bytes.</summary>
	internal static List<string> LyricCueRows(List<LyricLine> rows, int index, double duration, string field)
	{
		var result = new List<string>();
		if (rows == null || index < 0 || index >= rows.Count || string.IsNullOrEmpty(field))
		{
			return result;
		}
		int[] flags = LyricFastFlags(rows, duration);
		int bytes = 0;
		for (int i = index + 1; i < rows.Count && result.Count < 48; i++)
		{
			LyricLine line = rows[i];
			if (line == null)
			{
				break;
			}
			string text = CueField(line.Text, 640);
			string translation = CueField(line.Translation, 640);
			string marks = Marks(line, 0.0);
			string payload = i.ToString(CultureInfo.InvariantCulture) + "\t"
				+ line.At.ToString("0.000", CultureInfo.InvariantCulture) + "\t"
				+ LyricLineUntil(rows, i, duration).ToString("0.000", CultureInfo.InvariantCulture) + "\t"
				+ (flags[i] == 0 ? "0" : flags[i].ToString(CultureInfo.InvariantCulture)) + "\t"
				+ text + "\t" + translation + "\t" + marks;
			int cost = Encoding.UTF8.GetByteCount(payload) + field.Length + 2;
			if (bytes + cost > 16 * 1024)
			{
				break;
			}
			bytes += cost;
			result.Add(field + "=" + payload);
		}
		return result;
	}

	private static string Marks(LyricLine line, double position)
	{
		if (line == null || line.Words == null || line.Words.Count == 0)
		{
			return "";
		}
		List<string> list = new List<string>();
		int num = 0;
		int num2 = 0;
		long val = 0L;
		foreach (LyricWord word in line.Words)
		{
			string text = Util.Clean(word.Text);
			if (text.Length != 0)
			{
				if (num + text.Length > 160)
				{
					text = text.Substring(0, Math.Max(0, 160 - num));
				}
				if (text.Length == 0)
				{
					break;
				}
				num += text.Length;
				num2 += Encoding.UTF8.GetByteCount(text);
				val = Math.Max(val, (long)Math.Round(word.At * 1000.0));
				list.Add(val + ":" + num2);
				if (num >= 160)
				{
					break;
				}
			}
		}
		return string.Join(",", list);
	}

	private static string Prefix(List<LyricLine> rows, int index, double position)
	{
		if (index < 0 || index >= rows.Count)
		{
			return "";
		}
		StringBuilder stringBuilder = new StringBuilder();
		foreach (LyricWord word in rows[index].Words)
		{
			if (word.At <= position)
			{
				stringBuilder.Append(word.Text);
			}
		}
		return Util.Clean(stringBuilder.ToString());
	}

	private static void AppendWorldRows(List<string> rows, List<LyricLine> lines, int index, double position)
	{
		for (int num = index - 1; num >= 0; num--)
		{
			double at = lines[num + 1].At;
			if (position > at + 5.0)
			{
				break;
			}
			string text = lines[num].Text;
			if (!string.IsNullOrEmpty(text))
			{
				rows.Add("world_timed=previous\t" + num + "\t" + Number(at) + "\t" + Util.Clean(text) + "\t" + Util.Clean(lines[num].Translation));
			}
		}
		for (int i = index + 1; i < lines.Count; i++)
		{
			if (!string.IsNullOrEmpty(lines[i].Text))
			{
				rows.Add("world_timed=next\t" + i + "\t" + Number(lines[i].At) + "\t" + Util.Clean(lines[i].Text) + "\t" + Util.Clean(lines[i].Translation));
				break;
			}
		}
		for (int num2 = index - 1; num2 >= 0; num2--)
		{
			double num3 = lines[num2 + 1].At + 2.0;
			if (position >= num3)
			{
				break;
			}
			string text2 = lines[num2].Text;
			if (!string.IsNullOrEmpty(text2))
			{
				rows.Add("world_cue=previous\t" + num2 + "\t" + Util.Clean(text2) + "\t" + Util.Clean(lines[num2].Translation));
				rows.Add("world_expiry=" + num2 + "\t" + Number(num3));
			}
		}
		for (int j = index + 1; j < lines.Count && !(position < lines[j].At - 2.0); j++)
		{
			if (!string.IsNullOrEmpty(lines[j].Text))
			{
				rows.Add("world_cue=next\t" + j + "\t" + Util.Clean(lines[j].Text) + "\t" + Util.Clean(lines[j].Translation));
				break;
			}
		}
	}

	private void PublishSpectrum()
	{
		if (_lockedOut || SmtcFollowEnabled || Player == null)
		{
			return;
		}
		string text = Player.Spectrum();
		string text2 = _seekSerial + "|" + text;
		double num = Now();
		if (!(text2 == _spectrumKey) || (Player.Active && !(num - _spectrumAt < 0.5)))
		{
			try
			{
				Util.AtomicWrite(ModPath("ncm_spectrum.txt"), "time=" + Epoch().ToString(CultureInfo.InvariantCulture) + "\nserial=" + _seekSerial + "\nbands=" + text + "\n");
			}
			catch
			{
				return;
			}
			_spectrumKey = text2;
			_spectrumAt = num;
		}
	}

	/// <summary>Upstream 1.5.3 prefixes playback commands with "play_request &lt;ticket&gt; " once the
	/// state advertises play_ticket_protocol=1. Split the ticket from the untouched command so the
	/// normal dispatcher handles both the new and the legacy form; an unticketed line is passed
	/// through and reported as false.</summary>
	internal static bool TryReadPlayRequest(string line, out string ticket, out string command)
	{
		const string prefix = "play_request ";
		if (line != null && line.StartsWith(prefix, StringComparison.Ordinal))
		{
			int cut = line.IndexOf(' ', prefix.Length);
			if (cut > prefix.Length && cut + 1 < line.Length)
			{
				ticket = line.Substring(prefix.Length, cut - prefix.Length);
				command = line.Substring(cut + 1);
				return true;
			}
		}
		ticket = null;
		command = line;
		return false;
	}

	/// <summary>Identity of the game session a play ticket acknowledgement belongs to: the
	/// running pid plus whether we have handshaked for it. Both factors flip on a new game.</summary>
	string CurrentAckSession()
	{
		return Player.GameWatch.Pid.ToString(CultureInfo.InvariantCulture)
			+ "|" + ((_dataHub != null && _dataHub.Handshaked) ? "1" : "0");
	}

	/// <summary>Heartbeat housekeeping: drop a play-ticket acknowledgement when the session it
	/// was earned in is gone (new pid, or a fresh/lost handshake for the current pid). Kept as
	/// its own method so the persist-vs-clear decision can be driven without the loop thread.</summary>
	void SyncPlayAckSession()
	{
		string ackSession = CurrentAckSession();
		if (!string.Equals(ackSession, _playAckSession, StringComparison.Ordinal))
		{
			_playAckSession = ackSession;
			_playAck = null;
		}
	}

	/// <summary>Called by the command reader only after a ticketed line has been dispatched. The mod
	/// replaces the ticket on every new play request, so only the latest acknowledgement is kept.</summary>
	internal void AcknowledgePlayTicket()
	{
		_playAck = _playTicket;
		// Stamp the ack with the session it was earned in. The heartbeat loop then clears it
		// only when the session actually changes, never just because it noticed the first tick.
		_playAckSession = CurrentAckSession();
	}

	private void ProcessCommands()
	{
		string[] files;
		try
		{
			files = Directory.GetFiles(EffectiveModRoot, "ncm_cmd_*.txt");
		}
		catch
		{
			return;
		}
		Array.Sort(files, StringComparer.Ordinal);
		List<string> list = new List<string>();
		foreach (string item in files.Take(64))
		{
			try
			{
				string text = File.ReadAllText(item, Encoding.ASCII);
				// Only a room chat line is hex-encoded (up to 240 bytes) plus its prefix.
				// Giving every "together …" command the larger cap let malformed names and
				// invitations reach the room machine; upstream relaxes chat alone.
				int cap = text.StartsWith("together chat ", StringComparison.Ordinal) ? 1024 : 512;
				if (text.Length > cap)
				{
					File.Delete(item);
				}
				else if (text.EndsWith("\n", StringComparison.Ordinal))
				{
					bool num = (DateTime.UtcNow - File.GetLastWriteTimeUtc(item)).TotalSeconds < 45.0;
					File.Delete(item);
					if (num)
					{
						list.Add(text.Trim());
					}
				}
			}
			catch
			{
			}
		}
		int num2 = -1;
		int num3 = -1;
		for (int i = 0; i < list.Count; i++)
		{
			string unusedTicket;
			string commandLine;
			TryReadPlayRequest(list[i], out unusedTicket, out commandLine);
			if (commandLine.StartsWith("playlist ", StringComparison.Ordinal))
			{
				num2 = i;
			}
			if (commandLine.StartsWith("track_page ", StringComparison.Ordinal))
			{
				num3 = i;
			}
		}
		for (int j = 0; j < list.Count; j++)
		{
			string ticket;
			string commandLine;
			bool ticketed = TryReadPlayRequest(list[j], out ticket, out commandLine);
			if ((j < num2 && commandLine.StartsWith("playlist ", StringComparison.Ordinal)) || (j < num3 && commandLine.StartsWith("track_page ", StringComparison.Ordinal)))
			{
				continue;
			}
			try
			{
				if (ticketed)
				{
					_playTicket = ticket;
				}
				Command(commandLine, Now());
				if (ticketed)
				{
					AcknowledgePlayTicket();
				}
			}
			catch
			{
				lock (_lock)
				{
					_notice = "请求失败，请稍后重试";
				}
			}
		}
	}

	public void Command(string text, double now)
	{
		if (string.IsNullOrEmpty(text))
		{
			return;
		}
		int num = text.IndexOf(' ');
		string text2 = ((num < 0) ? text : text.Substring(0, num));
		string value = ((num < 0) ? "" : text.Substring(num + 1));
		if (text2 == null)
		{
			return;
		}
		// One parser for the mod's command files and the PC workbench: while a chart owns
		// StreamPlayer, refuse every transport command before it can start a second decoder or
		// move the queue slot the run will restore. Chart lifecycle and non-playback commands
		// pass through unchanged, including the mod's keep/ready/leave on the mania path.
		if (ManiaOwnsPlayback && !ManiaCommandAllowed(text2))
		{
			Notice("谱面演奏中，播放由谱面接管");
			return;
		}
		if (GuestPlaybackCommands.Contains(text2) && string.Equals(RoomRole, "guest", StringComparison.Ordinal))
		{
			Notice("播放由主持人控制");
			return;
		}
		if (text2 == "local_music")
		{
			LocalCommand(value);
			return;
		}
		if (text2 == "history_continue" || text2 == "history_play" || text2 == "history_check" || text2 == "history_remove")
		{
			HistoryCommand((text2 == "history_play" || text2 == "history_remove")
				? text2.Substring("history_".Length) + " " + value
				: text2.Substring("history_".Length));
			return;
		}
		if (text2 == "mania")
		{
			ManiaCommand(value);
			return;
		}
		if (text2 == "spatial")
		{
			SpatialCommand(value);
			return;
		}
		if (text2 == "audio_devices" || text2 == "audio_device" || text2 == "audio_test")
		{
			if (text2 != "audio_devices")
			{
				AudioCommand(text2.Substring(6) + (value.Length > 0 ? " " + value : ""));
			}
			return;
		}
		if (text2 == "ui_view" || text2 == "play_retry" || text2 == "queue_filter"
			|| text2 == "queue_filter_page" || text2 == "queue_locate")
		{
			string action = text2 == "play_retry" ? "retry"
				: text2 == "queue_filter" ? "filter"
				: text2 == "queue_filter_page" ? "filter_page"
				: text2 == "queue_locate" ? "locate"
				: "view";
			UiCommand(action + (value.Length > 0 ? " " + value : ""));
			return;
		}
		switch (text2.Length)
		{
		case 5:
			switch (text2[0])
			{
			case 'l':
				if (text2 == "login")
				{
					BeginQrLogin();
				}
				break;
			case 'm':
				if (text2 == "mania")
				{
					ManiaCommand(value);
				}
				break;
			case 'd':
				if (text2 == "daily")
				{
					Daily();
				}
				break;
			case 'r':
				if (text2 == "radio")
				{
					RadioDirectory();
				}
				break;
			case 'o':
				if (text2 == "order")
				{
					SetOrder(value);
				}
				break;
			}
			break;
		case 6:
			switch (text2[0])
			{
			case 'c':
				if (text2 == "cancel")
				{
					CancelLogin();
				}
				break;
			case 's':
				if (!(text2 == "search"))
				{
					break;
				}
				try
				{
					Search(Encoding.UTF8.GetString(Hex(value)));
					break;
				}
				catch
				{
					break;
				}
			case 't':
				if (text2 == "toggle")
				{
					Toggle();
				}
				break;
			case 'l':
				if (text2 == "lyrics")
				{
					SetLyrics(value == "1");
				}
				break;
			}
			break;
		case 7:
			switch (text2[0])
			{
			case 'r':
				if (text2 == "refresh")
				{
					RefreshAccount();
				}
				break;
			case 'p':
				if (text2 == "podcast")
				{
					Podcast(value);
				}
				break;
			case 'q':
				if (text2 == "quality")
				{
					SetQuality(value);
				}
				break;
			case 'a':
				if (text2 == "automix")
				{
					SetAutomix(value == "1");
				}
				break;
			case 'v':
			{
				if (text2 == "vol_set" && int.TryParse(value, out var result2) && result2 >= 0 && result2 <= 100)
				{
					SetVolume(result2);
				}
				break;
			}
			}
			break;
		case 8:
			switch (text2[0])
			{
			case 'a':
				if (text2 == "audition" && SeekFields(value, 5, out var auditionFields)
					&& double.TryParse(auditionFields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var from)
					&& double.TryParse(auditionFields[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var to))
				{
					Audition(from, to);
				}
				break;
			case 'l':
				if (text2 == "list_art")
				{
					SetVisiblePlaylists(value.Split(new char[3] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries));
				}
				break;
			case 't':
				if (text2 == "together")
				{
					// The mod sends "together name <hex>", "together chat <hex>" etc. Split
					// the subcommand from its argument: passing the whole string as the
					// action made RoomSession's switch miss every command with a value.
					int at = value.IndexOf(' ');
					string sub = at < 0 ? value : value.Substring(0, at);
					string arg = at < 0 ? null : value.Substring(at + 1);
					RoomAct(sub, arg);
				}
				break;
			case 'p':
			{
				if (!(text2 == "playlist"))
				{
					break;
				}
				// Upstream 1.5.3 sends "playlist <id> play"; older mods send the bare id.
				// Drop the trailing action so both forms resolve to the same list id.
				string listId = value.EndsWith(" play", StringComparison.Ordinal)
					? value.Substring(0, value.Length - " play".Length)
					: value;
				Playlist playlist;
				lock (_lock)
				{
					playlist = _lists.FirstOrDefault((Playlist p) => p.Id == listId) ?? _recommended.FirstOrDefault((Playlist p) => p.Id == listId);
				}
				if (playlist != null)
				{
					OpenPlaylist(playlist);
				}
				break;
			}
			}
			break;
		case 10:
			switch (text2[0])
			{
			case 'r':
				if (text2 == "radio_more")
				{
					RadioMore(value.Trim());
					break;
				}
				if (!(text2 == "radio_play"))
				{
					break;
				}
				lock (_lock)
				{
					RadioChannel radioChannel = _radios.FirstOrDefault((RadioChannel r) => r.Id == value);
					if (radioChannel != null)
					{
						RadioPlay(radioChannel);
					}
					break;
				}
			case 'q':
			{
				if (!(text2 == "queue_edit"))
				{
					break;
				}
				string[] parts = value.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length == 4 && parts[0] == _currentListId
					&& int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var row)
					&& row >= 1 && row <= _queueTracks.Count
					&& parts[2] == _queueRevision.ToString(CultureInfo.InvariantCulture))
				{
					QueueEdit(row - 1, parts[3]);
				}
				break;
			}
			case 't':
				if (!(text2 == "track_page"))
				{
					if (!(text2 == "track_play"))
					{
						break;
					}
					// F7 numbers rows from the state file it last read. The list id can drift
					// (room switch, playlist refresh) while the rows are still ours; treating
					// that as a silent no-op made a middle-row click look broken in game.
					// 1.5.3 also appends its queue revision: "track_play <list> <row> <revision>".
					// The row is still ours; ignore the list id and the trailing revision.
					string[] parts = value.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
					if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.Integer,
						CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= _queueTracks.Count)
					{
						// The mod's ticketed play request is a fresh play like Play/Next: cut any
						// in-flight opt-in lyric chain before this row is queued on the worker.
						Interlocked.Increment(ref _lyricRequestSerial);
						int epoch = BeginPlayIntent();
						WithScheduledPlayEpoch(epoch, delegate
						{
							Post(delegate
							{
								StartPlayAt(number - 1, 0.0);
							});
						});
					}
				}
				else
				{
					int num4 = value.IndexOf(' ');
					if (num4 > 0 && value.Substring(0, num4) == _currentListId && int.TryParse(value.Substring(num4 + 1), out var result5))
					{
						SetTrackFirst(result5);
					}
				}
				break;
			}
			break;
		case 4:
			switch (text2[3])
			{
			case 't':
				if (text2 == "next")
				{
					Next();
				}
				break;
			case 'v':
				if (text2 == "prev")
				{
					Previous();
				}
				break;
			case 'k':
				if (text2 == "seek" && SeekFields(value, 4, out var seekFields)
					&& double.TryParse(seekFields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var result4))
				{
					Seek(result4, false, seekFields);
				}
				break;
			case 'p':
				// The mod sends "stop" from its on_disable when the game closes. 1.5.4 makes
				// stopping there a listener choice (default ON); OFF keeps playback alive.
				if (text2 == "stop")
				{
					HandleGameExit();
				}
				break;
			}
			break;
		case 9:
			if (text2 == "recommend")
			{
				LoadRecommendations(value == "more");
			}
			break;
		case 2:
			if (text2 == "fm")
			{
				Fm();
			}
			break;
		case 12:
			if (text2 == "radio_search")
			{
				try
				{
					RadioSearch(Encoding.UTF8.GetString(Hex(value)));
				}
				catch
				{
				}
			}
			else if (text2 == "podcast_play")
			{
				int num5 = value.IndexOf(' ');
				if (num5 > 0)
				{
					PodcastPlay(value.Substring(0, num5), value.Substring(num5 + 1));
				}
			}
			else if (text2 == "podcast_more")
			{
				int num5 = value.IndexOf(' ');
				if (num5 > 0)
				{
					PodcastMore(value.Substring(0, num5), value.Substring(num5 + 1).Trim());
				}
			}
			else if (text2 == "lyric_window" && SeekFields(value, 4, out var windowFields)
				&& int.TryParse(windowFields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var row))
			{
				LyricWindow(row);
			}
			break;
		case 18:
			if (text2 == "lyric_window_close")
			{
				LyricWindow(null);
			}
			break;
		case 17:
			if (text2 == "stop_on_game_exit")
			{
				string flag = value.Trim();
				if (flag == "0" || flag == "1")
				{
					SetStopOnGameExit(flag == "1");
				}
			}
			break;
		case 16:
			if (text2 == "search_clipboard")
			{
				SearchClipboard();
			}
			break;
		case 11:
			if (text2 == "search_more")
			{
				SearchMore(value);
			}
			else if (text2 == "search_play")
			{
				int num2 = value.IndexOf(' ');
				if (num2 > 0 && int.TryParse(value.Substring(num2 + 1), out var result3) && value.Substring(0, num2) == _searchSerial.ToString(CultureInfo.InvariantCulture))
				{
					SearchPlay(result3 - 1);
				}
			}
			break;
		case 3:
		{
			if (text2 == "vol" && int.TryParse(value, out var result))
			{
				SetVolume(Player.Volume + result);
			}
			break;
		}
		case 14:
			if (text2 == "podcast_filter")
			{
				try
				{
					PodcastFilter(Encoding.UTF8.GetString(Hex(value)));
				}
				catch
				{
				}
			}
			else if (text2 == "search_enqueue")
			{
				string[] parts = value.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length == 2 && parts[0] == _searchSerial.ToString(CultureInfo.InvariantCulture)
					&& int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var row)
					&& row >= 1 && row <= _searchResults.Count)
				{
					SearchEnqueue(row - 1);
				}
			}
			break;
		case 15:
			if (text2 == "radio_clipboard")
			{
				RadioClipboard();
			}
			break;
		case 24:
			if (text2 == "podcast_filter_clipboard")
			{
				PodcastFilterClipboard();
			}
			break;
		case 13:
			if (text2 == "audition_stop")
			{
				StopAudition();
			}
			break;
		}
	}

	/// <summary>The game echoes the list, the row and the seek serial it was shown. A command that
	/// does not match all three came from a track the listener has already left, so it is dropped
	/// rather than applied to whatever is playing now.</summary>
	private bool SeekFields(string value, int count, out string[] fields)
	{
		fields = value.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		return fields.Length == count && SeekFieldsMatch(fields);
	}

	/// <summary>Match the echoed list/row/serial against the current track. Callers that act on
	/// the match hold _lock so the check and the seek are atomic with the worker's track change.</summary>
	private bool SeekFieldsMatch(string[] fields)
	{
		return fields != null && fields.Length >= 3
			&& fields[0] == _currentListId
			&& fields[1] == (_index + 1).ToString(CultureInfo.InvariantCulture)
			&& fields[2] == _seekSerial.ToString(CultureInfo.InvariantCulture);
	}

	private static byte[] Hex(string text)
	{
		if (string.IsNullOrEmpty(text) || text.Length % 2 != 0)
		{
			return new byte[0];
		}
		byte[] array = new byte[text.Length / 2];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = byte.Parse(text.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
		}
		return array;
	}
}

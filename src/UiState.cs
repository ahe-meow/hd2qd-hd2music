using System.Collections.Generic;

namespace Hd2Qd.HD2Music;

public sealed class LocalTrackView
{
	public string Id = "";
	public string Path = "";
	public string Title = "";
	public string Artist = "";
	public string Album = "";
	public double Duration;
}

public sealed class KugouAccountChoice
{
	public string UserId = "";
	public string Nickname = "";
	public string Grade = "";
}

public sealed class UiState
{
	public string Account = "";

	public string Notice = "";

	public string ModVersion = "";

	public string ModImportStage = "";

	public int ModImportPercent;

	public bool GameRunning;

	public bool GameBeat;

	public bool ModInstalled;

	public bool ModHandshaked;

	/// <summary>True once the manager's library was read; false while unreadable, so the
	/// status bar falls back to the disk-only order instead of claiming the mod is missing.</summary>
	public bool ModManagerKnown;

	public bool ModInLibrary;

	public bool ModEnabled;

	public bool ModDeployed;

	public string State = "idle";

	public string Title = "";

	public string Artist = "";

	public string Album = "";

	public string CoverUrl = "";

	public string PlaylistName = "";

	public string Quality = "standard";

	public string Order = "order";

	public string Lyric = "";

	public string PreviousLyric = "";

	public string NextLyric = "";

	public string Translation = "";

	public string QrMatrix = "";

	public string QrResult = "";

	public string SearchKeyword = "";

	/// <summary>"netease" or "kugou": which online source the SEARCH page queries.</summary>
	public string SearchSource = "netease";

	public bool NeteaseLoggedIn;

	public string KugouQrMatrix = "";

	public string KugouQrResult = "";

	public string KugouQrNotice = "";

	public string KugouLoginNotice = "";

	public List<KugouAccountChoice> KugouAccounts = new List<KugouAccountChoice>();

	public string KugouRiskEventId = "";
	public string KugouRiskStage = "";
	public string KugouRiskNotice = "";
	public int KugouRiskType;
	public string KugouRiskTxAppId = "";

	public string SearchState = "";

	public string SearchMore = "";

	public int SearchOffset;

	public string RadioKeyword = "";

	public string PodcastFilter = "";

	public int PodcastFilterSerial;

	public string RecommendMore = "";

	public bool AccountLoading;

	public string LyricPrefix = "";

	public string RadioState = "";

	public string PodcastState = "";

	public string RadioMore = "";

	public string PodcastMore = "";

	/// <summary>Sort intent owned by Engine; the episodes list is rendered from its snapshot.</summary>
	public string PodcastSortKey = "time";

	public bool PodcastSortDesc = false;

	public int RadioOffset;

	public int PodcastOffset;

	/// <summary>Fetch serial of the shown channel's episode list; a new channel bumps it even
	/// when its page has the same sort, count and load state as the previous one.</summary>
	public int PodcastSerial;

	public string RecommendState = "";

	public string SmsStage = "";

	public string SmsNotice = "";

	public string PasswordNotice = "";

	public string Key = "";

	public int Index;

	public int Count;

	public int TrackFirst = 1;

	public int QueueRevision;

	public int LyricIndex = -1;

	public int SearchSerial;

	public double Pos;

	public double Position;

	public double Duration;

	public int Volume = 65;

	public bool LyricsEnabled = true;

	/// <summary>Opt-in QQ/LRCLIB lyric matching for the plugin's own playback, off by default.
	/// Static because NeteaseClient.LyricsFor has no snapshot reference; UiState remains the one
	/// state source. Engine restores it from ncm_online_lyric_pick.txt on start and is the only
	/// writer (via SetOnlineLyricMatch from the settings switch); the view never mutates it.
	/// Volatile because NeteaseClient reads it on the command worker while the UI thread toggles
	/// it, so the opt-in is observed on the very next lyric lookup.</summary>
	public static volatile bool OnlineLyricMatch;

	public int LyricOffsetMs;

	public bool Automix = true;

	/// <summary>1.5.4 choice shared with F7: stop playback when the game exits (default ON).</summary>
	public bool StopOnGameExit = true;

	public bool SeekReady;

	public bool Seeking;

	public bool Audition;

	public List<Playlist> Lists = new List<Playlist>();

	public List<Playlist> Recommended = new List<Playlist>();

	public List<Track> Queue = new List<Track>();
	public List<int> Upcoming = new List<int>();

	/// <summary>Tracks of the playlist currently being browsed; browsing never touches Queue.</summary>
	public List<Track> PlaylistTracks = new List<Track>();

	public string PreviewListId = "";

	public string PreviewListName = "";

	public List<Track> SearchResults = new List<Track>();

	public List<RadioChannel> Radios = new List<RadioChannel>();

	public List<Track> PodcastTracks = new List<Track>();

	/// <summary>The whole lyric sheet, so the panel can list it and not just the current line.</summary>
	public List<LyricLine> LyricRows = new List<LyricLine>();

	/// <summary>The listening room, empty when not in one. Filled by the engine's own room
	/// or mirrored from the helper's state file; the tab only reads it.</summary>
	public RoomView Room = new RoomView();

	/// <summary>本地音乐页：只保存快照，扫描与索引由 Engine 拥有。</summary>
	public string Source = "";

	/// <summary>跟随外部播放器（SMTC）：只读。标题歌手来自 SMTC 会话，不参与队列。</summary>
	public bool SmtcFollow;
	public string SmtcTitle = "";
	public string SmtcArtist = "";
	/// <summary>The album line of the followed song, empty when the player publishes none.</summary>
	public string SmtcAlbum = "";
	public string SmtcNotice = "";
	/// <summary>Plain-language status of SMTC lyric resolution (player-provided / online lookup
	/// off, searching, matched, not found) as a bilingual key; shown on the SMTC card.</summary>
	public string SmtcLyricStatus = "";
	/// <summary>The player's window title (or cleaned AUMID) and what its session can do; the
	/// overlay gates its transport buttons and seek slider on these flags.</summary>
	public string SmtcSource = "";
	public bool SmtcCanToggle;
	public bool SmtcCanPrevious;
	public bool SmtcCanNext;
	public bool SmtcCanSeek;
	/// <summary>Raw thumbnail bytes of the followed song; the overlay decodes them itself.</summary>
	public byte[] SmtcCoverBytes;
	/// <summary>The external player's own state and timeline. Follow stops the plugin player, so
	/// State/Position/Duration above stay idle; the overlay draws from these instead.</summary>
	public string SmtcState = "idle";
	public double SmtcPosition;
	public double SmtcDuration;
	public string LocalNotice = "";
	public bool LocalBusy;
	public bool LocalReady;
	public string LocalFolder = "";
	public string LocalRoot = "";
	public string LocalSerial = "";
	public int LocalFirst = 1;
	public int LocalTotal;
	public string LocalQuery = "";
	public string LocalMode = "tracks";
	public string LocalGroup = "";
	public bool LocalIndexing;
	public bool LocalPlaying;
	public List<LocalTrackView> LocalRows = new List<LocalTrackView>();
	public List<string> LocalFolders = new List<string>();

	/// <summary>播放历史：只保存快照，JSON 由 Engine 拥有。</summary>
	public string ResumeTitle = "";
	public double ResumePos;
	public List<string> RecentRows = new List<string>();
	public List<string> RecentMissing = new List<string>();

	/// <summary>上游 1.3.7 的 UI 协议与队列筛选；ncm_browser.txt 由 Engine 单独推送。</summary>
	public string PlaybackFault = "";
	public string DiagnosticAudio = "";
	public string QueueQuery = "";
	public int QueueMatchCount;
	public int QueueMatchFirst = 1;
	public List<string> QueueHits = new List<string>();
	public string UiProtocol = "";
	public bool UiOpen;
	public string UiRev = "";

	/// <summary>输出设备：偏好、当前、回退与测试音状态。</summary>
	public string AudioPreference = "default";
	public string AudioOutput = "";
	public bool AudioFallback;
	public string AudioTest = "idle";
	public string AudioTestDirection = "";
	public List<string> AudioDeviceRows = new List<string>();
	public string SpatialAudio = "off";

	/// <summary>Mania 谱面目录与运行状态。</summary>
	public string ManiaNotice = "";
	/// <summary>The pasted/active online search text, mirrored back into the search box.</summary>
	public string ManiaQuery = "";
	public string ManiaRun = "";
	public List<string> ManiaRows = new List<string>();
	/// <summary>Sayobot page rows: sid \t title \t artist \t mapper.</summary>
	public List<string> ManiaOnlineRows = new List<string>();
	/// <summary>Read-only view of the mod's current run mode (published from the session).
	/// The plugin cannot change the run mode; a chart start comes from the mod's F7 page.</summary>
	public bool ManiaAuto;
}

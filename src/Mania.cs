using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Hd2Qd.HD2Music;

public sealed class ManiaEntry
{
	public string Id = "";
	public string File = "";
	public string Title = "";
	public string Artist = "";
	public string Difficulty = "";
	public int Keys;
	public int Notes;
	public int LongNotes;
	/// <summary>1 when the .osz actually contains the AudioFilename this chart points at.
	/// Upstream publishes this as the seventh mania_local field; a chart without audio is
	/// listed in F7 but refused by the helper when the player presses it.</summary>
	public int Audio;
}

/// <summary>One prepared note page line: start/end in ms, 1-based lane, hit mask.</summary>
public sealed class ManiaNote
{
	public int Start;
	public int End;
	public int Lane;
	public int Hits;
}

/// <summary>The parsed .osu used both for the catalog row and for prepare_play.</summary>
public sealed class ManiaChart
{
	public string Title = "";
	public string Artist = "";
	public string Difficulty = "";
	public string Audio = "";
	public int Keys;
	public double Od = 5;
	public int AudioFlag;
	public int NoteCount;
	public readonly List<ManiaNote> Notes = new List<ManiaNote>();
	public int LongNotes;
}

/// <summary>The one live run the 1.3.9 mod reads from ncm_mania_run.txt. All nine published
/// fields come from here; the UI never keeps a second copy.</summary>
public sealed class ManiaSession
{
	public string Request = "";
	public string Phase = "";
	public int Serial;
	public int Position = -3001;
	public int Keys;
	public int Pages;
	public int End;
	public double Od = 5;
	public string Folder = "";
	public string Media = "";
	public string Title = "";
	public string Artist = "";
	public string CoverKey = "";
	public string MiniKey = "";
	public string CoverUrl = "";
	public bool Automatic;
	public double Until;
	public object Token;
	/// <summary>Queue playback displaced by this chart run. Engine saves these the moment the
	/// chart takes over StreamPlayer and replays them when the run ends, so leaving a chart does
	/// not leave its audio running under the queue's title (or a silent queue row on screen).</summary>
	public string QueueMedia = "";
	public object QueueToken;
	public double QueuePosition;
	public string QueueState = "";
	/// <summary>True only after the mod's ready command actually handed StreamPlayer to the chart.
	/// During loading/ready (or after a failed start) the queue still owns the player, so teardown
	/// must not Stop() it or park _state; only restore covers and clear the run frame.</summary>
	public bool PlayerOwned;
}

/// <summary>One Sayobot beatmapset as the 1.3.9 F7 online page draws it: sid, title, artist,
/// mapper. The sid is the download key and the first column of mania_result=.</summary>
public sealed class ManiaResult
{
	public string Id = "";
	public string Title = "";
	public string Artist = "";
	public string Creator = "";
}

/// <summary>The 1.3.7 Mania catalog, managed: scan .osz archives in mania_beatmaps/, read the
/// .osu metadata and note counts, and write ncm_mania_run.txt for the game's chart runner.
/// No upstream binary or hit sample is embedded; hit audio is synthesized by the plugin.</summary>
public sealed class ManiaCatalog
{
	// Upstream 1.3.9 Sayobot endpoints and request shape. The search filters are positional:
	// 0=limit, 1=cursor, 2=mode filter (4), 3=UTF-8 query, 5=mania bitmask (8).
	const string SayoApi = "https://api.sayobot.cn";
	const string SayoDownload = "https://txy1.sayobot.cn";
	const int SayoPageSize = 25;
	const int MaxArchive = 128 * 1024 * 1024;
	const int MaxCoverKeys = 8;
	/// <summary>The mod parses at most this many mania_local rows per F7 page.</summary>
	const int MaxLocalRows = 160;

	/// <summary>Offline transport seams for Verify. Null means use the real Sayobot HTTP call.</summary>
	internal static Func<string, int, string> FetchPage = null;
	internal static Func<string, byte[]> FetchOsz = null;
	/// <summary>Verify seam: a throw here proves a PrepareLoading fault cannot latch mania_busy.
	/// Production leaves it null.</summary>
	internal static Action PrepareLoadingFault = null;
	/// <summary>Verify seam: fires after a prepare worker created its session folder so a test can
	/// land Leave at the exact race where the stale worker must clean up and publish nothing.</summary>
	internal static Action PrepareFolderCreated = null;

	readonly string _root;
	/// <summary>Chart folders the F7 scan reads. The plugin's own writable mania_beatmaps is
	/// always first; the upstream helper's Data\mania_beatmaps is an auxiliary candidate only.
	/// RootPath (the run-frame root) and downloads stay untouched by this list.</summary>
	readonly List<string> _scanRoots = new List<string>();

	string _runRoot;
	public readonly List<ManiaEntry> Entries = new List<ManiaEntry>();
	public readonly List<ManiaResult> OnlineResults = new List<ManiaResult>();
	/// <summary>The single source of truth for the F7 run. Engine writes it through the
	/// command parser; only these fields are published to ncm_mania_run.txt.</summary>
	public readonly ManiaSession Session = new ManiaSession();
	/// <summary>One gate for every Session mutation and the ncm_mania_run.txt publish. The prepare
	/// worker and the state loop otherwise race on Serial and on two AtomicWrites of the same file.</summary>
	readonly object _sessionGate = new object();
	public string RootPath => _runRoot;

	public void SetRunRoot(string root)
	{
		if (string.IsNullOrEmpty(root))
		{
			return;
		}
		lock (_gate)
		{
			// Covers are written under the active run root. A real root change invalidates both
			// caches, otherwise CoverUrl still points at an archive in the previous root; a no-op
			// root must not churn them on every SyncActiveRoots pass.
			if (string.Equals(_runRoot, root, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			_runRoot = root;
			_covers.Clear();
			_coverUrls.Clear();
		}
	}
	public string Query = "";
	public string Notice = "";
	public string Selected = "";
	public string RunPhase = "";
	public int Cursor;
	public int Serial;
	public int PasteSerial;
	public string PastedText = "";
	/// <summary>One busy scope per in-flight command. Search, download, scan and prepare can
	/// overlap; a single bool let whichever finished first clear the flag while the other was
	/// still running, so the mod's mania_busy guard could be fooled into a second prepare.</summary>
	readonly object _busyGate = new object();
	int _busyDepth;
	public volatile bool Busy;
	internal void EnterBusy()
	{
		lock (_busyGate)
		{
			_busyDepth++;
			Busy = true;
		}
	}
	internal void ExitBusy()
	{
		lock (_busyGate)
		{
			if (_busyDepth > 0) _busyDepth--;
			Busy = _busyDepth > 0;
		}
	}
	/// <summary>Leave tears the run down: no worker may keep mania_busy latched after it.</summary>
	internal void ClearBusy()
	{
		lock (_busyGate)
		{
			_busyDepth = 0;
			Busy = false;
		}
	}
	readonly Dictionary<string, string> _covers = new Dictionary<string, string>(StringComparer.Ordinal);
	readonly Dictionary<string, string> _coverUrls = new Dictionary<string, string>(StringComparer.Ordinal);

	public string CoverUrl(string id)
	{
		lock (_gate)
		{
			return id != null && _coverUrls.TryGetValue(id, out string url) ? url : "";
		}
	}

	/// <summary>scan and art run on the command worker now, so the state loop can read the
	/// catalog while it is replaced. Scans fill a private list and swap it in under this gate;
	/// readers copy under the same gate and never enumerate a half-rebuilt list.</summary>
	readonly object _gate = new object();

	public ManiaCatalog(string root)
	{
		_root = Path.Combine(root, "mania_beatmaps");
		_runRoot = root;
		_scanRoots.Add(_root);
	}

	/// <summary>Install the existing upstream chart folder alongside the plugin's own root.
	/// The plugin root stays first and is never replaced, so downloads and session folders keep
	/// landing in the writable directory; a vanished candidate is simply not scanned.</summary>
	internal void SetChartRoots(IEnumerable<string> roots)
	{
		var next = new List<string> { _root };
		if (roots != null)
		{
			foreach (string path in roots)
			{
				if (!string.IsNullOrEmpty(path) && Directory.Exists(path)
					&& !next.Any(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)))
				{
					next.Add(path);
				}
			}
		}
		lock (_gate)
		{
			_scanRoots.Clear();
			_scanRoots.AddRange(next);
		}
	}

	public string Folder => _root;

	/// <summary>The F7 "folder" command opens where the charts actually are: the first chart
	/// scan root that exists, which is not necessarily the writable download root.</summary>
	internal string FirstExistingChartRoot()
	{
		lock (_gate)
		{
			return _scanRoots.FirstOrDefault(Directory.Exists);
		}
	}

	public void Scan()
	{
		// Read every .osz into a private list first: the previous rows stay readable for the
		// whole scan and a failed scan keeps the last good catalog instead of blanking it.
		var rows = new List<ManiaEntry>();
		// The upstream folder is an auxiliary candidate: a chart already picked up from the
		// plugin's own (earlier) root must not be published again under a different path-hash
		// id. The .osz name is the chart's sid, so it identifies one physical chart in both roots.
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		string notice;
		try
		{
			Directory.CreateDirectory(_root);
			string[] roots;
			lock (_gate)
			{
				roots = _scanRoots.ToArray();
			}
			foreach (string folder in roots)
			{
				// A root on removable/cloud storage can vanish after SetChartRoots snapshotted it.
				// Skipping it keeps the plugin's own charts in the catalog instead of losing every
				// row to one unmounted auxiliary root.
				if (!Directory.Exists(folder))
				{
					continue;
				}
				try
				{
					foreach (string path in Directory.EnumerateFiles(folder, "*.osz", SearchOption.TopDirectoryOnly)
						.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
					{
						ManiaEntry entry = Read(path);
						if (entry != null && seen.Add(Path.GetFileName(path)))
						{
							rows.Add(entry);
						}
					}
				}
				catch
				{
					// the root was unmounted mid-enumeration: one bad candidate must not blank
					// the rows already collected from the other roots
				}
			}
			notice = rows.Count == 0 ? "本地谱面为空" : "本地谱面 " + rows.Count + " 个";
		}
		catch (Exception error)
		{
			Notice = "谱面扫描失败：" + error.Message;
			return;
		}
		lock (_gate)
		{
			Entries.Clear();
			Entries.AddRange(rows);
		}
		Notice = notice;
	}

	static ManiaEntry Read(string path)
	{
		try
		{
			using (ZipArchive archive = ZipFile.OpenRead(path))
			{
				ZipArchiveEntry osu = archive.Entries.FirstOrDefault(x => x.FullName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase));
				if (osu == null)
				{
					return null;
				}
				string text;
				using (var reader = new StreamReader(osu.Open(), Encoding.UTF8))
				{
					text = reader.ReadToEnd();
				}
				ManiaChart chart = ParseChart(text, false, archive, osu.FullName);
				if (chart == null)
				{
					return null;
				}
				return new ManiaEntry
				{
					Id = Hash(path), File = path, Title = chart.Title, Artist = chart.Artist,
					Difficulty = chart.Difficulty, Keys = chart.Keys, Notes = chart.NoteCount,
					LongNotes = chart.LongNotes, Audio = chart.AudioFlag
				};
			}
		}
		catch
		{
			return null;
		}
	}

	/// <summary>Port of upstream mania_info(..., with_notes): only Mode 3, 1..18 keys, real
	/// hit objects, printable metadata and a bounded OverallDifficulty are playable charts.
	/// The catalog reads only metadata/counts; prepare_play asks for the note mask as well.</summary>
	static ManiaChart ParseChart(string text, bool withNotes, ZipArchive archive, string chartName)
	{
		var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var timing = new List<int[]>();
		var objects = new List<int[]>();
		string section = "";
		foreach (string raw in (text ?? "").Split('\n'))
		{
			string line = raw.TrimEnd('\r').Trim();
			if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
			{
				continue;
			}
			if (line[0] == '[' && line[line.Length - 1] == ']')
			{
				section = line;
				continue;
			}
			if (section == "[General]" || section == "[Metadata]" || section == "[Difficulty]")
			{
				int divider = line.IndexOf(':');
				if (divider > 0)
				{
					fields[section + "/" + line.Substring(0, divider).Trim()] = line.Substring(divider + 1).Trim();
				}
			}
			else if (section == "[HitObjects]")
			{
				string[] parts = line.Split(',');
				if (parts.Length < 5)
				{
					continue;
				}
				int kind, x, at;
				if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out kind)
					|| !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
					|| !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out at))
				{
					continue;
				}
				int end = at;
				if ((kind & 128) != 0 && parts.Length > 5)
				{
					string token = parts[5];
					int colon = token.IndexOf(':');
					if (colon > 0)
					{
						token = token.Substring(0, colon);
					}
					int parsed;
					if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
					{
						end = parsed;
					}
				}
				if (at < 0 || end < at || end > 7200000 || (kind & 129) == 0)
				{
					continue;
				}
				int flags = 0, normal = 0, addition = 0;
				if (withNotes)
				{
					int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out flags);
					flags &= 14;
					string[] samples = parts.Length > 5 ? parts[5].Split(':') : new string[0];
					if ((kind & 128) != 0 && samples.Length > 0)
					{
						samples = samples.Skip(1).ToArray();
					}
					normal = Sample(samples, 0);
					addition = Sample(samples, 1);
				}
				objects.Add(new[] { at, end, x, flags, normal, addition });
			}
			else if (withNotes && section == "[TimingPoints]")
			{
				string[] parts = line.Split(',');
				double at;
				int set;
				if (parts.Length < 4 || parts[3].Length != 1 || parts[3][0] < '0' || parts[3][0] > '3'
					|| !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out at)
					|| !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out set))
				{
					continue;
				}
				timing.Add(new[] { (int)at, set });
			}
		}
		string mode;
		if (!fields.TryGetValue("[General]/Mode", out mode) || mode != "3" || objects.Count == 0)
		{
			return null;
		}
		string rawKeys;
		float keys;
		if (!fields.TryGetValue("[Difficulty]/CircleSize", out rawKeys)
			|| !float.TryParse(rawKeys, NumberStyles.Float, CultureInfo.InvariantCulture, out keys)
			|| keys < 1 || keys > 18)
		{
			return null;
		}
		var chart = new ManiaChart
		{
			Keys = (int)keys,
			Title = Meta(fields, "TitleUnicode", "Title", "未命名谱面"),
			Artist = Meta(fields, "ArtistUnicode", "Artist", ""),
			Difficulty = Meta(fields, "Version", "Version", "默认难度"),
			NoteCount = objects.Count,
			LongNotes = objects.Count(x => x[1] > x[0])
		};
		string audio;
		chart.Audio = (fields.TryGetValue("[General]/AudioFilename", out audio) ? audio : "").Replace('\\', '/');
		string od;
		double parsedOd;
		chart.Od = fields.TryGetValue("[Difficulty]/OverallDifficulty", out od)
			&& double.TryParse(od, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedOd) && !double.IsNaN(parsedOd)
			? Math.Max(0, Math.Min(10, parsedOd)) : 5;
		if (archive != null && chart.Audio.Length > 0)
		{
			string prefix = (chartName ?? "").Replace('\\', '/');
			int slash = prefix.LastIndexOf('/');
			prefix = slash < 0 ? "" : prefix.Substring(0, slash);
			string wanted = ((prefix.Length > 0 ? prefix + "/" : "") + chart.Audio).ToLowerInvariant();
			chart.AudioFlag = archive.Entries.Any(x => !x.FullName.EndsWith("/", StringComparison.Ordinal)
				&& x.FullName.Replace('\\', '/').ToLowerInvariant() == wanted) ? 1 : 0;
		}
		if (withNotes)
		{
			int defaultSet = SampleSet(fields);
			timing.Sort((a, b) => a[0].CompareTo(b[0]));
			var times = timing.Select(x => x[0]).ToList();
			foreach (int[] item in objects)
			{
				int at = item[0], end = item[1], x = item[2], flags = item[3], normal = item[4], addition = item[5];
				int point = -1;
				for (int i = times.Count - 1; i >= 0; i--)
				{
					if (times[i] <= at)
					{
						point = i;
						break;
					}
				}
				int set = point >= 0 ? timing[point][1] : 0;
				if (set == 0)
				{
					set = defaultSet;
				}
				int baseSet = (normal != 0 ? normal : set) - 1;
				int extra = (addition != 0 ? addition : baseSet + 1) - 1;
				int mask = 1 << (baseSet * 4);
				for (int index = 1; index <= 3; index++)
				{
					if ((flags & (1 << index)) != 0)
					{
						mask |= 1 << (extra * 4 + index);
					}
				}
				chart.Notes.Add(new ManiaNote
				{
					Start = at, End = end,
					Lane = Math.Max(1, Math.Min(chart.Keys, x * chart.Keys / 512 + 1)),
					Hits = mask
				});
			}
			chart.Notes.Sort((a, b) => a.Start.CompareTo(b.Start));
		}
		return chart;
	}

	static int Sample(string[] samples, int index)
	{
		if (index >= samples.Length)
		{
			return 0;
		}
		string value = samples[index];
		return value == "1" || value == "2" || value == "3" ? int.Parse(value, CultureInfo.InvariantCulture) : 0;
	}

	static int SampleSet(Dictionary<string, string> fields)
	{
		string value;
		if (!fields.TryGetValue("[General]/SampleSet", out value))
		{
			return 1;
		}
		return value == "Normal" ? 1 : value == "Soft" ? 2 : value == "Drum" ? 3 : 1;
	}

	static string Meta(Dictionary<string, string> fields, string unicodeKey, string plainKey, string fallback)
	{
		string value;
		if (!fields.TryGetValue("[Metadata]/" + unicodeKey, out value) || value.Length == 0)
		{
			fields.TryGetValue("[Metadata]/" + plainKey, out value);
		}
		return string.IsNullOrEmpty(value) ? fallback : Printable(value);
	}

	static string Hash(string path)
	{
		byte[] hash = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
		return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant().Substring(0, 24);
	}

	public IEnumerable<ManiaEntry> Visible()
	{
		ManiaEntry[] snapshot;
		lock (_gate)
		{
			snapshot = Entries.ToArray();
		}
		IEnumerable<ManiaEntry> rows = snapshot;
		if (!string.IsNullOrEmpty(Query))
		{
			rows = rows.Where(x => (x.Title ?? "").IndexOf(Query, StringComparison.OrdinalIgnoreCase) >= 0
				|| (x.Artist ?? "").IndexOf(Query, StringComparison.OrdinalIgnoreCase) >= 0);
		}
		return rows;
	}

	public ManiaEntry Find(string id)
	{
		lock (_gate)
		{
			ManiaEntry exact = Entries.FirstOrDefault(x => x.Id == id);
			if (exact != null)
			{
				return exact;
			}
			// F7 sends a 1-based index into the mania_local rows in the same order as Entries,
			// not the 24-hex id the PC workbench uses. A 24-digit id overflows int, so an exact
			// match above always wins and the index can never hide a real chart.
			if (int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
				&& index >= 1 && index <= Entries.Count)
			{
				return Entries[index - 1];
			}
			return null;
		}
	}

	public void Search(string query)
	{
		// More() is gated the same way: a second in-flight search could otherwise finish first
		// and have its page overwritten by the slow one, with Busy latched until both return.
		if (Busy)
		{
			return;
		}
		Query = query ?? "";
		lock (_gate)
		{
			Cursor = 0;
			OnlineResults.Clear();
		}
		Fetch(Query, 0, false);
	}

	/// <summary>Append the next Sayobot page. A page is only available while the last answer
	/// carried an endid past the cursor; the local catalog is never touched by paging.</summary>
	public void More()
	{
		if (Cursor <= 0 || Busy)
		{
			return;
		}
		Fetch(Query, Cursor, true);
	}

	void Fetch(string query, int cursor, bool more)
	{
		EnterBusy();
		Notice = "正在搜索…";
		try
		{
			string json = FetchPage != null
				? FetchPage(query, cursor)
				: HttpJson.Send(SayoApi + "/beatmaplist?0=" + SayoPageSize.ToString(CultureInfo.InvariantCulture)
					+ "&1=" + cursor.ToString(CultureInfo.InvariantCulture) + "&2=4&3=" + Uri.EscapeDataString(query ?? "")
					+ "&5=8", null, null, "GET", 10);
			ApplyPage(json, cursor, more);
		}
		catch (Exception error)
		{
			Notice = "搜索失败：" + error.Message;
		}
		finally
		{
			ExitBusy();
		}
	}

	void ApplyPage(string json, int cursor, bool more)
	{
		Dictionary<string, object> answer = Util.Obj(Util.Parse(json ?? ""));
		long status = Util.Long(answer, "status", -2);
		if (status == -1)
		{
			Exhausted(more);
			return;
		}
		if (status != 0)
		{
			throw new InvalidDataException("Sayobot search failed");
		}
		var page = new List<ManiaResult>();
		object data = answer.TryGetValue("data", out var rows) ? rows : null;
		foreach (object item in Util.List(data))
		{
			Dictionary<string, object> row = Util.Obj(item);
			long sid = Util.Long(row, "sid", 0);
			long modes = Util.Long(row, "modes", 0);
			if (sid <= 0 || sid >= 1000000000000L || (modes & 8) == 0)
			{
				continue;
			}
			page.Add(new ManiaResult
			{
				Id = sid.ToString(CultureInfo.InvariantCulture),
				Title = Printable(Field(row, "titleU", "title", sid)),
				Artist = Printable(Field(row, "artistU", "artist", "")),
				Creator = Printable(Field(row, "creator", "creator", ""))
			});
			if (page.Count >= SayoPageSize)
			{
				break;
			}
		}
		long end = Util.Long(answer, "endid", 0);
		int next = page.Count > 0 && end > cursor && end <= int.MaxValue ? (int)end : 0;
		if (more && next == 0)
		{
			Exhausted(true);
			return;
		}
		// 1.3.9 resets mania_first on serial change, so publish only the newly fetched page.
		// StateRows snapshots these fields under _gate; swap and serial must move together so a
		// tick cannot pair the new rows with the old serial.
		lock (_gate)
		{
			OnlineResults.Clear();
			OnlineResults.AddRange(page.Take(40));
			Cursor = next;
			Notice = page.Count == 0 ? "没有搜到谱面" : "";
			Serial++;
		}
	}

	/// <summary>Upstream keeps the last page when a "more" page is exhausted and only shows a
	/// notice; a fresh search with no answer clears the page like upstream's empty result.</summary>
	void Exhausted(bool more)
	{
		lock (_gate)
		{
			Cursor = 0;
			if (more)
			{
				Notice = "没有更多谱面";
				return;
			}
			OnlineResults.Clear();
			Notice = "没有搜到谱面";
			Serial++;
		}
	}

	static string Field(Dictionary<string, object> row, string unicodeKey, string plainKey, object fallback)
	{
		string value = Util.Str(row, unicodeKey, "");
		if (string.IsNullOrEmpty(value))
		{
			value = Util.Str(row, plainKey, "");
		}
		return string.IsNullOrEmpty(value) ? (fallback == null ? "" : Convert.ToString(fallback, CultureInfo.InvariantCulture)) : value;
	}

	static string Printable(string value)
	{
		var text = new StringBuilder();
		foreach (char c in (value ?? ""))
		{
			text.Append(c < ' ' || c == '\u007f' ? ' ' : c);
		}
		return text.ToString().Substring(0, Math.Min(100, text.Length));
	}

	/// <summary>Download a searched sid into mania_beatmaps/, validate it, then rescan so the
	/// local catalog (and the F7 local tab) picks it up without a second user action.</summary>
	public void Download(string sid)
	{
		if (Busy || string.IsNullOrEmpty(sid) || !Regex.IsMatch(sid, "^[1-9][0-9]{0,11}$"))
		{
			return;
		}
		EnterBusy();
		Notice = "正在下载谱面…";
		string path = Path.Combine(_root, sid + ".osz");
		string temporary = null;
		try
		{
			Directory.CreateDirectory(_root);
			// Validate with the catalog parser, not just "has a non-empty .osu": a standard-mode
			// chart would be moved in, rejected by Scan and reported as a success, then never
			// retried because the file exists.
			if (!File.Exists(path) || Read(path) == null)
			{
				byte[] data = FetchOsz != null ? FetchOsz(sid) : DownloadBytes(SayoDownload + "/beatmaps/download/novideo/" + sid);
				if (data == null || data.Length == 0 || data.Length > MaxArchive)
				{
					throw new InvalidDataException("archive size out of bounds");
				}
				temporary = path + ".part-" + Guid.NewGuid().ToString("N").Substring(0, 8);
				File.WriteAllBytes(temporary, data);
				if (Read(temporary) == null)
				{
					throw new InvalidDataException("not a Mania beatmap archive");
				}
				if (File.Exists(path))
				{
					File.Delete(path);
				}
				File.Move(temporary, path);
			}
			Scan();
			// Only claim success when the moved archive is actually in the catalog. A scan
			// failure or an auxiliary-root clash must not leave the user with a false "added".
			ManiaEntry saved = Find(Hash(path));
			Notice = saved != null ? "已下载并加入本地谱面" : "下载失败，可重试或打开镜像站";
		}
		catch (Exception)
		{
			Notice = "下载失败，可重试或打开镜像站";
		}
		finally
		{
			if (temporary != null)
			{
				try { File.Delete(temporary); } catch { }
			}
			ExitBusy();
		}
	}

	/// <summary>Upstream's SayobotRedirect: only HTTPS hosts below sayobot.cn may be followed,
	/// with no embedded credentials. Netease API calls in HttpJson keep their own redirect policy.</summary>
	internal static bool AllowedRedirect(string location)
	{
		if (string.IsNullOrWhiteSpace(location) || !Uri.TryCreate(location, UriKind.Absolute, out Uri uri))
		{
			return false;
		}
		if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
			|| !string.IsNullOrEmpty(uri.UserInfo))
		{
			return false;
		}
		string host = uri.Host.ToLowerInvariant();
		return host.Length > ".sayobot.cn".Length && host.EndsWith(".sayobot.cn", StringComparison.Ordinal);
	}

	static bool IsSayoRedirect(HttpWebResponse response)
	{
		int code = (int)response.StatusCode;
		return code >= 300 && code < 400 && !string.IsNullOrEmpty(response.Headers[HttpResponseHeader.Location]);
	}

	static byte[] DownloadBytes(string url)
	{
		Uri uri = new Uri(url);
		for (int hop = 0; hop < 6; hop++)
		{
			var request = (HttpWebRequest)WebRequest.Create(uri);
			if (HttpProxyHelper.TryGet(uri, out WebProxy proxy))
			{
				request.Proxy = proxy;
			}
			request.UserAgent = "HD2-Music-Mania/1";
			request.Timeout = 14000;
			request.ReadWriteTimeout = 14000;
			request.AllowAutoRedirect = false;
			try
			{
				using (WebResponse response = request.GetResponse())
				{
					// AllowAutoRedirect=false makes .NET return the 3xx as a normal response, so
					// the redirect must be read from the response itself; reading its body
					// handed the download a 93-byte "Found. Redirecting to ..." page.
					if (response is HttpWebResponse http && IsSayoRedirect(http))
					{
						string location = http.Headers[HttpResponseHeader.Location];
						if (!AllowedRedirect(location))
						{
							throw new InvalidDataException("unsafe redirect target");
						}
						uri = new Uri(location);
						continue;
					}
					return ReadArchive(response);
				}
			}
			catch (WebException error)
			{
				if (!(error.Response is HttpWebResponse redirected) || !IsSayoRedirect(redirected))
				{
					throw;
				}
				string location = redirected.Headers[HttpResponseHeader.Location];
				if (!AllowedRedirect(location))
				{
					throw new InvalidDataException("unsafe redirect target");
				}
				uri = new Uri(location);
			}
		}
		throw new InvalidDataException("too many redirects");
	}

	static byte[] ReadArchive(WebResponse response)
	{
		long advertised = response.ContentLength;
		if (advertised > MaxArchive)
		{
			throw new InvalidDataException("archive too large");
		}
		using (var target = new MemoryStream())
		{
			byte[] buffer = new byte[128 * 1024];
			int read;
			Stream source = response.GetResponseStream();
			while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
			{
				if (target.Length + read > MaxArchive)
				{
					throw new InvalidDataException("archive too large");
				}
				target.Write(buffer, 0, read);
			}
			return target.ToArray();
		}
	}

	/// <summary>The mod asks for the cover keys of the local cards it is showing. Build the same
	/// texture packet the plugin uses for playlists so show_home can read ncm_mania_art_&lt;id&gt;.dat.</summary>
	public void RequestArt(string ids)
	{
		foreach (string id in (ids ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Take(MaxCoverKeys))
		{
			// Already answered: the state rows publish _covers, so the check and the write go
			// through the gate; the decode itself stays outside it.
			lock (_gate)
			{
				if (_covers.ContainsKey(id))
				{
					continue;
				}
			}
			ManiaEntry entry = Find(id);
			if (entry == null)
			{
				continue;
			}
			try
			{
				byte[] image = Background(entry.File);
				if (image == null)
				{
					continue;
				}
				CoverArt art = CoverService.LoadBytes(image, 96, thumbnail: true);
				if (art.Texture == null || art.Texture.Length < 64)
				{
					continue;
				}
				string key = Encoding.ASCII.GetString(art.Texture, 0, 64);
				if (!Regex.IsMatch(key, "^[0-9a-f]{64}$"))
				{
					continue;
				}
				bool png = image.Length > 8 && image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4e && image[3] == 0x47;
				string imagePath = Path.Combine(Path.GetDirectoryName(_root), "ncm_mania_art_" + id + (png ? ".png" : ".jpg"));
				Util.AtomicWrite(imagePath, image);
				lock (_gate)
				{
					_covers[id] = key;
					_coverUrls[id] = new Uri(imagePath).AbsoluteUri;
				}
				Util.AtomicWrite(Path.Combine(RootPath, "ncm_mania_art_" + id + ".dat"), art.Texture);
			}
			catch (Exception error)
			{
				Util.Log("mania cover " + id + " write failed: " + error.Message);
			}
		}
	}

	static byte[] Background(string archivePath)
	{
		using (ZipArchive archive = ZipFile.OpenRead(archivePath))
		{
			ZipArchiveEntry chart = archive.Entries.FirstOrDefault(x => x.FullName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase));
			if (chart == null)
			{
				return null;
			}
			string text;
			using (var reader = new StreamReader(chart.Open(), Encoding.UTF8))
			{
				text = reader.ReadToEnd();
			}
			Match match = Regex.Match(text, "^\\s*0\\s*,\\s*0\\s*,\\s*\"([^\"\r\n]+)\"", RegexOptions.Multiline);
			if (!match.Success)
			{
				return null;
			}
			string wanted = match.Groups[1].Value.Replace('\\', '/').TrimStart('/');
			ZipArchiveEntry image = archive.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').EndsWith(wanted, StringComparison.OrdinalIgnoreCase) && x.Length > 0);
			if (image == null)
			{
				return null;
			}
			using (var target = new MemoryStream())
			{
				using (Stream source = image.Open())
				{
					source.CopyTo(target);
				}
				return target.ToArray();
			}
		}
	}

	/// <summary>Exactly the rows the 1.3.9 mod parses in module3: flags, local cards, cover keys and
	/// the paged online results. Engine appends these to both ncm_state.txt and ncm_browser.txt.</summary>
	public IEnumerable<string> StateRows()
	{
		// scan/art write these on the command worker; copy them once under the gate so this
		// iterator never enumerates a list that is being rebuilt underneath it.
		ManiaEntry[] local;
		ManiaResult[] online;
		KeyValuePair<string, string>[] covers;
		string notice;
		int cursor;
		int serial;
		lock (_gate)
		{
			local = Entries.Take(MaxLocalRows).ToArray();
			online = OnlineResults.Take(40).ToArray();
			covers = _covers.ToArray();
			// Same gate as ApplyPage/Exhausted: rows, notice, more flag and serial must describe
			// one page, otherwise the mod sees a fresh serial on the previous page's rows.
			notice = Notice;
			cursor = Cursor;
			serial = Serial;
		}
		yield return "mania_notice=" + Util.Clean(notice);
		yield return "mania_busy=" + (Busy ? "1" : "0");
		yield return "mania_more=" + (cursor > 0 ? "1" : "0");
		yield return "mania_serial=" + serial.ToString(CultureInfo.InvariantCulture);
		yield return "mania_pasted_text=" + Util.Clean(PastedText);
		yield return "mania_paste_serial=" + PasteSerial.ToString(CultureInfo.InvariantCulture);
		foreach (ManiaEntry entry in local)
		{
			// module3.lua: mania_local=<title>\t<artist>\t<difficulty>\t<keys>\t<notes>\t<longnotes>\t<audio 0/1>\t<24hex id>
			yield return "mania_local=" + Util.Clean(entry.Title) + "\t" + Util.Clean(entry.Artist)
				+ "\t" + Util.Clean(entry.Difficulty) + "\t" + entry.Keys.ToString(CultureInfo.InvariantCulture)
				+ "\t" + entry.Notes.ToString(CultureInfo.InvariantCulture) + "\t" + entry.LongNotes.ToString(CultureInfo.InvariantCulture)
				+ "\t" + entry.Audio.ToString(CultureInfo.InvariantCulture) + "\t" + entry.Id;
		}
		foreach (KeyValuePair<string, string> cover in covers)
		{
			yield return "mania_art=" + cover.Key + "\t" + cover.Value;
		}
		foreach (ManiaResult row in online)
		{
			yield return "mania_result=" + row.Id + "\t" + Util.Clean(row.Title) + "\t" + Util.Clean(row.Artist) + "\t" + Util.Clean(row.Creator);
		}
	}

	/// <summary>module4.lua parses one positional line. A fresh serial on every publish makes
	/// stale frames ignorable; the folder is a bare mania_session_&lt;hex&gt; basename under Root.</summary>
	public void PublishRun()
	{
		lock (_sessionGate)
		{
			RunPhase = Session.Phase;
			// One gate covers every field read, the serial and the file write: a keep frame from
			// the state loop and a progress frame from the prepare worker can no longer share a
			// serial or collide in AtomicWrite's File.Replace.
			int serial = Session.Serial + 1;
			string od = Session.Od.ToString("0.###", CultureInfo.InvariantCulture);
			string line = Session.Request + " " + Session.Phase + " "
				+ serial.ToString(CultureInfo.InvariantCulture) + " "
				+ Session.Position.ToString(CultureInfo.InvariantCulture) + " "
				+ Session.Keys.ToString(CultureInfo.InvariantCulture) + " "
				+ Session.Pages.ToString(CultureInfo.InvariantCulture) + " "
				+ Session.End.ToString(CultureInfo.InvariantCulture) + " "
				+ Session.Folder + " " + od + "\n";
			try
			{
				Util.AtomicWrite(Path.Combine(RootPath, "ncm_mania_run.txt"), line);
				// The mod only sees a frame that reached disk: a failed write must not burn a
				// serial the next successful frame needs to refresh the 8 s keep deadline.
				Session.Serial = serial;
			}
			catch (Exception error)
			{
				Util.Log("mania run frame write failed: " + error.Message);
			}
		}
	}

	/// <summary>Publish a keep-alive run frame during a long prepare or while the mod pages
	/// through a chart. The mod refreshes run.received only when serial changes and drops the
	/// run after 8 s, so every progress frame MUST advance serial and refresh the keep deadline;
	/// the mod-armed request is never touched. Phase stays in the alive loading/ready set until
	/// the mod's ready command is what actually marks the run playing. This is the single run
	/// frame protocol — all writes still go through PublishRun.</summary>
	public void PublishProgress(string phase, int position)
	{
		lock (_sessionGate)
		{
			Session.Phase = phase;
			Session.Position = position;
			Session.Until = Math.Max(Session.Until, Now() + 8.0);
			PublishRun();
		}
	}

	/// <summary>Upstream publishes a loading frame the moment F7 asks for a chart, before
	/// submitting prepare_play to its pool. The mod can then keep the request alive while a
	/// 128 MB archive is extracted off the state loop. The positional fields are the same as
	/// a run frame with zero keys/pages/end and an empty folder.</summary>
	public void PrepareLoading(string request, bool automatic, object token)
	{
		Action fault = PrepareLoadingFault;
		if (fault != null)
		{
			fault();
		}
		// The mod command carries this token as one space-delimited field of the run line. A
		// malformed value would shift every later field and poison the session until the deadline.
		if (!Regex.IsMatch(request ?? "", "^[0-9]{1,16}$"))
		{
			Notice = "谱面或音频无法读取";
			return;
		}
		lock (_sessionGate)
		{
			Session.Request = request;
			Session.Phase = "loading";
			Session.Position = -3001;
			Session.Keys = 0;
			Session.Pages = 0;
			Session.End = 0;
			Session.Folder = "";
			Session.Media = "";
			Session.Automatic = automatic;
			Session.Token = token;
			Session.QueueMedia = "";
			Session.QueueToken = null;
			Session.QueuePosition = 0;
			Session.QueueState = "";
			// A fresh F7 request is not yet playing chart audio: until ready's Start succeeds the
			// queue still owns StreamPlayer and a teardown must leave it alone.
			Session.PlayerOwned = false;
			Session.Until = Now() + 8.0;
			PublishRun();
		}
	}

	/// <summary>Save the queue slot displaced by the mod's ready handler, but only while that
	/// exact run is still waiting at ready. Engine captures the Player fields and its own _state
	/// before calling this, so no Engine lock is ever taken under _sessionGate.</summary>
	public bool SaveQueueSlot(string request, string media, object token, double position, string state)
	{
		lock (_sessionGate)
		{
			if (Session.Phase != "ready" || !string.Equals(Session.Request, request, StringComparison.Ordinal))
			{
				return false;
			}
			Session.QueueMedia = media;
			Session.QueueToken = token;
			Session.QueuePosition = position;
			Session.QueueState = state;
			return true;
		}
	}

	/// <summary>Complete the ready command only while the same run is still at ready. A Leave or
	/// teardown that landed while Player.Start was blocked owns the result: the late handler may
	/// not write PlayerOwned or publish a "playing" frame over the cleared run. publish runs under
	/// the gate, after the recheck, and mirrors the result through SetPlaying/SetError.</summary>
	public bool FinishReady(string request, bool started, Action<bool> publish)
	{
		lock (_sessionGate)
		{
			if (Session.Phase != "ready" || !string.Equals(Session.Request, request, StringComparison.Ordinal))
			{
				return false;
			}
			Session.PlayerOwned = started;
			if (publish != null)
			{
				publish(started);
			}
			return true;
		}
	}

	/// <summary>A prepare worker holds the live run only while its own request is the armed one and
	/// the phase is still loading. Leave or a newer play command invalidates it: the worker may not
	/// publish another frame, write cover art or mutate the session, and its freshly created folder
	/// must go away with it. Engine's teardown already restored the queue cover by then.</summary>
	bool PrepareStillCurrent(string request, string folder = "")
	{
		bool current;
		lock (_sessionGate)
		{
			current = string.Equals(Session.Request, request, StringComparison.Ordinal) && Session.Phase == "loading";
		}
		if (current)
		{
			return true;
		}
		if (!string.IsNullOrEmpty(folder))
		{
			try { Directory.Delete(folder, true); } catch { }
		}
		return false;
	}

	/// <summary>Publish a loading keep frame only while this exact prepare is still the live run.
	/// The Request/Phase recheck and the Phase write plus PublishRun share one _sessionGate scope:
	/// a Leave (or a newer F7 request) landing after an earlier check can no longer be overwritten
	/// by a stale worker recreating ncm_mania_run.txt or dragging a newer request back to loading.
	/// A stale run discards its folder here just as PrepareStillCurrent does.</summary>
	bool PublishLoadingIfCurrent(string request, string folder = "")
	{
		lock (_sessionGate)
		{
			if (!PrepareStillCurrent(request, folder)) return false;
			Session.Phase = "loading";
			Session.Position = -3001;
			Session.Until = Math.Max(Session.Until, Now() + 8.0);
			PublishRun();
			return true;
		}
	}

	/// <summary>Upstream prepare_play: validate the chart, extract its audio to track.&lt;ext&gt;,
	/// split the note masks into 160-note pages and start with an empty hits file.</summary>
	public bool Prepare(string id, string request, bool automatic, object token)
	{
		// The worker can be overtaken by Leave or a newer play command before it even opens the
		// archive. A stale request must be discarded silently, without touching covers/state rows.
		if (!PrepareStillCurrent(request))
		{
			return false;
		}
		ManiaEntry entry = Find(id);
		if (entry == null)
		{
			Notice = "请选择本地谱面";
			return false;
		}
		if (!Regex.IsMatch(request ?? "", "^[0-9]{1,16}$") || entry.Audio == 0)
		{
			Notice = "谱面或音频无法读取";
			return false;
		}
		// A new run must not inherit the previous chart's art: a chart without a background
		// leaves these empty until a later decode, and a stale key would be published as its art.
		ClearNowPlayingArt();
		try
		{
			using (ZipArchive archive = ZipFile.OpenRead(entry.File))
			{
				ZipArchiveEntry osu = archive.Entries.FirstOrDefault(x => x.FullName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase));
				if (osu == null)
				{
					Notice = "谱面或音频无法读取";
					return false;
				}
				string text;
				using (var reader = new StreamReader(osu.Open(), Encoding.UTF8))
				{
					text = reader.ReadToEnd();
				}
				ManiaChart chart = ParseChart(text, true, null, osu.FullName);
				if (chart == null || chart.Notes.Count == 0 || chart.Notes.Count > 60000)
				{
					Notice = "谱面或音频无法读取";
					return false;
				}
				// Chart read is the first expensive stage; refresh serial before moving on.
				if (!PublishLoadingIfCurrent(request)) return false;
				string suffix = Path.GetExtension(chart.Audio).ToLowerInvariant();
				if (suffix != ".mp3" && suffix != ".ogg" && suffix != ".wav" && suffix != ".flac"
					&& suffix != ".m4a" && suffix != ".opus" && suffix != ".aac")
				{
					Notice = "谱面或音频无法读取";
					return false;
				}
				string prefix = osu.FullName.Replace('\\', '/');
				int slash = prefix.LastIndexOf('/');
				prefix = slash < 0 ? "" : prefix.Substring(0, slash);
				string wanted = ((prefix.Length > 0 ? prefix + "/" : "") + chart.Audio).ToLowerInvariant();
				ZipArchiveEntry sound = archive.Entries.FirstOrDefault(x => !x.FullName.EndsWith("/", StringComparison.Ordinal)
					&& x.FullName.Replace('\\', '/').ToLowerInvariant() == wanted);
				if (sound == null || sound.Length <= 0 || sound.Length > MaxArchive)
				{
					Notice = "谱面或音频无法读取";
					return false;
				}
				string folderName = "mania_session_" + Guid.NewGuid().ToString("N").Substring(0, 8);
				string folder = Path.Combine(RootPath, folderName);
				Directory.CreateDirectory(folder);
				try
				{
					Action race = PrepareFolderCreated;
					if (race != null) race();
					if (!PrepareStillCurrent(request, folder)) return false;
					string media = Path.Combine(folder, "track" + suffix);
					using (Stream source = sound.Open())
					using (Stream target = File.Create(media))
					{
						source.CopyTo(target, 128 * 1024);
					}
					// Audio extracted: another potentially slow stage on a large .osz.
					if (!PublishLoadingIfCurrent(request, folder)) return false;
					// Bracket the page writes so even a 375-page chart keeps the mod's serial fresh.
					if (!PublishLoadingIfCurrent(request, folder)) return false;
					for (int offset = 0; offset < chart.Notes.Count; offset += 160)
					{
						var page = new StringBuilder();
						foreach (ManiaNote note in chart.Notes.Skip(offset).Take(160))
						{
							page.Append(note.Start.ToString(CultureInfo.InvariantCulture)).Append(',')
								.Append(note.End.ToString(CultureInfo.InvariantCulture)).Append(',')
								.Append(note.Lane.ToString(CultureInfo.InvariantCulture)).Append(',')
								.Append(note.Hits.ToString(CultureInfo.InvariantCulture)).Append('\n');
						}
						File.WriteAllText(Path.Combine(folder, (offset / 160 + 1).ToString(CultureInfo.InvariantCulture) + ".txt"),
							page.ToString(), Encoding.ASCII);
					}
					if (!PublishLoadingIfCurrent(request, folder)) return false;
					File.WriteAllText(Path.Combine(folder, "hits.txt"), "", Encoding.ASCII);

					// Cover files and state rows are the last writes; revalidate before either so a
					// worker overtaken by Leave can never paint chart art over the restored queue.
					if (!PrepareStillCurrent(request, folder)) return false;
					RequestArt(id);
					// Decode chart art outside the session gate. Leave during this slow step must
					// not paint a chart cover over the restored queue; the writes move below the
					// final gate check instead.
					string coverKey = "";
					string miniKey = "";
					CoverArt nowPlaying = null;
					try
					{
						byte[] background = Background(entry.File);
						if (background != null && background.Length > 0)
						{
							nowPlaying = CoverService.LoadBytes(background, 160, thumbnail: false);
							if (nowPlaying.Texture != null && nowPlaying.Texture.Length >= 64)
							{
								coverKey = Encoding.ASCII.GetString(nowPlaying.Texture, 0, 64);
								if (nowPlaying.Mini != null && nowPlaying.Mini.Length >= 64)
								{
									miniKey = Encoding.ASCII.GetString(nowPlaying.Mini, 0, 64);
								}
							}
						}
					}
					catch
					{
					}
					// A newer F7 press can land between the check above and these writes. Check and
					// publish under the same gate as PrepareLoading: otherwise this worker rewrites
					// the newer Request back to A and publishes its own ready frame.
					string coverUrl = CoverUrl(id);
					lock (_sessionGate)
					{
						if (!PrepareStillCurrent(request, folder)) return false;
						// A Leave during the decode left this worker stale: only a run that is
						// still current may overwrite the queue's cover files.
						if (nowPlaying != null && nowPlaying.Texture != null && nowPlaying.Texture.Length >= 64)
						{
							try
							{
								Util.AtomicWrite(Path.Combine(RootPath, "ncm_cover_texture.dat"), nowPlaying.Texture);
								if (miniKey.Length > 0)
								{
									Session.MiniKey = miniKey;
									Util.AtomicWrite(Path.Combine(RootPath, "ncm_mini_cover.dat"), nowPlaying.Mini);
								}
							}
							catch
							{
							}
						}
						Session.Request = request;
						Session.Position = -3001;
						Session.Keys = chart.Keys;
						Session.Pages = (chart.Notes.Count + 159) / 160;
						Session.End = chart.Notes.Max(x => x.End);
						Session.Od = chart.Od;
						Session.Folder = folderName;
						Session.Media = media;
						Session.Title = string.IsNullOrEmpty(chart.Title) ? entry.Title : chart.Title;
						Session.Artist = string.IsNullOrEmpty(chart.Artist) ? entry.Artist : chart.Artist;
						Session.CoverKey = coverKey;
						Session.CoverUrl = coverUrl;
						Session.Automatic = automatic;
						Session.Token = token;
						Session.Until = Now() + 8.0;
						Selected = id;
						// Set the phase last: Touch() on the state loop can publish a keep frame at any
						// instant, and a "ready" frame with half-populated chart metadata would make the
						// mod page from an empty folder.
						Session.Phase = "ready";
						PublishRun();
					}
					Notice = automatic ? "自动演奏准备中" : "谱面准备中";
					return true;
				}
				catch
				{
					try { Directory.Delete(folder, true); } catch { }
					Notice = "谱面或音频无法读取";
					return false;
				}
			}
		}
		catch
		{
			Notice = "谱面或音频无法读取";
			return false;
		}
	}

	/// <summary>Drop the chart's now-playing cover keys. Engine calls this when a run ends so a
	/// stale chart key can never be published as the queue's cover; Leave uses the same seam.</summary>
	public void ClearNowPlayingArt()
	{
		lock (_sessionGate)
		{
			Session.CoverKey = "";
			Session.MiniKey = "";
		}
	}

	public void SetPlaying(int position)
	{
		lock (_sessionGate)
		{
			Session.Phase = "playing";
			Session.Position = position;
			Session.Until = Now() + 5.0;
			PublishRun();
		}
	}

	/// <summary>Live frames must not refresh the keep deadline: only the mod's keep command
	/// proves the chart is still on screen.</summary>
	public void PublishPosition(int position)
	{
		lock (_sessionGate)
		{
			Session.Phase = "playing";
			Session.Position = position;
			PublishRun();
		}
	}

	public void SetDone(int position)
	{
		lock (_sessionGate)
		{
			Session.Phase = "done";
			Session.Position = position;
			PublishRun();
		}
	}

	public void SetError()
	{
		lock (_sessionGate)
		{
			Session.Phase = "error";
			PublishRun();
		}
	}

	public void Touch(double until)
	{
		lock (_sessionGate)
		{
			Session.Until = until;
			// The mod's keep command does not bump serial, so mirror it into a run frame: this is
			// what keeps a long page-reading session alive. A stale keep after Leave has no phase
			// and must never resurrect a run file that Leave already deleted.
			if (!string.IsNullOrEmpty(Session.Phase))
			{
				PublishProgress(Session.Phase, Session.Position);
			}
		}
	}

	public bool IsDone() => Session.Phase == "done";

	public bool Replay(string newRequest)
	{
		lock (_sessionGate)
		{
			if (Session.Phase != "done" || !Regex.IsMatch(newRequest ?? "", "^[0-9]{1,16}$") || newRequest == Session.Request)
			{
				return false;
			}
			try
			{
				File.WriteAllText(Path.Combine(RootPath, Session.Folder, "hits.txt"), "", Encoding.ASCII);
			}
			catch
			{
				Session.Phase = "error";
				PublishRun();
				return false;
			}
			Session.Request = newRequest;
			Session.Phase = "ready";
			Session.Position = -3001;
			Session.Until = Now() + 8.0;
			PublishRun();
			return true;
		}
	}

	public void Leave()
	{
		lock (_sessionGate)
		{
			// Keep the live folder name before the Session is cleared: a long chart's folder is
			// already older than the stale threshold, but it is the run being torn down, not garbage.
			string liveFolder = Session.Folder;
			// A prepare can still be running on the worker when leave lands. No in-flight scope may
			// keep mania_busy latched once the run is torn down.
			ClearBusy();
			Session.Phase = "";
			Session.Folder = "";
			Session.Media = "";
			Session.Title = "";
			Session.Artist = "";
			ClearNowPlayingArt();
			Session.CoverUrl = "";
			Session.Token = null;
			Session.Position = -3001;
			// The run is over: do not keep a saved queue slot that a second leave could replay.
			Session.QueueMedia = "";
			Session.QueueToken = null;
			Session.QueuePosition = 0;
			Session.QueueState = "";
			// No chart owns StreamPlayer once the run frame is gone, however Leave was reached.
			Session.PlayerOwned = false;
			RunPhase = "";
			try { File.Delete(Path.Combine(RootPath, "ncm_mania_run.txt")); } catch { }
			try
			{
				// Prepare creates its session folder on the worker while F7 may press leave here.
				// Only genuinely stale folders are ours to remove; a fresh one is that pending run.
				DateTime staleBefore = DateTime.UtcNow.AddMinutes(-1.0);
				foreach (string stale in Directory.GetDirectories(RootPath, "mania_session_*"))
				{
					try
					{
						if (!string.IsNullOrEmpty(liveFolder)
							&& string.Equals(Path.GetFileName(stale), liveFolder, StringComparison.OrdinalIgnoreCase))
						{
							continue;
						}
						if (Directory.GetLastWriteTimeUtc(stale) > staleBefore)
						{
							continue;
						}
						Directory.Delete(stale, true);
					}
					catch
					{
					}
				}
			}
			catch
			{
			}
		}
	}

	static double Now() => (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
}

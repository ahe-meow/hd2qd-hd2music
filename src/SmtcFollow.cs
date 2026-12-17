using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Hd2Qd.HD2Music;

/// <summary>smtc-lyrics.ini beside the helper: which media property carries the lyric and
/// which player (by AppUserModelID substring) to read. Absent or malformed keeps "auto".</summary>
internal sealed class SmtcConfig
{
	public string Field = "auto";
	public string Source = "";

	public static SmtcConfig Parse(string text)
	{
		SmtcConfig config = new SmtcConfig();
		if (string.IsNullOrEmpty(text))
		{
			return config;
		}
		foreach (string raw in text.Split('\n'))
		{
			string line = raw.Trim();
			int equals = line.IndexOf('=');
			if (equals <= 0)
			{
				continue;
			}
			string key = line.Substring(0, equals).Trim();
			string value = line.Substring(equals + 1).Trim();
			if (string.Equals(key, "field", StringComparison.OrdinalIgnoreCase))
			{
				string lower = value.ToLowerInvariant();
				if (lower == "title" || lower == "artist" || lower == "subtitle")
				{
					config.Field = lower;
				}
				else
				{
					config.Field = "auto";
				}
			}
			else if (string.Equals(key, "source", StringComparison.OrdinalIgnoreCase))
			{
				config.Source = value;
			}
		}
		return config;
	}
}

internal sealed class SmtcLyricText
{
	public string Lyric = "";
	public string Next = "";
	public double NextOffsetSeconds;
	// Which media property supplied the lyric (title/artist/subtitle), "" when none. The song
	// key uses this to avoid treating the ever-changing lyric field as song identity.
	public string Field = "";
}

/// <summary>The upstream SMTC reader takes lyric text straight out of the player's own media
/// properties: a "Lyrics:" / "歌词" marker, optionally followed by a "Next Lyrics +Ns:" cue.
/// These patterns are the ones compiled into HD2Music-SMTC.exe, kept byte-for-byte.</summary>
internal static class SmtcLyrics
{
	const string CurrentPattern = @"(^|[·|])[ \t]*(Lyrics?|歌词)([ \t]+[0-9]+(/[0-9]+)?)?[ \t]*[:：]";
	const string NextPattern = @"(^|[\r\n·|])[ \t]*(Next[ \t]+Lyrics?|下一句歌词|下一句)([ \t]+\+([0-9]{1,2}(\.[0-9]{1,3})?)s)?[ \t]*[:：]";

	/// <summary>Song identity for the lyric timeline. Whichever property carries the lyric is
	/// rewritten on every line, so its raw value must not enter the key. Every field contributes
	/// only the text before a marker; a field that is itself a bare lyric line contributes
	/// nothing. Artist plus duration stays the fallback when the title is only a marker.</summary>
	public static string SongKey(string title, string artist, double duration)
	{
		return SongKey(title, artist, "", duration, FromProperties(title, artist, "", "auto"));
	}

	public static string SongKey(string title, string artist, string subtitle, double duration, SmtcLyricText lyric)
	{
		string field = lyric == null ? "" : (lyric.Field ?? "");
		string cleanTitle = Stable(title, string.Equals(field, "title", StringComparison.OrdinalIgnoreCase));
		string cleanArtist = Stable(artist, string.Equals(field, "artist", StringComparison.OrdinalIgnoreCase));
		string cleanSubtitle = Stable(subtitle, string.Equals(field, "subtitle", StringComparison.OrdinalIgnoreCase));
		string primary = cleanTitle.Length > 0 ? cleanTitle
			: (cleanArtist.Length > 0 ? cleanArtist : cleanSubtitle);
		string key = primary + "|" + cleanArtist + "|" + cleanSubtitle;
		if (cleanTitle.Length == 0 && duration > 0.0)
		{
			key += "|" + duration.ToString("0.###", CultureInfo.InvariantCulture);
		}
		return key;
	}

	static string Stable(string value, bool carriesLyric)
	{
		string text = value ?? "";
		Match current = Regex.Match(text, CurrentPattern);
		Match next = Regex.Match(text, NextPattern);
		if (carriesLyric && !current.Success && !next.Success)
		{
			// field=artist holds the raw lyric line: with no marker there is no stable prefix.
			return "";
		}
		int cut = text.Length;
		if (current.Success) cut = Math.Min(cut, current.Index);
		if (next.Success) cut = Math.Min(cut, next.Index);
		return Regex.Replace(text.Substring(0, cut), @"[ \t]+", " ").Trim().TrimEnd(' ', '-', '·', '|', ':');
	}

	public static SmtcLyricText FromProperties(string title, string artist, string subtitle, string field)
	{
		string whole = null;
		if (string.Equals(field, "title", StringComparison.OrdinalIgnoreCase))
		{
			whole = title;
		}
		else if (string.Equals(field, "artist", StringComparison.OrdinalIgnoreCase))
		{
			whole = artist;
		}
		else if (string.Equals(field, "subtitle", StringComparison.OrdinalIgnoreCase))
		{
			whole = subtitle;
		}
		if (whole != null)
		{
			return new SmtcLyricText { Lyric = SingleLine(whole), Field = field.ToLowerInvariant() };
		}
		foreach (KeyValuePair<string, string> candidate in new[]
		{
			new KeyValuePair<string, string>("title", title),
			new KeyValuePair<string, string>("artist", artist),
			new KeyValuePair<string, string>("subtitle", subtitle)
		})
		{
			SmtcLyricText parsed = Marked(candidate.Value);
			if (parsed != null)
			{
				parsed.Field = candidate.Key;
				return parsed;
			}
		}
		return new SmtcLyricText();
	}

	static SmtcLyricText Marked(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		Match current = Regex.Match(text, CurrentPattern);
		Match next = Regex.Match(text, NextPattern);
		// a field may carry only the upcoming line; that still counts as marked text
		if (!current.Success && !next.Success)
		{
			return null;
		}
		SmtcLyricText result = new SmtcLyricText();
		if (next.Success)
		{
			result.Next = SingleLine(text.Substring(next.Index + next.Length));
			double offset;
			if (double.TryParse(next.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out offset))
			{
				result.NextOffsetSeconds = offset;
			}
		}
		if (current.Success)
		{
			int start = current.Index + current.Length;
			int end = next.Success && next.Index >= start ? next.Index : text.Length;
			result.Lyric = SingleLine(text.Substring(start, end - start));
		}
		return result;
	}

	static string SingleLine(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return "";
		}
		string first = text.Split('\n')[0];
		return Regex.Replace(first, @"[ \t]+", " ").Trim();
	}
}

/// <summary>One poll of the external player. No session is a normal state (idle), not an
/// error; Error carries the WinRT failure type so the settings page can say why.</summary>
internal sealed class SmtcSnapshot
{
	public bool HasSession;
	public string Title = "";
	public string Artist = "";
	/// <summary>The album the player publishes, empty when it publishes none; the overlay
	/// collapses the line rather than leaving a gap under the artist.</summary>
	public string Album = "";
	/// <summary>When the opt-in online fallback supplied the timed lines overlaid on this
	/// snapshot, their rows and provider travel with it so 1.5.7 can consume smtc_cue and
	/// lyric_source; native player lyrics leave both empty.</summary>
	public List<LyricLine> OnlineLyricRows;
	public string OnlineLyricSource = "";
	public string State = "idle";
	public string ListId = "smtc-0";
	public double Position;
	public double Duration;
	public int LyricIndex = -1;
	public string Lyric = "";
	public string LyricTranslation = "";
	public string NextLyric = "";
	public string NextTranslation = "";
	public string PreviousLyric = "";
	public string PreviousTranslation = "";
	public double PreviousAt;
	public double NextAt;
	public bool HasPrevious;
	public bool HasNext;
	/// <summary>Start/end of the active line in playback seconds (-1 when unknown): the mod's
	/// SMTC timeline and hover preview read lyric_at / lyric_until like the online rows.</summary>
	public double LyricAt = -1;
	public double LyricUntil = -1;
	/// <summary>True when the player's own media properties carried lyric text (current or
	/// next line). Missing lyrics is the normal case for most external players; only then may
	/// the opt-in online lookup fill the timeline.</summary>
	public bool HasPlayerLyric;
	public string Error = "";

	// Set by Engine after the SMTC thumbnail is decoded into the game's cover files. The raw
	// image bytes live in SmtcSession only; state rows carry keys, never the bitmap itself.
	public bool HasCover;
	public string CoverKey = "";
	public string CoverTextureKey = "";
	public string MiniKey = "";
	public byte[] CoverBytes;

	// What the player says it can do, and which window it is. The overlay gates its buttons
	// and slider on the flags and names the player by Source.
	public bool CanToggle;
	public bool CanPrevious;
	public bool CanNext;
	public bool CanSeek;
	public string Source = "";
}

/// <summary>What the player says it can do, read from playback.Controls on every poll. The
/// overlay greys out what the player cannot do instead of sending commands that would fail.</summary>
internal struct SmtcCapabilities
{
	public bool Toggle;
	public bool Previous;
	public bool Next;
	public bool Seek;

	/// <summary>One read of the player's controls. A player that is closing may answer no
	/// playback info at all; every flag is then false and the overlay disables its controls.</summary>
	public static SmtcCapabilities Read(GlobalSystemMediaTransportControlsSessionPlaybackInfo playback)
	{
		Func<string, bool> probe = SmtcSession.ControlProbe;
		if (probe != null)
		{
			try
			{
				return new SmtcCapabilities
				{
					Toggle = probe("toggle"),
					Previous = probe("previous"),
					Next = probe("next"),
					Seek = probe("seek")
				};
			}
			catch
			{
				return new SmtcCapabilities();
			}
		}
		try
		{
			GlobalSystemMediaTransportControlsSessionPlaybackControls controls = playback?.Controls;
			if (controls == null)
			{
				return new SmtcCapabilities();
			}
			return new SmtcCapabilities
			{
				Toggle = controls.IsPlayPauseToggleEnabled,
				Previous = controls.IsPreviousEnabled,
				Next = controls.IsNextEnabled,
				Seek = controls.IsPlaybackPositionEnabled
			};
		}
		catch
		{
			return new SmtcCapabilities();
		}
	}

	public void ApplyTo(SmtcSnapshot snapshot)
	{
		if (snapshot == null)
		{
			return;
		}
		snapshot.CanToggle = Toggle;
		snapshot.CanPrevious = Previous;
		snapshot.CanNext = Next;
		snapshot.CanSeek = Seek;
	}
}

/// <summary>The line that names the player in the overlay. SMTC reports only an AppUserModelID;
/// the window the user actually sees belongs to the process that ID names. Best effort: a
/// packaged app hides behind a hash suffix and may have no window at all, so the cleaned token
/// stays the answer rather than an empty line.</summary>
internal static class SmtcSource
{
	/// <summary>Verify seam: maps a cleaned AUMID token to a window title, "" when there is
	/// none. Production enumerates processes (WindowTitle); tests inject the title.</summary>
	internal static Func<string, string> WindowTitleSource;

	public static string Describe(string appUserModelId)
	{
		string token = Clean(appUserModelId);
		if (token.Length == 0)
		{
			return "";
		}
		Func<string, string> seam = WindowTitleSource;
		string title = "";
		try
		{
			title = seam != null ? seam(token) : WindowTitle(token);
		}
		catch
		{
			title = "";
		}
		return string.IsNullOrWhiteSpace(title) ? token : title.Trim();
	}

	/// <summary>Strip the packaged-app suffixes: "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"
	/// is a package identity, not a name a user recognizes.</summary>
	static string Clean(string appUserModelId)
	{
		string text = (appUserModelId ?? "").Trim();
		int bang = text.IndexOf('!');
		if (bang >= 0)
		{
			text = text.Substring(0, bang);
		}
		int underscore = text.IndexOf('_');
		if (underscore >= 0)
		{
			text = text.Substring(0, underscore);
		}
		return text.Trim();
	}

	static string WindowTitle(string token)
	{
		// classic players report the executable ("Spotify.exe"); ProcessName omits it
		string name = token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
			? token.Substring(0, token.Length - 4) : token;
		if (name.Length == 0)
		{
			return "";
		}
		Process[] processes;
		try
		{
			processes = Process.GetProcesses();
		}
		catch
		{
			return "";
		}
		try
		{
			foreach (Process process in processes)
			{
				try
				{
					if (string.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase))
					{
						string title = process.MainWindowTitle;
						if (!string.IsNullOrWhiteSpace(title))
						{
							return title;
						}
					}
				}
				catch
				{
					// a process that exited between the snapshot and the read
				}
			}
		}
		finally
		{
			foreach (Process process in processes)
			{
				try
				{
					process.Dispose();
				}
				catch
				{
				}
			}
		}
		return "";
	}
}

/// <summary>Raised when WinRT itself cannot provide a media session manager: the contract is
/// missing or RequestAsync answered null. Not a player error, so the hint says the system
/// cannot do SMTC instead of asking the user to retry.</summary>
internal sealed class SmtcUnsupportedException : Exception
{
	public SmtcUnsupportedException(string message) : base(message)
	{
	}
}

/// <summary>WinRT reports a missing contract several ways: the projected type cannot load, a
/// file the projection needs is absent, its dll is missing, or a member the contract never
/// provided is missing. Those mean "this system cannot follow a media session at all", not "a
/// player failed to answer", and the settings hint has to distinguish the two or the switch
/// claims a fixable read error forever.</summary>
internal static class SmtcErrors
{
	static readonly HashSet<string> TypeOrLoad = new HashSet<string>(StringComparer.Ordinal)
	{
		"SmtcUnsupportedException",
		"TypeLoadException",
		// an old Windows without WinMetadata fails to load the projected type: the type load
		// wraps the FileNotFoundException (or FileLoadException) of the absent file
		"FileNotFoundException",
		"FileLoadException",
		"DllNotFoundException",
		"MissingMemberException",
		"MissingMethodException",
		"MissingFieldException"
	};

	/// <summary>The type that explains the failure. The manager request wraps the real failure in
	/// an InvalidOperationException, and the WinRT projection can nest one more level, so the
	/// innermost name is normally the real one — except when the chain names a missing WinRT
	/// contract: there the innermost is a bare FileNotFoundException, and only the outer
	/// TypeLoadException tells an unsupported system from a player that failed to answer.</summary>
	public static string Describe(Exception error)
	{
		Exception root = error;
		while (root != null && root.InnerException != null)
		{
			root = root.InnerException;
		}
		for (Exception current = error; current != null; current = current.InnerException)
		{
			if (TypeOrLoad.Contains(current.GetType().Name))
			{
				return current.GetType().Name;
			}
		}
		return root == null ? "" : root.GetType().Name;
	}

	public static bool Unsupported(string error)
	{
		return !string.IsNullOrEmpty(error) && TypeOrLoad.Contains(error);
	}
}

/// <summary>The player only reports the line it is on, so the previous line's text has to be
/// remembered here. The mod's 3D pre-set row needs both text and start; a row without text
/// would overwrite the previous line with nothing.</summary>
internal sealed class SmtcLyricTimeline
{
	int _index = -1;
	string _current = "";
	double _currentAt;
	string _previous = "";
	double _previousAt;
	bool _hasPrevious;

	public SmtcSnapshot Advance(string lyric, double position)
	{
		if (string.IsNullOrEmpty(lyric))
		{
			_index = -1;
			_current = "";
			_previous = "";
			_hasPrevious = false;
			return null;
		}
		if (!string.Equals(lyric, _current, StringComparison.Ordinal))
		{
			_previous = _current;
			_previousAt = _currentAt;
			_hasPrevious = _index >= 0 && _current.Length > 0;
			_current = lyric;
			_currentAt = position;
			_index++;
		}
		return new SmtcSnapshot
		{
			LyricIndex = _index,
			Lyric = _current,
			PreviousLyric = _hasPrevious ? _previous : "",
			PreviousAt = _previousAt,
			HasPrevious = _hasPrevious
		};
	}

	public void Reset()
	{
		_index = -1;
		_current = "";
		_currentAt = 0.0;
		_previous = "";
		_previousAt = 0.0;
		_hasPrevious = false;
	}

	public double CurrentStart { get { return _currentAt; } }
}

/// <summary>The rows the mod reads from ncm_state.txt while source=smtc. Deliberately no
/// title/artist/duration/cover: upstream's SMTC reader publishes none either, and the card
/// and cover paths were only ever tested with the online helper's full row set.</summary>
internal static class SmtcStateLines
{
	public static List<string> Build(SmtcSnapshot snapshot, long time)
	{
		bool live = snapshot != null && snapshot.HasSession;
		List<string> rows = new List<string>
		{
			"time=" + time.ToString(CultureInfo.InvariantCulture),
			"source=smtc",
			"state=" + (live ? snapshot.State : "idle"),
			"index=0",
			"list_id=" + (live ? snapshot.ListId : "smtc-0"),
			"seek_serial=0",
			"lyrics_on=1",
			"title=" + Util.Clean(live ? snapshot.Title : ""),
			"artist=" + Util.Clean(live ? snapshot.Artist : ""),
			"smtc_album=" + Util.Clean(live ? snapshot.Album : ""),
			"duration=" + (live ? snapshot.Duration : 0.0).ToString("0.000", CultureInfo.InvariantCulture),
			"pos=" + (snapshot != null ? snapshot.Position : 0.0).ToString("0.000", CultureInfo.InvariantCulture),
			"lyric_index=" + (live ? snapshot.LyricIndex : -1).ToString(CultureInfo.InvariantCulture),
			"lyric=" + Util.Clean(live ? snapshot.Lyric : ""),
			"lyric_translation=" + Util.Clean(live ? snapshot.LyricTranslation : ""),
			"next_lyric=" + Util.Clean(live ? snapshot.NextLyric : ""),
			"next_lyric_translation=" + Util.Clean(live ? snapshot.NextTranslation : ""),
			"world_timing=1"
		};
		if (live && snapshot.HasCover)
		{
			rows.Add("cover_key=" + Util.Clean(snapshot.CoverKey));
			rows.Add("cover_texture_key=" + Util.Clean(snapshot.CoverTextureKey));
			rows.Add("mini_texture_key=" + Util.Clean(snapshot.MiniKey));
		}
		if (live && snapshot.LyricAt >= 0)
		{
			rows.Add("lyric_at=" + snapshot.LyricAt.ToString("0.000", CultureInfo.InvariantCulture));
			if (snapshot.LyricUntil >= 0)
			{
				rows.Add("lyric_until=" + snapshot.LyricUntil.ToString("0.000", CultureInfo.InvariantCulture));
			}
		}
		if (live && snapshot.HasPrevious)
		{
			rows.Add("world_timed=previous\t" + (snapshot.LyricIndex - 1).ToString(CultureInfo.InvariantCulture)
				+ "\t" + snapshot.PreviousAt.ToString("0.000", CultureInfo.InvariantCulture)
				+ "\t" + Util.Clean(snapshot.PreviousLyric) + "\t" + Util.Clean(snapshot.PreviousTranslation));
		}
		if (live && snapshot.HasNext)
		{
			rows.Add("world_timed=next\t" + (snapshot.LyricIndex + 1).ToString(CultureInfo.InvariantCulture)
				+ "\t" + snapshot.NextAt.ToString("0.000", CultureInfo.InvariantCulture)
				+ "\t" + Util.Clean(snapshot.NextLyric) + "\t" + Util.Clean(snapshot.NextTranslation));
		}
		if (live && snapshot.OnlineLyricRows != null && snapshot.OnlineLyricRows.Count > 0
			&& !string.IsNullOrEmpty(snapshot.OnlineLyricSource))
		{
			rows.Add("lyric_source=" + Util.Clean(snapshot.OnlineLyricSource));
			int active = snapshot.LyricIndex;
			if (active >= 0 && active < snapshot.OnlineLyricRows.Count)
			{
				int[] flags = Engine.LyricFastFlags(snapshot.OnlineLyricRows, snapshot.Duration);
				rows.Add("lyric_fast=" + (flags[active] == 0 ? "" : flags[active].ToString(CultureInfo.InvariantCulture)));
				if (active + 1 < snapshot.OnlineLyricRows.Count)
				{
					rows.Add("lyric_next_fast=" + (flags[active + 1] == 0 ? ""
						: flags[active + 1].ToString(CultureInfo.InvariantCulture)));
					rows.Add("lyric_next_until=" + Engine.LyricLineUntil(snapshot.OnlineLyricRows, active + 1, snapshot.Duration)
						.ToString("0.000", CultureInfo.InvariantCulture));
				}
				rows.AddRange(Engine.LyricCueRows(snapshot.OnlineLyricRows, active, snapshot.Duration, "smtc_cue"));
			}
		}
		return rows;
	}
}

/// <summary>Reads the Windows media session (SMTC) of whatever player the user is running.
/// While following, the plugin only reads properties, playback status, the timeline and the
/// transport capabilities; commands reach the external player only through the explicit
/// Toggle/Previous/Next/Seek methods. Every WinRT call is guarded — a machine without the API
/// or a player that vanishes mid-poll must never take the playback thread down.</summary>
internal sealed class SmtcSession
{
	GlobalSystemMediaTransportControlsSessionManager _manager;
	DateTime _nextManagerTry;
	int _listSerial;
	string _lastKey = "";
	readonly SmtcLyricTimeline _timeline = new SmtcLyricTimeline();
	string _error = "";
	SmtcSnapshot _lastGood;
	SmtcConfig _config;
	byte[] _coverBytes;
	string _coverKey = "";
	DateTime _nextCoverTry;
	// the session the last poll read: the transport commands act on it, never on a new pick
	readonly object _gate = new object();
	GlobalSystemMediaTransportControlsSession _session;
	// One transport click at a time: a wedged player answers late, and forwarding every click
	// made during that wait replays all of them at once when it recovers. Seek is not gated:
	// the last position is the useful one, so a drag may supersede an unfinished seek.
	int _transportBusy;

	/// <summary>Verify seam: capability booleans without WinRT. Keys are "toggle", "previous",
	/// "next" and "seek"; production reads playback.Controls instead.</summary>
	internal static Func<string, bool> ControlProbe;

	/// <summary>Verify seam: a transport command without WinRT. When set, Run answers its value
	/// instead of touching the session, so the engine's follow/lock gate is observable even
	/// though a real session only exists after a poll.</summary>
	internal static Func<string, bool> CommandProbe;

	/// <summary>Verify seam: an offline thumbnail source returns the same bytes WinRT would.
	/// Production always reads GlobalSystemMediaTransportControlsSessionMediaProperties.Thumbnail.</summary>
	internal static Func<object, byte[]> ThumbnailSource;

	/// <summary>Copy at most max bytes, with a hard ceiling so a hostile thumbnail cannot allocate
	/// megabytes inside the 200 ms state loop. Returns the truncated prefix when the source is
	/// larger than max (or null when the input is null or max is not positive).</summary>
	internal static byte[] CopyBounded(Stream input, int max)
	{
		if (input == null || max <= 0)
		{
			return null;
		}
		using (MemoryStream output = new MemoryStream())
		{
			byte[] buffer = new byte[8192];
			int read;
			while (output.Length < max
				&& (read = input.Read(buffer, 0, Math.Min(buffer.Length, max - (int)output.Length))) > 0)
			{
				output.Write(buffer, 0, read);
			}
			return output.ToArray();
		}
	}

	/// <summary>The thumbnail is a stream reference, not a path or URL. Open it with a short
	/// deadline and copy a bounded image; any failure means no cover, never a stalled loop.</summary>
	internal static byte[] ReadThumbnail(object properties)
	{
		Func<object, byte[]> seam = ThumbnailSource;
		if (seam != null)
		{
			try
			{
				return seam(properties);
			}
			catch
			{
				return null;
			}
		}
		try
		{
			GlobalSystemMediaTransportControlsSessionMediaProperties media =
				properties as GlobalSystemMediaTransportControlsSessionMediaProperties;
			IRandomAccessStreamReference reference = media?.Thumbnail;
			if (reference == null)
			{
				return null;
			}
			System.Threading.Tasks.Task<IRandomAccessStreamWithContentType> task = reference.OpenReadAsync().AsTask();
			if (!task.Wait(TimeSpan.FromMilliseconds(300.0)))
			{
				return null;
			}
			using (IRandomAccessStream stream = task.Result)
			using (Stream input = stream.AsStreamForRead())
			{
				return CopyBounded(input, 786432);
			}
		}
		catch
		{
			return null;
		}
	}

	/// <summary>The ini describes one follow session, not every 200 ms poll: parse it on the
	/// first poll and re-read only when Engine builds a new SmtcSession (the next enable).</summary>
	internal SmtcConfig ConfigFor(string iniPath)
	{
		return _config ?? (_config = SmtcConfig.Parse(ReadText(iniPath)));
	}

	/// <summary>A player that never fills in its timeline leaves LastUpdatedTime at
	/// DateTimeOffset.MinValue and EndTime at zero. Extrapolating from MinValue adds ~6.4e10
	/// seconds to pos and poisons every world_timed start, so only a real duration is trusted.</summary>
	internal static double TimelinePosition(
		double position, DateTimeOffset lastUpdated, DateTime nowUtc, bool playing, double duration)
	{
		double value = Math.Max(0.0, position);
		if (duration > 0.0)
		{
			if (playing)
			{
				value += Math.Max(0.0, (nowUtc - lastUpdated.UtcDateTime).TotalSeconds);
			}
			value = Math.Min(duration, value);
		}
		return value;
	}

	public SmtcSnapshot Poll(string iniPath)
	{
		SmtcSnapshot snapshot = new SmtcSnapshot();
		try
		{
			PollCore(iniPath, snapshot);
		}
		catch (TimeoutException)
		{
			// a wedged player is not a missing API: keep the last line on screen instead of
			// blanking F7 between the pauses of a slow player
			return _lastGood ?? snapshot;
		}
		catch (Exception error)
		{
			_error = SmtcErrors.Describe(error);
			snapshot.HasSession = false;
			snapshot.State = "idle";
			snapshot.LyricIndex = -1;
			snapshot.Lyric = "";
			snapshot.NextLyric = "";
		}
		snapshot.Error = _error;
		_lastGood = snapshot;
		return snapshot;
	}

	public void Dispose()
	{
		// drop the reader, the cached ini and the last line together; the next follow session
		// builds a new SmtcSession and parses smtc-lyrics.ini again
		_manager = null;
		_config = null;
		_lastGood = null;
		// A follow session teardown must not leave the transport gate latched: a command from the
		// old session that is still pending must not drop every click in the next session.
		Interlocked.Exchange(ref _transportBusy, 0);
		lock (_gate)
		{
			_session = null;
		}
	}

	/// <summary>The overlay's transport commands act on the external player only, through the
	/// session the last poll read. A click that arrives with no session answers false instead
	/// of doing nothing visible; each call waits at most 500 ms so a wedged player cannot stall
	/// the click, and nothing here throws.</summary>
	public bool Toggle()
	{
		return Run("toggle", session => session.TryTogglePlayPauseAsync().AsTask(), true);
	}

	public bool Previous()
	{
		return Run("previous", session => session.TrySkipPreviousAsync().AsTask(), true);
	}

	public bool Next()
	{
		return Run("next", session => session.TrySkipNextAsync().AsTask(), true);
	}

	public bool Seek(double seconds)
	{
		long ticks = (long)(Math.Max(0.0, seconds) * TimeSpan.TicksPerSecond);
		return Run("seek", session => session.TryChangePlaybackPositionAsync(ticks).AsTask(), false);
	}

	bool Run(string name, Func<GlobalSystemMediaTransportControlsSession, System.Threading.Tasks.Task<bool>> command, bool single)
	{
		if (single && Interlocked.CompareExchange(ref _transportBusy, 1, 0) != 0)
		{
			Util.Log("smtc " + name + " dropped: the previous transport command is still in flight");
			return false;
		}
		bool keepBusy = false;
		System.Threading.Tasks.Task<bool> task = null;
		try
		{
			// the probe answers before the session check: with a session installed by Verify, the
			// command must succeed only through the engine's follow/lock gate, not by accident
			Func<string, bool> probe = CommandProbe;
			if (probe != null)
			{
				return probe(name);
			}
			GlobalSystemMediaTransportControlsSession session;
			lock (_gate)
			{
				session = _session;
			}
			if (session == null)
			{
				return false;
			}
			task = command(session);
			if (task == null || !task.Wait(TimeSpan.FromMilliseconds(500.0)))
			{
				// the wait timed out but does not cancel the WinRT operation: keep the gate shut
				// until that task finishes so later clicks cannot double-toggle the player
				keepBusy = single && task != null;
				return false;
			}
			return task.Result;
		}
		catch
		{
			return false;
		}
		finally
		{
			if (single)
			{
				if (keepBusy && task != null)
				{
					// Release as soon as the command completes, but never leave the gate shut for
					// more than 30 s: a WinRT transport task that never finishes would otherwise
					// drop every later click of this session. WhenAny fires once, so the fallback
					// cannot release a newer command's gate after a late completion, and the normal
					// path still opens the gate the instant the first command finishes.
					System.Threading.Tasks.Task.WhenAny(
						task,
						System.Threading.Tasks.Task.Delay(30000))
						.ContinueWith(
							delegate { Interlocked.Exchange(ref _transportBusy, 0); },
							System.Threading.CancellationToken.None,
							System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously,
							System.Threading.Tasks.TaskScheduler.Default);
				}
				else
				{
					// Probe, no session, or a command that already finished: nothing is in flight.
					Interlocked.Exchange(ref _transportBusy, 0);
				}
			}
		}
	}

	void PollCore(string iniPath, SmtcSnapshot snapshot)
	{
		DateTime now = DateTime.UtcNow;
		if (_manager == null)
		{
			if (now < _nextManagerTry)
			{
				snapshot.Error = _error;
				return;
			}
			try
			{
				System.Threading.Tasks.Task<GlobalSystemMediaTransportControlsSessionManager> request =
					GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
				// a wedged media broker must not hold the loop that also refreshes time=; the
				// mod treats a stale time= as disconnected after 25 s
				if (!request.Wait(TimeSpan.FromMilliseconds(800.0)))
				{
					_nextManagerTry = now.AddSeconds(10.0);
					throw new TimeoutException("SMTC manager request");
				}
				_manager = request.Result;
				if (_manager == null)
				{
					// documented: where the contract is missing RequestAsync answers null instead
					// of throwing. Store the backoff before throwing, or Pick would dereference
					// null and re-request the broker on every 200 ms loop tick.
					_nextManagerTry = now.AddSeconds(10.0);
					throw new SmtcUnsupportedException("SMTC manager request returned null");
				}
				_error = "";
			}
			catch (TimeoutException)
			{
				// already backed off; Poll keeps the last good line instead of blanking F7
				throw;
			}
			catch (Exception error)
			{
				_nextManagerTry = now.AddSeconds(10.0);
				throw new InvalidOperationException(error.GetType().Name, error);
			}
		}
		SmtcConfig config = ConfigFor(iniPath);
		GlobalSystemMediaTransportControlsSession session = Pick(_manager, config.Source);
		if (session == null)
		{
			// no session is the normal idle state: the player merely closed, which must not
			// leave an earlier read failure pinned in the settings hint
			_error = "";
			lock (_gate)
			{
				_session = null;
			}
			snapshot.HasSession = false;
			snapshot.State = "idle";
			snapshot.LyricIndex = -1;
			_timeline.Reset();
			_lastKey = "";
			return;
		}
		// the transport commands use the session the last poll read, not a fresh pick
		lock (_gate)
		{
			_session = session;
		}
		System.Threading.Tasks.Task<GlobalSystemMediaTransportControlsSessionMediaProperties> propertiesTask =
			session.TryGetMediaPropertiesAsync().AsTask();
		if (!propertiesTask.Wait(TimeSpan.FromMilliseconds(800.0)))
		{
			// skip this poll; the previous snapshot keeps F7 showing the last known line
			throw new TimeoutException("SMTC media properties");
		}
		GlobalSystemMediaTransportControlsSessionMediaProperties properties = propertiesTask.Result;
		// a session read answered: whatever failed before (a player that was restarting, a
		// broker hiccup) is over, so the hint must stop claiming it cannot read
		_error = "";
		string title = properties?.Title ?? "";
		string artist = properties?.Artist ?? "";
		string album = (properties?.AlbumTitle ?? "").Trim();
		string subtitle = properties?.Subtitle ?? "";
		GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
		string state = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
			? "playing"
			: playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ? "paused" : "idle";
		SmtcCapabilities.Read(playback).ApplyTo(snapshot);
		try
		{
			snapshot.Source = SmtcSource.Describe(session.SourceAppUserModelId);
		}
		catch
		{
			// a session that vanished between the pick and the read names nothing
			snapshot.Source = "";
		}
		double position = 0.0;
		double duration = 0.0;
		try
		{
			GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
			if (timeline != null)
			{
				duration = Math.Max(0.0, timeline.EndTime.TotalSeconds);
				position = TimelinePosition(
					timeline.Position.TotalSeconds, timeline.LastUpdatedTime, now, state == "playing", duration);
			}
		}
		catch
		{
			// some players publish no timeline at all; position 0 still renders
		}
		// Parse first so the key knows which property carried the lyric: use the stable
		// fields only. Resetting the timeline on a new line would drop the previous-line cue
		// and restart lyric_index at 0.
		SmtcLyricText text = SmtcLyrics.FromProperties(title, artist, subtitle, config.Field);
		snapshot.HasPlayerLyric = !string.IsNullOrEmpty(text.Lyric) || !string.IsNullOrEmpty(text.Next);
		string key = SmtcLyrics.SongKey(title, artist, subtitle, duration, text);
		if (!string.Equals(key, _lastKey, StringComparison.Ordinal))
		{
			_lastKey = key;
			_listSerial++;
			_timeline.Reset();
			// a new song must never keep the previous artwork; the next poll may read one
			_coverBytes = null;
			_coverKey = "";
			_nextCoverTry = DateTime.MinValue;
		}
		// Thumbnail is a stream reference: read it at most once per song, with a short retry
		// window for players that publish artwork after the first metadata update.
		if (_coverBytes == null && now >= _nextCoverTry)
		{
			_coverBytes = ReadThumbnail(properties);
			_coverKey = _coverBytes == null ? "" : key;
			_nextCoverTry = _coverBytes == null ? now.AddSeconds(2.0) : DateTime.MaxValue;
		}
		SmtcSnapshot lyric = _timeline.Advance(text.Lyric, position) ?? new SmtcSnapshot { LyricIndex = -1 };
		snapshot.HasSession = true;
		snapshot.Title = title;
		snapshot.Artist = artist;
		snapshot.Album = album;
		snapshot.State = state;
		snapshot.ListId = "smtc-" + _listSerial.ToString(CultureInfo.InvariantCulture);
		snapshot.Position = position;
		snapshot.Duration = duration;
		snapshot.CoverBytes = string.Equals(_coverKey, key, StringComparison.Ordinal) ? _coverBytes : null;
		snapshot.LyricIndex = lyric.LyricIndex;
		snapshot.Lyric = lyric.Lyric;
		snapshot.NextLyric = text.Next;
		snapshot.HasPrevious = lyric.HasPrevious;
		snapshot.PreviousLyric = lyric.PreviousLyric;
		snapshot.PreviousAt = lyric.PreviousAt;
		if (!string.IsNullOrEmpty(text.Next) && text.NextOffsetSeconds > 0.0)
		{
			snapshot.HasNext = true;
			snapshot.NextAt = _timeline.CurrentStart + text.NextOffsetSeconds;
		}
	}

	static GlobalSystemMediaTransportControlsSession Pick(
		GlobalSystemMediaTransportControlsSessionManager manager, string source)
	{
		if (string.IsNullOrEmpty(source))
		{
			return manager.GetCurrentSession();
		}
		foreach (GlobalSystemMediaTransportControlsSession candidate in manager.GetSessions())
		{
			string id = candidate.SourceAppUserModelId ?? "";
			if (id.IndexOf(source, StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return candidate;
			}
		}
		return null;
	}

	static string ReadText(string path)
	{
		try
		{
			return string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)
				? "" : System.IO.File.ReadAllText(path);
		}
		catch
		{
			return "";
		}
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Windows.Media.Control;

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
}

/// <summary>The upstream SMTC reader takes lyric text straight out of the player's own media
/// properties: a "Lyrics:" / "歌词" marker, optionally followed by a "Next Lyrics +Ns:" cue.
/// These patterns are the ones compiled into HD2Music-SMTC.exe, kept byte-for-byte.</summary>
internal static class SmtcLyrics
{
	const string CurrentPattern = @"(^|[·|])[ \t]*(Lyrics?|歌词)([ \t]+[0-9]+(/[0-9]+)?)?[ \t]*[:：]";
	const string NextPattern = @"(^|[\r\n·|])[ \t]*(Next[ \t]+Lyrics?|下一句歌词|下一句)([ \t]+\+([0-9]{1,2}(\.[0-9]{1,3})?)s)?[ \t]*[:：]";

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
			return new SmtcLyricText { Lyric = SingleLine(whole) };
		}
		foreach (string candidate in new[] { title, artist, subtitle })
		{
			SmtcLyricText parsed = Marked(candidate);
			if (parsed != null)
			{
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
	public string State = "idle";
	public string ListId = "smtc-0";
	public double Position;
	public double Duration;
	public int LyricIndex = -1;
	public string Lyric = "";
	public string NextLyric = "";
	public string PreviousLyric = "";
	public double PreviousAt;
	public double NextAt;
	public bool HasPrevious;
	public bool HasNext;
	public string Error = "";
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
			"pos=" + (snapshot != null ? snapshot.Position : 0.0).ToString("0.000", CultureInfo.InvariantCulture),
			"lyric_index=" + (live ? snapshot.LyricIndex : -1).ToString(CultureInfo.InvariantCulture),
			"lyric=" + Util.Clean(live ? snapshot.Lyric : ""),
			"lyric_translation=",
			"next_lyric=" + Util.Clean(live ? snapshot.NextLyric : ""),
			"next_lyric_translation=",
			"world_timing=1"
		};
		if (live && snapshot.HasPrevious)
		{
			rows.Add("world_timed=previous\t" + (snapshot.LyricIndex - 1).ToString(CultureInfo.InvariantCulture)
				+ "\t" + snapshot.PreviousAt.ToString("0.000", CultureInfo.InvariantCulture)
				+ "\t" + Util.Clean(snapshot.PreviousLyric) + "\t");
		}
		if (live && snapshot.HasNext)
		{
			rows.Add("world_timed=next\t" + (snapshot.LyricIndex + 1).ToString(CultureInfo.InvariantCulture)
				+ "\t" + snapshot.NextAt.ToString("0.000", CultureInfo.InvariantCulture)
				+ "\t" + Util.Clean(snapshot.NextLyric) + "\t");
		}
		return rows;
	}
}

/// <summary>Reads the Windows media session (SMTC) of whatever player the user is running.
/// The plugin never controls it: only properties, playback status and the timeline are read,
/// and only while the follow switch is on. Every WinRT call is guarded — a machine without the
/// API or a player that vanishes mid-poll must never take the playback thread down.</summary>
internal sealed class SmtcSession
{
	GlobalSystemMediaTransportControlsSessionManager _manager;
	DateTime _nextManagerTry;
	int _listSerial;
	string _lastKey = "";
	int _lyricIndex = -1;
	string _lastLyric = "";
	double _previousStart = -1;
	double _currentStart;
	string _error = "";

	public SmtcSnapshot Poll(string iniPath)
	{
		SmtcSnapshot snapshot = new SmtcSnapshot();
		try
		{
			PollCore(iniPath, snapshot);
		}
		catch (Exception error)
		{
			_error = error.GetType().Name;
			snapshot.HasSession = false;
			snapshot.State = "idle";
			snapshot.LyricIndex = -1;
			snapshot.Lyric = "";
			snapshot.NextLyric = "";
		}
		snapshot.Error = _error;
		return snapshot;
	}

	public void Dispose()
	{
		_manager = null;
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
				_manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
					.AsTask().GetAwaiter().GetResult();
				_error = "";
			}
			catch (Exception error)
			{
				_nextManagerTry = now.AddSeconds(10.0);
				throw new InvalidOperationException(error.GetType().Name, error);
			}
		}
		SmtcConfig config = SmtcConfig.Parse(ReadText(iniPath));
		GlobalSystemMediaTransportControlsSession session = Pick(_manager, config.Source);
		if (session == null)
		{
			snapshot.HasSession = false;
			snapshot.State = "idle";
			snapshot.LyricIndex = -1;
			_lyricIndex = -1;
			_lastLyric = "";
			_lastKey = "";
			_previousStart = -1;
			return;
		}
		GlobalSystemMediaTransportControlsSessionMediaProperties properties =
			session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
		string title = properties?.Title ?? "";
		string artist = properties?.Artist ?? "";
		string subtitle = properties?.Subtitle ?? "";
		GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
		string state = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
			? "playing"
			: playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ? "paused" : "idle";
		double position = 0.0;
		double duration = 0.0;
		try
		{
			GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
			if (timeline != null)
			{
				duration = Math.Max(0.0, timeline.EndTime.TotalSeconds);
				position = Math.Max(0.0, timeline.Position.TotalSeconds);
				if (state == "playing")
				{
					position += Math.Max(0.0, (now - timeline.LastUpdatedTime.UtcDateTime).TotalSeconds);
				}
				if (duration > 0.0)
				{
					position = Math.Min(duration, position);
				}
			}
		}
		catch
		{
			// some players publish no timeline at all; position 0 still renders
		}
		string key = title + "|" + artist;
		if (!string.Equals(key, _lastKey, StringComparison.Ordinal))
		{
			_lastKey = key;
			_listSerial++;
			_lyricIndex = -1;
			_lastLyric = "";
			_previousStart = -1;
		}
		SmtcLyricText text = SmtcLyrics.FromProperties(title, artist, subtitle, config.Field);
		if (!string.IsNullOrEmpty(text.Lyric))
		{
			if (!string.Equals(text.Lyric, _lastLyric, StringComparison.Ordinal))
			{
				_previousStart = _currentStart;
				_currentStart = position;
				_lyricIndex++;
				_lastLyric = text.Lyric;
			}
		}
		else
		{
			_lyricIndex = -1;
			_lastLyric = "";
			_previousStart = -1;
		}
		snapshot.HasSession = true;
		snapshot.Title = title;
		snapshot.Artist = artist;
		snapshot.State = state;
		snapshot.ListId = "smtc-" + _listSerial.ToString(CultureInfo.InvariantCulture);
		snapshot.Position = position;
		snapshot.Duration = duration;
		snapshot.LyricIndex = _lyricIndex;
		snapshot.Lyric = text.Lyric;
		snapshot.NextLyric = text.Next;
		if (_lyricIndex > 0 && _previousStart >= 0)
		{
			snapshot.HasPrevious = true;
			snapshot.PreviousAt = _previousStart;
		}
		if (!string.IsNullOrEmpty(text.Next) && text.NextOffsetSeconds > 0.0)
		{
			snapshot.HasNext = true;
			snapshot.NextAt = _currentStart + text.NextOffsetSeconds;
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

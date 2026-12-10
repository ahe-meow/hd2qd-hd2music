using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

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

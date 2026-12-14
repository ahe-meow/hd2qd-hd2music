using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>The three counts and the most-played title the 1.5.3 recent-play panel reads from
/// ncm_state.txt. A struct with public fields keeps the snapshot a value copied out of the lock.</summary>
internal struct MusicSnapshot
{
	public int Today;
	public int Year;
	public int Total;
	public string Top;
}

/// <summary>One row per play in ncm_music_stats.json under Util.Root. Rows carry local ticks so
/// today/year are counted in the listener's own calendar, not the stream's UTC timestamp. The
/// file is the only persistence; nothing here touches ncm_state.txt or the mod/helper settings.</summary>
internal static class MusicStats
{
	/// <summary>Test seam; null uses the real %LOCALAPPDATA%\HD2Phone folder.</summary>
	internal static string RootOverride;

	const int Cap = 2000;
	static readonly object Gate = new object();

	// Publish runs on the 200 ms state loop; the file stays the source of truth, but a stat is
	// enough to see that Record (or another process) changed it. Reparse only on change.
	static MusicSnapshot _cached;
	static string _cachedPath;
	static DateTime _cachedStamp;
	static long _cachedLength;
	static bool _cachedValid;

	sealed class PlayEvent
	{
		public string Title;
		public long Ticks;
	}

	static string StatsFile => Path.Combine(RootOverride ?? Util.Root, "ncm_music_stats.json");

	static DateTime Local(DateTime at)
	{
		if (at.Kind == DateTimeKind.Utc)
		{
			return at.ToLocalTime();
		}
		if (at.Kind == DateTimeKind.Unspecified)
		{
			return DateTime.SpecifyKind(at, DateTimeKind.Local);
		}
		return at;
	}

	public static void Record(string id, string title, DateTime at)
	{
		try
		{
			lock (Gate)
			{
				List<PlayEvent> events = Load();
				events.Add(new PlayEvent
				{
					Title = Util.Clean(title),
					Ticks = Local(at).Ticks
				});
				if (events.Count > Cap)
				{
					events.RemoveRange(0, events.Count - Cap);
				}
				Save(events);
			}
		}
		catch
		{
		}
	}

	public static MusicSnapshot Snapshot()
	{
		string path = StatsFile;
		DateTime stamp = DateTime.MinValue;
		long length = -1L;
		try
		{
			if (File.Exists(path))
			{
				var info = new FileInfo(path);
				stamp = info.LastWriteTimeUtc;
				length = info.Length;
			}
		}
		catch
		{
		}
		lock (Gate)
		{
			if (_cachedValid && _cachedPath == path && _cachedStamp == stamp && _cachedLength == length)
			{
				return _cached;
			}
			var result = new MusicSnapshot();
			List<PlayEvent> events = Load();
			DateTime now = DateTime.Now;
			var counts = new Dictionary<string, int>(StringComparer.Ordinal);
			var latest = new Dictionary<string, long>(StringComparer.Ordinal);
			foreach (PlayEvent item in events)
			{
				DateTime at = new DateTime(item.Ticks, DateTimeKind.Local);
				if (at.Date == now.Date)
				{
					result.Today++;
				}
				if (at.Year != now.Year)
				{
					// FormatTop prints "年度常听": the top must be this year's winner, so a
					// prior-year heavy hitter is excluded from counts/latest. Today/Year/Total
					// still describe the whole file and stay unchanged.
					continue;
				}
				result.Year++;
				if (string.IsNullOrEmpty(item.Title))
				{
					continue;
				}
				int count;
				counts.TryGetValue(item.Title, out count);
				counts[item.Title] = count + 1;
				long last;
				latest.TryGetValue(item.Title, out last);
				if (item.Ticks > last)
				{
					latest[item.Title] = item.Ticks;
				}
			}
			result.Total = events.Count;
			int bestCount = 0;
			long bestLast = 0L;
			foreach (KeyValuePair<string, int> pair in counts)
			{
				long last = latest[pair.Key];
				if (pair.Value > bestCount || (pair.Value == bestCount && last > bestLast))
				{
					result.Top = pair.Key;
					bestCount = pair.Value;
					bestLast = last;
				}
			}
			_cached = result;
			_cachedPath = path;
			_cachedStamp = stamp;
			_cachedLength = length;
			_cachedValid = true;
			return result;
		}
	}

	public static string FormatSummary(int today, int year, int total)
	{
		return "今日 " + today.ToString(CultureInfo.InvariantCulture)
			+ " · 本年 " + year.ToString(CultureInfo.InvariantCulture)
			+ " · " + total.ToString(CultureInfo.InvariantCulture) + " 首";
	}

	public static string FormatTop(string title)
	{
		if (string.IsNullOrEmpty(title))
		{
			return "";
		}
		return "年度常听  " + Util.Clean(title);
	}

	static List<PlayEvent> Load()
	{
		var events = new List<PlayEvent>();
		string text;
		try
		{
			string path = StatsFile;
			text = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
		}
		catch
		{
			return events;
		}
		if (string.IsNullOrEmpty(text))
		{
			return events;
		}
		try
		{
			foreach (object row in Util.List(Util.Parse(text)))
			{
				Dictionary<string, object> obj = Util.Obj(row);
				if (obj == null)
				{
					continue;
				}
				long ticks = Util.Long(obj, "ticks", 0L);
				if (ticks <= 0L)
				{
					continue;
				}
				events.Add(new PlayEvent
				{
					Title = Util.Str(obj, "title", ""),
					Ticks = ticks
				});
			}
		}
		catch
		{
		}
		return events;
	}

	static void Save(List<PlayEvent> events)
	{
		try
		{
			var rows = new List<Dictionary<string, object>>(events.Count);
			foreach (PlayEvent item in events)
			{
				rows.Add(new Dictionary<string, object>
				{
					{ "title", item.Title }, { "ticks", item.Ticks }
				});
			}
			Util.AtomicWrite(StatsFile, Util.Serialize(rows));
		}
		catch
		{
		}
	}
}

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

	/// <summary>Test seam for the calendar clock; null uses DateTime.Now.</summary>
	internal static Func<DateTime> NowSource;

	const int Cap = 2000;
	static readonly object Gate = new object();

	// Publish runs on the 200 ms state loop; the file stays the source of truth, but a stat is
	// enough to see that Record (or another process) changed it. Reparse only on change or when
	// the local date/year rolls over, since Today/Year depend on the current calendar.
	static MusicSnapshot _cached;
	static string _cachedPath;
	static DateTime _cachedStamp;
	static long _cachedLength;
	static DateTime _cachedDate;
	static int _cachedYear;
	static bool _cachedValid;

	sealed class PlayEvent
	{
		public string Id = "";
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
					Id = Util.Clean(id),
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
		DateTime now = NowSource != null ? NowSource() : DateTime.Now;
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
			if (_cachedValid && _cachedPath == path && _cachedStamp == stamp && _cachedLength == length
				&& _cachedDate == now.Date && _cachedYear == now.Year)
			{
				return _cached;
			}
			var result = new MusicSnapshot();
			List<PlayEvent> events = Load();
			var counts = new Dictionary<string, int>(StringComparer.Ordinal);
			var latest = new Dictionary<string, long>(StringComparer.Ordinal);
			int total = 0;
			foreach (PlayEvent item in events)
			{
				if (item.Ticks <= 0L || item.Ticks > DateTime.MaxValue.Ticks)
				{
					continue;
				}
				DateTime at;
				try
				{
					at = new DateTime(item.Ticks, DateTimeKind.Local);
				}
				catch
				{
					continue;
				}
				total++;
				if (at.Date == now.Date)
				{
					result.Today++;
				}
				if (at.Year != now.Year)
				{
					// The top is this year's winner, so a prior-year heavy hitter is excluded
					// from counts/latest. Today/Year/Total still describe the whole file and
					// stay unchanged.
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
			result.Total = total;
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
			_cachedDate = now.Date;
			_cachedYear = now.Year;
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
		return Util.Clean(title ?? "");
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
				if (ticks <= 0L || ticks > DateTime.MaxValue.Ticks)
				{
					continue;
				}
				events.Add(new PlayEvent
				{
					Id = Util.Str(obj, "id", ""),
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
					{ "id", item.Id ?? "" }, { "title", item.Title }, { "ticks", item.Ticks }
				});
			}
			Util.AtomicWrite(StatsFile, Util.Serialize(rows));
		}
		catch
		{
		}
	}
}

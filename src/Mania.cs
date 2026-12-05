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

	/// <summary>Offline transport seams for Verify. Null means use the real Sayobot HTTP call.</summary>
	internal static Func<string, int, string> FetchPage = null;
	internal static Func<string, byte[]> FetchOsz = null;

	readonly string _root;
	public readonly List<ManiaEntry> Entries = new List<ManiaEntry>();
	public readonly List<ManiaResult> OnlineResults = new List<ManiaResult>();
	public string Query = "";
	public string Notice = "";
	public string Selected = "";
	public string RunPhase = "";
	public int Cursor;
	public int Serial;
	public int PasteSerial;
	public string PastedText = "";
	public bool Busy;
	readonly Dictionary<string, string> _covers = new Dictionary<string, string>(StringComparer.Ordinal);

	public ManiaCatalog(string root)
	{
		_root = Path.Combine(root, "mania_beatmaps");
	}

	public string Folder => _root;

	public void Scan()
	{
		Entries.Clear();
		try
		{
			Directory.CreateDirectory(_root);
			foreach (string path in Directory.EnumerateFiles(_root, "*.osz", SearchOption.TopDirectoryOnly)
				.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
			{
				ManiaEntry entry = Read(path);
				if (entry != null)
				{
					Entries.Add(entry);
				}
			}
			Notice = Entries.Count == 0 ? "本地谱面为空" : "本地谱面 " + Entries.Count + " 个";		}
		catch (Exception error)
		{
			Notice = "谱面扫描失败：" + error.Message;
		}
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
				string title = Meta(text, "Title");
				string artist = Meta(text, "Artist");
				string version = Meta(text, "Version");
				int keys = 4;
				int.TryParse(Meta(text, "CircleSize"), NumberStyles.Integer, CultureInfo.InvariantCulture, out keys);
				int notes = 0;
				int longs = 0;
				bool objects = false;
				foreach (string line in text.Split('\n'))
				{
					if (line.Trim() == "[HitObjects]")
					{
						objects = true;
						continue;
					}
					if (!objects || line.Length == 0 || line[0] == '[')
					{
						continue;
					}
					notes++;
					if (line.Contains("128") || line.Contains("192"))
					{
						longs++;
					}
				}
				string id = Hash(path);
				return new ManiaEntry
				{
					Id = id, File = path, Title = title, Artist = artist, Difficulty = version,
					Keys = Math.Max(1, Math.Min(18, keys)), Notes = notes, LongNotes = longs
				};
			}
		}
		catch
		{
			return null;
		}
	}

	static string Meta(string text, string key)
	{
		foreach (string line in text.Split('\n'))
		{
			if (line.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))
			{
				return line.Substring(key.Length + 1).Trim();
			}
		}
		return "";
	}

	static string Hash(string path)
	{
		byte[] hash = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
		return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant().Substring(0, 24);
	}

	public IEnumerable<ManiaEntry> Visible()
	{
		IEnumerable<ManiaEntry> rows = Entries;
		if (!string.IsNullOrEmpty(Query))
		{
			rows = rows.Where(x => (x.Title ?? "").IndexOf(Query, StringComparison.OrdinalIgnoreCase) >= 0
				|| (x.Artist ?? "").IndexOf(Query, StringComparison.OrdinalIgnoreCase) >= 0);
		}
		return rows;
	}

	public ManiaEntry Find(string id)
	{
		return Entries.FirstOrDefault(x => x.Id == id);
	}

	public void Search(string query)
	{
		Query = query ?? "";
		Cursor = 0;
		OnlineResults.Clear();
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
		Busy = true;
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
			Busy = false;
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
		OnlineResults.Clear();
		OnlineResults.AddRange(page.Take(40));
		Cursor = next;
		Notice = page.Count == 0 ? "没有搜到谱面" : "";
		Serial++;
	}

	/// <summary>Upstream keeps the last page when a "more" page is exhausted and only shows a
	/// notice; a fresh search with no answer clears the page like upstream's empty result.</summary>
	void Exhausted(bool more)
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
		Busy = true;
		Notice = "正在下载谱面…";
		string path = Path.Combine(_root, sid + ".osz");
		string temporary = null;
		try
		{
			Directory.CreateDirectory(_root);
			if (!File.Exists(path) || !HasChart(path))
			{
				byte[] data = FetchOsz != null ? FetchOsz(sid) : DownloadBytes(SayoDownload + "/beatmaps/download/novideo/" + sid);
				if (data == null || data.Length == 0 || data.Length > MaxArchive)
				{
					throw new InvalidDataException("archive size out of bounds");
				}
				temporary = path + ".part-" + Guid.NewGuid().ToString("N").Substring(0, 8);
				File.WriteAllBytes(temporary, data);
				if (!HasChart(temporary))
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
			Notice = "已下载并加入本地谱面";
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
			Busy = false;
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

	static bool HasChart(string path)
	{
		try
		{
			using (ZipArchive archive = ZipFile.OpenRead(path))
			{
				return archive.Entries.Any(x => x.FullName.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)
					&& !x.FullName.EndsWith("/", StringComparison.Ordinal) && x.Length > 0);
			}
		}
		catch
		{
			return false;
		}
	}

	/// <summary>The mod asks for the cover keys of the local cards it is showing. Build the same
	/// texture packet the plugin uses for playlists so show_home can read ncm_mania_art_&lt;id&gt;.dat.</summary>
	public void RequestArt(string ids)
	{
		foreach (string id in (ids ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Take(MaxCoverKeys))
		{
			if (_covers.ContainsKey(id))
			{
				continue;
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
				_covers[id] = key;
				Util.AtomicWrite(Path.Combine(Path.GetDirectoryName(_root), "ncm_mania_art_" + id + ".dat"), art.Texture);
			}
			catch
			{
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
		yield return "mania_notice=" + Util.Clean(Notice);
		yield return "mania_busy=" + (Busy ? "1" : "0");
		yield return "mania_more=" + (Cursor > 0 ? "1" : "0");
		yield return "mania_serial=" + Serial.ToString(CultureInfo.InvariantCulture);
		yield return "mania_pasted_text=" + Util.Clean(PastedText);
		yield return "mania_paste_serial=" + PasteSerial.ToString(CultureInfo.InvariantCulture);
		yield return "mania_local=" + Util.Clean(RunPhase);
		foreach (ManiaEntry entry in Entries.Take(40))
		{
			yield return "mania_row=" + entry.Id + "\t" + Util.Clean(entry.Title) + "\t" + Util.Clean(entry.Artist)
				+ "\t" + entry.Keys.ToString(CultureInfo.InvariantCulture) + "\t" + entry.Notes.ToString(CultureInfo.InvariantCulture);
		}
		foreach (KeyValuePair<string, string> cover in _covers)
		{
			yield return "mania_art=" + cover.Key + "\t" + cover.Value;
		}
		foreach (ManiaResult row in OnlineResults.Take(40))
		{
			yield return "mania_result=" + row.Id + "\t" + Util.Clean(row.Title) + "\t" + Util.Clean(row.Artist) + "\t" + Util.Clean(row.Creator);
		}
	}

	public void WriteRun(string phase, string entryId, int position, int keys, int pages, bool end, string folder)
	{
		RunPhase = phase;
		Selected = entryId;
		try
		{
			string text = "request=" + (entryId ?? "") + "\n"
				+ "phase=" + phase + "\n"
				+ "serial=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + "\n"
				+ "position=" + position.ToString(CultureInfo.InvariantCulture) + "\n"
				+ "keys=" + keys.ToString(CultureInfo.InvariantCulture) + "\n"
				+ "pages=" + pages.ToString(CultureInfo.InvariantCulture) + "\n"
				+ "end=" + (end ? 1 : 0) + "\n"
				+ "folder=" + (folder ?? "") + "\n";
			Util.AtomicWrite(Path.Combine(Path.GetDirectoryName(_root), "ncm_mania_run.txt"), text);
		}
		catch
		{
		}
	}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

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

/// <summary>The 1.3.7 Mania catalog, managed: scan .osz archives in mania_beatmaps/, read the
/// .osu metadata and note counts, and write ncm_mania_run.txt for the game's chart runner.
/// No upstream binary or hit sample is embedded; hit audio is synthesized by the plugin.</summary>
public sealed class ManiaCatalog
{
	readonly string _root;
	public readonly List<ManiaEntry> Entries = new List<ManiaEntry>();
	public string Query = "";
	public string Notice = "";
	public string Selected = "";
	public string RunPhase = "";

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

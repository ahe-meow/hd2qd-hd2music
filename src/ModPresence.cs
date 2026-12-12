using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Hd2Qd.HD2Music;

/// <summary>The manager's own answer to "is the mod in the library, on, and deployed".
/// Read-only: the plugin never writes the library or the game folder for this.</summary>
internal sealed class ModPresence
{
	internal const string ModGuid = "a637fa9f-91d8-5679-9920-f91ddb963def";

	internal bool Known;
	internal bool InLibrary;
	internal bool Enabled;
	internal bool Deployed;

	internal static ModPresence Read(string home, string gameData)
	{
		ModPresence presence = new ModPresence();
		string raw = Util.ReadText(Path.Combine(home ?? "", "library.json"));
		if (raw == null)
		{
			return presence;
		}
		Dictionary<string, object> library;
		try
		{
			library = Util.Obj(Util.Parse(raw));
		}
		catch
		{
			return presence;
		}
		if (library == null)
		{
			return presence;
		}
		presence.Known = true;
		Dictionary<string, object> mod = Find(library);
		if (mod != null)
		{
			presence.InLibrary = true;
			presence.Enabled = Util.Bool(mod, "enabled");
		}
		presence.Deployed = mod != null && IsDeployed(home, gameData, Util.Str(mod, "path"));
		return presence;
	}

	static Dictionary<string, object> Find(Dictionary<string, object> library)
	{
		List<Dictionary<string, object>> mods = Util.List(library.TryGetValue("mods", out object rows) ? rows : null)
			.Select(Util.Obj)
			.Where(mod => mod != null)
			.ToList();
		List<Dictionary<string, object>> named = mods.Where(IsNamed).ToList();
		// the player may rename the entry; its manifest identity still says which mod it is
		List<Dictionary<string, object>> found = named.Count > 0
			? named
			: mods.Where(mod => HasGuid(Util.Str(mod, "path"))).ToList();
		return found.FirstOrDefault(mod => Util.Bool(mod, "enabled")) ?? found.FirstOrDefault();
	}

	static bool IsNamed(Dictionary<string, object> mod)
	{
		string name = Util.Str(mod, "name", "");
		string path = Util.Str(mod, "path", "");
		return name.IndexOf("HD2 Music", StringComparison.OrdinalIgnoreCase) >= 0
			|| path.IndexOf("HD2 Music", StringComparison.OrdinalIgnoreCase) >= 0;
	}

	static bool HasGuid(string folder)
	{
		if (string.IsNullOrEmpty(folder))
		{
			return false;
		}
		try
		{
			string raw = Util.ReadText(Path.Combine(folder, "manifest.json"));
			Dictionary<string, object> manifest = raw == null ? null : Util.Obj(Util.Parse(raw));
			return string.Equals(Util.Str(manifest, "Guid"), ModGuid, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	static bool IsDeployed(string home, string gameData, string modFolder)
	{
		if (string.IsNullOrEmpty(modFolder))
		{
			return false;
		}
		string data = DataFolder(home, gameData);
		if (string.IsNullOrEmpty(data))
		{
			return false;
		}
		try
		{
			string raw = Util.ReadText(Path.Combine(home ?? "", "deployed.json"));
			Dictionary<string, object> record = raw == null ? null : Util.Obj(Util.Parse(raw));
			Dictionary<string, object> files = record == null ? null
				: Util.Obj(record.TryGetValue("files", out object rows) ? rows : null);
			if (files == null)
			{
				return false;
			}
			foreach (KeyValuePair<string, object> file in files)
			{
				Dictionary<string, object> entry = Util.Obj(file.Value);
				string src = Util.Str(entry, "src");
				if (Under(src, modFolder) && File.Exists(Path.Combine(data, file.Key)))
				{
					return true;
				}
			}
			return false;
		}
		catch
		{
			return false;
		}
	}

	static string DataFolder(string home, string gameData)
	{
		if (!string.IsNullOrEmpty(gameData))
		{
			return gameData;
		}
		try
		{
			string raw = Util.ReadText(Path.Combine(home ?? "", "config.json"));
			Dictionary<string, object> config = raw == null ? null : Util.Obj(Util.Parse(raw));
			string game = Util.Str(config, "game_dir");
			return string.IsNullOrEmpty(game) ? null : Path.Combine(game, "data");
		}
		catch
		{
			return null;
		}
	}

	static bool Under(string src, string folder)
	{
		if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(folder))
		{
			return false;
		}
		string root = folder.Replace('/', '\\').TrimEnd('\\') + "\\";
		return src.Replace('/', '\\').StartsWith(root, StringComparison.OrdinalIgnoreCase);
	}
}

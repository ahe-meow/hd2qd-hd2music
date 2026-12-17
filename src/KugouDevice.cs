using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Hd2Qd.HD2Music;

public sealed class KugouCredentialSlot
{
	public string Token = "";
	public string UserId = "";
	public string T1 = "";
	public string Dfid = "";
	public string Auth = "";
	public string Nickname = "";
}

/// <summary>Kugou device identity and per-platform credentials. The wire `uuid` parameter is
/// the literal "-" (see KugouClient); Uuid here is only the GUID that derives Mid.</summary>
public sealed class KugouDevice
{
	public string Dev = "";
	public string Uuid = "";
	public string Mac = "";
	public string Mid = "";
	public string Webgl = "";
	public KugouCredentialSlot Official = new KugouCredentialSlot();
	public KugouCredentialSlot Lite = new KugouCredentialSlot();

	public KugouCredentialSlot Slot(bool lite)
	{
		return lite ? Lite : Official;
	}

	public static KugouDevice LoadOrCreate(string path)
	{
		KugouDevice device = null;
		try
		{
			if (!string.IsNullOrEmpty(path) && File.Exists(path))
			{
				Dictionary<string, object> root = Util.Obj(Util.Parse(File.ReadAllText(path, Encoding.UTF8)));
				if (root != null)
				{
					device = FromJson(root);
				}
			}
		}
		catch
		{
			device = null;
		}
		if (device == null)
		{
			device = new KugouDevice();
		}
		bool changed = false;
		if (string.IsNullOrEmpty(device.Uuid))
		{
			device.Uuid = KugouCrypto.GenerateGuid();
			changed = true;
		}
		if (string.IsNullOrEmpty(device.Mid))
		{
			device.Mid = KugouCrypto.CalculateMid(device.Uuid);
			changed = true;
		}
		if (string.IsNullOrEmpty(device.Dev))
		{
			device.Dev = KugouCrypto.RandomString(10).ToUpperInvariant();
			changed = true;
		}
		if (string.IsNullOrEmpty(device.Mac))
		{
			device.Mac = "02:00:00:00:00:00";
			changed = true;
		}
		if (string.IsNullOrEmpty(device.Webgl))
		{
			device.Webgl = KugouCrypto.GenerateWebGlHash();
			changed = true;
		}
		if (changed || !File.Exists(path))
		{
			device.Save(path);
		}
		return device;
	}

	static KugouDevice FromJson(Dictionary<string, object> root)
	{
		var device = new KugouDevice
		{
			Dev = Util.Str(root, "dev", ""),
			Uuid = Util.Str(root, "uuid", ""),
			Mac = Util.Str(root, "mac", ""),
			Mid = Util.Str(root, "mid", ""),
			Webgl = Util.Str(root, "webgl", "")
		};
		bool hasOfficial = root.ContainsKey("official");
		ReadSlot(Util.Obj(root.ContainsKey("official") ? root["official"] : null), device.Official);
		ReadSlot(Util.Obj(root.ContainsKey("lite") ? root["lite"] : null), device.Lite);
		if (!hasOfficial)
		{
			device.Official.Dfid = Util.Str(root, "dfid", "");
			device.Official.Auth = Util.Str(root, "auth", "");
			device.Official.Token = Util.Str(root, "token", "");
			device.Official.UserId = Util.Str(root, "userId", "");
			device.Official.T1 = Util.Str(root, "t1", "");
		}
		return device;
	}

	static void ReadSlot(Dictionary<string, object> row, KugouCredentialSlot slot)
	{
		if (row == null)
		{
			return;
		}
		slot.Token = Util.Str(row, "token", "");
		slot.UserId = Util.Str(row, "userId", "");
		slot.T1 = Util.Str(row, "t1", "");
		slot.Dfid = Util.Str(row, "dfid", "");
		slot.Auth = Util.Str(row, "auth", "");
		slot.Nickname = Util.Str(row, "nickname", "");
	}

	public void Save(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return;
		}
		var root = new Dictionary<string, object>
		{
			{ "version", 1 },
			{ "dev", Dev },
			{ "uuid", Uuid },
			{ "mac", Mac },
			{ "mid", Mid },
			{ "webgl", Webgl },
			{ "dfid", Official.Dfid },
			{ "auth", Official.Auth },
			{ "official", SlotJson(Official) },
			{ "lite", SlotJson(Lite) }
		};
		try
		{
			Util.AtomicWrite(path, Util.Serialize(root));
		}
		catch (Exception error)
		{
			Util.Log("kg device save: " + error.Message);
		}
	}

	static Dictionary<string, object> SlotJson(KugouCredentialSlot slot)
	{
		return new Dictionary<string, object>
		{
			{ "token", slot.Token },
			{ "userId", slot.UserId },
			{ "t1", slot.T1 },
			{ "dfid", slot.Dfid },
			{ "auth", slot.Auth },
			{ "nickname", slot.Nickname }
		};
	}
}

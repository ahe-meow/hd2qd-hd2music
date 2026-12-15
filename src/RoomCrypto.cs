using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>The room's identity and the wire format's byte-level rules. Everything here is a
/// direct port of the upstream 1.3.0 <c>ncm_room_signing.py</c> and the serialization half of
/// <c>ncm_together.py</c>: Windows CNG ECDSA P-256, SHA-256, HMAC-SHA256, and Python's
/// <c>json.dumps(ensure_ascii=False, sort_keys=True, separators=(',',':'))</c>. A single byte of
/// drift in the canonical JSON invalidates every signature, so the serializer is written out
/// rather than delegated to a framework that escapes or orders keys differently.</summary>
internal sealed class RoomKey : IDisposable
{
	readonly CngKey _key;
	readonly ECDsaCng _ecdsa;
	readonly byte[] _public;

	RoomKey(CngKey key)
	{
		_key = key;
		_ecdsa = new ECDsaCng(key) { HashAlgorithm = CngAlgorithm.Sha256 };
		_public = key.Export(CngKeyBlobFormat.EccPublicBlob);
		if (_public.Length != 72 || !_public.Take(4).SequenceEqual(Encoding.ASCII.GetBytes("ECS1")))
		{
			throw new CryptographicException("unexpected room public key");
		}
	}

	/// <summary>A new room identity. The export policy matters: a host that wants to reopen the
	/// same room after a restart has to be able to keep its private key under DPAPI.</summary>
	public static RoomKey Create()
	{
		var parameters = new CngKeyCreationParameters
		{
			ExportPolicy = CngExportPolicies.AllowPlaintextExport
		};
		return new RoomKey(CngKey.Create(CngAlgorithm.ECDsaP256, null, parameters));
	}

	public static RoomKey FromPublic(byte[] publicBlob)
	{
		return new RoomKey(CngKey.Import(publicBlob, CngKeyBlobFormat.EccPublicBlob));
	}

	public static RoomKey FromPrivate(byte[] privateBlob)
	{
		return new RoomKey(CngKey.Import(privateBlob, CngKeyBlobFormat.EccPrivateBlob));
	}

	public byte[] PrivateBlob()
	{
		return _key.Export(CngKeyBlobFormat.EccPrivateBlob);
	}

	public byte[] Public => _public;

	public string Identity => RoomHex.Sha256(_public);

	public byte[] Sign(byte[] data)
	{
		return _ecdsa.SignHash(RoomHex.Sha256Bytes(data));
	}

	public static bool Verify(byte[] publicBlob, byte[] signature, byte[] data)
	{
		if (publicBlob == null || publicBlob.Length != 72 || signature == null || signature.Length != 64
			|| !publicBlob.Take(4).SequenceEqual(Encoding.ASCII.GetBytes("ECS1")))
		{
			return false;
		}
		try
		{
			using (RoomKey key = FromPublic(publicBlob))
			{
				return key._ecdsa.VerifyHash(RoomHex.Sha256Bytes(data), signature);
			}
		}
		catch (CryptographicException)
		{
			return false;
		}
	}

	public void Dispose()
	{
		// ECDsaCng owns the CngKey passed to its constructor and releases it here. Disposing
		// _key a second time double-frees the native CNG handle and crashes the process.
		_ecdsa.Dispose();
	}
}

internal static class RoomHex
{
	public static byte[] Sha256Bytes(byte[] data)
	{
		using (var sha = SHA256.Create())
		{
			return sha.ComputeHash(data);
		}
	}

	public static string Sha256(byte[] data)
	{
		return Lower(Sha256Bytes(data));
	}

	public static byte[] Hmac(byte[] key, byte[] data)
	{
		using (var hmac = new HMACSHA256(key))
		{
			return hmac.ComputeHash(data);
		}
	}

	public static string Lower(byte[] data)
	{
		var text = new StringBuilder(data.Length * 2);
		foreach (byte b in data)
		{
			text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
		}
		return text.ToString();
	}

	public static byte[] Bytes(string hex)
	{
		if (hex == null || (hex.Length & 1) != 0)
		{
			return null;
		}
		var result = new byte[hex.Length / 2];
		for (int i = 0; i < result.Length; i++)
		{
			if (!byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.HexNumber,
				CultureInfo.InvariantCulture, out result[i]))
			{
				return null;
			}
		}
		return result;
	}

	public static bool Hex(string text, int min, int max, string pattern = null)
	{
		if (text == null || text.Length < min || text.Length > max)
		{
			return false;
		}
		foreach (char c in text)
		{
			if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
			{
				return false;
			}
		}
		// Anchor inside the group: every call site supplies a bare field pattern (e.g. the
		// song-id pattern), and IsMatch would otherwise accept a valid id as a substring of
		// a leading-zero or otherwise invalid one.
		return pattern == null || System.Text.RegularExpressions.Regex.IsMatch(
			text, @"\A(?:" + pattern + @")\z");
	}

	/// <summary>The same printable-character filter the helper applies before it signs a text
	/// field. Without it a newline pasted into a chat box would change the signed bytes.</summary>
	public static string Text(object value, int limit)
	{
		if (!(value is string text))
		{
			return "";
		}
		var kept = new StringBuilder(text.Length);
		foreach (char c in text)
		{
			UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
			bool other = category == UnicodeCategory.Control || category == UnicodeCategory.Format
				|| category == UnicodeCategory.Surrogate || category == UnicodeCategory.PrivateUse
				|| category == UnicodeCategory.OtherNotAssigned || category == UnicodeCategory.LineSeparator
				|| category == UnicodeCategory.ParagraphSeparator
				|| (category == UnicodeCategory.SpaceSeparator && c != ' ');
			if (!other)
			{
				kept.Append(c);
			}
		}
		string clean = kept.ToString().Trim();
		return clean.Length <= limit ? clean : clean.Substring(0, limit);
	}

	public static string Encode(byte[] bytes)
	{
		return Convert.ToBase64String(bytes);
	}

	public static byte[] DecodeBase64(string text, int expectedLength = -1)
	{
		if (text == null)
		{
			return null;
		}
		try
		{
			byte[] bytes = Convert.FromBase64String(text);
			if (Convert.ToBase64String(bytes) != text || (expectedLength >= 0 && bytes.Length != expectedLength))
			{
				return null;
			}
			return bytes;
		}
		catch (FormatException)
		{
			return null;
		}
	}
}

/// <summary>Canonical JSON, byte for byte identical to the helper's encoder for the shapes the
/// protocol uses (objects, arrays, strings, booleans and integers). Python orders keys by code
/// point; ordinal comparison on the BMP keys used here is the same ordering.</summary>
internal static class RoomJson
{
	public static string Encode(object value)
	{
		var text = new StringBuilder();
		Write(text, value);
		return text.ToString();
	}

	public static byte[] Bytes(object value)
	{
		return new UTF8Encoding(false).GetBytes(Encode(value));
	}

	static void Write(StringBuilder text, object value)
	{
		if (value == null)
		{
			text.Append("null");
		}
		else if (value is string s)
		{
			WriteString(text, s);
		}
		else if (value is bool b)
		{
			text.Append(b ? "true" : "false");
		}
		else if (value is int || value is long || value is short || value is byte)
		{
			text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
		}
		else if (value is double d)
		{
			text.Append(d.ToString("R", CultureInfo.InvariantCulture));
		}
		else if (value is IDictionary<string, object> map)
		{
			text.Append('{');
			bool first = true;
			foreach (string key in map.Keys.OrderBy(k => k, StringComparer.Ordinal))
			{
				if (!first)
				{
					text.Append(',');
				}
				first = false;
				WriteString(text, key);
				text.Append(':');
				Write(text, map[key]);
			}
			text.Append('}');
		}
		else if (value is System.Collections.IEnumerable list)
		{
			text.Append('[');
			bool first = true;
			foreach (object item in list)
			{
				if (!first)
				{
					text.Append(',');
				}
				first = false;
				Write(text, item);
			}
			text.Append(']');
		}
		else
		{
			WriteString(text, Convert.ToString(value, CultureInfo.InvariantCulture));
		}
	}

	static void WriteString(StringBuilder text, string value)
	{
		text.Append('"');
		foreach (char c in value)
		{
			switch (c)
			{
			case '"': text.Append("\\\""); break;
			case '\\': text.Append("\\\\"); break;
			case '\b': text.Append("\\b"); break;
			case '\f': text.Append("\\f"); break;
			case '\n': text.Append("\\n"); break;
			case '\r': text.Append("\\r"); break;
			case '\t': text.Append("\\t"); break;
			default:
				if (c < 0x20)
				{
					text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
				}
				else
				{
					text.Append(c);
				}
				break;
			}
		}
		text.Append('"');
	}

	/// <summary>Parse a packet without turning integer fields into doubles: the protocol's type
	/// checks reject 1700000000000.0, and a silent conversion here would let a forged packet in.</summary>
	public static Dictionary<string, object> Parse(string payload)
	{
		try
		{
			object parsed = Util.Parse(payload);
			return parsed as Dictionary<string, object>;
		}
		catch (Exception)
		{
			// A public-topic message can be arbitrary text; a malformed row is not a listing.
			return null;
		}
	}

	public static bool IsInt(object value)
	{
		return value is int || value is long || value is short || value is byte;
	}

	public static long Long(object value)
	{
		return Convert.ToInt64(value, CultureInfo.InvariantCulture);
	}

	public static bool Bool(object value)
	{
		return value is bool b && b;
	}

	public static string Str(object value)
	{
		return value as string ?? "";
	}
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>Protocol constants, signatures and device identity helpers ported from
/// KuGouMusicApi v1.6.3 (MIT) util/helper.js and util/util.js.</summary>
internal static class KugouCrypto
{
	public const string AppIdStandard = "1005";
	public const string ClientVerStandard = "20489";
	public const string AppIdLite = "3116";
	public const string ClientVerLite = "11440";
	public const string SrcAppId = "2919";

	const string SaltAndroidStandard = "OIlwieks28dk2k092lksi2UIkp";
	const string SaltAndroidLite = "LnT6xpN3khm36zse0QzvmgTZ3waWdRSA";
	const string SaltWeb = "NVPh5oo715z5DIWAeQlhMDsWXXQV4hwt";
	const string SaltRegister = "1014";
	const string SaltSignKeyStandard = "57ae12eb6890223e355ccfcb74edf70d";
	const string SaltSignKeyLite = "185672dd44712f60bb1736df5a377e82";

	const string RandomAlphabet = "1234567890ABCDEFGHIJKLMNOPQRSTUVWXYZ";

	public static string Md5Hex(string text)
	{
		byte[] hash;
		using (MD5 md5 = MD5.Create())
		{
			hash = md5.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
		}
		return Lower(hash);
	}

	public static string Md5Hex(object value)
	{
		if (value is string text)
		{
			return Md5Hex(text);
		}
		return Md5Hex(Util.Serialize(value));
	}

	static string Lower(byte[] data)
	{
		var builder = new StringBuilder(data.Length * 2);
		foreach (byte b in data)
		{
			builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
		}
		return builder.ToString();
	}

	/// <summary>JavaScript string coercion for signature inputs: numbers use invariant culture,
	/// objects and arrays are JSON-serialized.</summary>
	internal static string Format(object value)
	{
		if (value == null)
		{
			return "";
		}
		if (value is string text)
		{
			return text;
		}
		if (value is bool flag)
		{
			return flag ? "true" : "false";
		}
		if (value is IDictionary || (value is IEnumerable && !(value is string)))
		{
			return Util.Serialize(value);
		}
		if (value is IFormattable formattable)
		{
			return formattable.ToString(null, CultureInfo.InvariantCulture);
		}
		return value.ToString();
	}

	public static string SignatureAndroid(Dictionary<string, object> parameters, string body, bool lite)
	{
		string salt = lite ? SaltAndroidLite : SaltAndroidStandard;
		var keys = new List<string>(parameters.Keys);
		keys.Sort(StringComparer.Ordinal);
		var builder = new StringBuilder();
		foreach (string key in keys)
		{
			builder.Append(key).Append('=').Append(Format(parameters[key]));
		}
		return Md5Hex(salt + builder + (body ?? "") + salt);
	}

	public static string SignatureWeb(Dictionary<string, object> parameters, string body)
	{
		var keys = new List<string>(parameters.Keys);
		keys.Sort(StringComparer.Ordinal);
		var builder = new StringBuilder();
		foreach (string key in keys)
		{
			builder.Append(key).Append('=').Append(Format(parameters[key]));
		}
		return Md5Hex(SaltWeb + builder + (body ?? "") + SaltWeb);
	}

	public static string SignatureRegister(Dictionary<string, object> parameters)
	{
		var values = new List<string>();
		foreach (object value in parameters.Values)
		{
			values.Add(Format(value));
		}
		values.Sort(StringComparer.Ordinal);
		return Md5Hex(SaltRegister + string.Concat(values) + SaltRegister);
	}

	public static string SignKey(string hash, string mid, object userId, object appId, bool lite)
	{
		string salt = lite ? SaltSignKeyLite : SaltSignKeyStandard;
		return Md5Hex(Format(hash) + salt + Format(appId) + Format(mid) + Format(userId ?? 0));
	}

	public static string SignParamsKey(object data, object appId, object clientVer, bool lite)
	{
		string salt = lite ? SaltAndroidLite : SaltAndroidStandard;
		return Md5Hex(Format(appId) + salt + Format(clientVer) + Format(data));
	}

	/// <summary>Upstream randomString: alphabet pick with Math.ceil((len - 1) * random). The
	/// random seam exists so Verify can pin a deterministic vector.</summary>
	public static string RandomString(int length, Func<double> random = null)
	{
		var builder = new StringBuilder(length);
		if (random != null)
		{
			for (int i = 0; i < length; i++)
			{
				int index = (int)Math.Ceiling((RandomAlphabet.Length - 1) * random());
				if (index < 0) index = 0;
				if (index >= RandomAlphabet.Length) index = RandomAlphabet.Length - 1;
				builder.Append(RandomAlphabet[index]);
			}
			return builder.ToString();
		}
		byte[] bytes = new byte[length];
		using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
		{
			rng.GetBytes(bytes);
		}
		for (int i = 0; i < length; i++)
		{
			builder.Append(RandomAlphabet[bytes[i] % RandomAlphabet.Length]);
		}
		return builder.ToString();
	}

	public static string GenerateGuid()
	{
		return Guid.NewGuid().ToString();
	}

	public static string CalculateMid(string guid)
	{
		return BigInteger.Parse(Md5Hex(guid), NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
	}

	public static string GenerateWebGlHash()
	{
		byte[] bytes = new byte[8];
		using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
		{
			rng.GetBytes(bytes);
		}
		ulong hi = BitConverter.ToUInt32(bytes, 0) % 0xffffffffUL;
		ulong lo = BitConverter.ToUInt32(bytes, 4) % 0xffffffffUL;
		return ((hi << 32) | lo).ToString(CultureInfo.InvariantCulture);
	}
}

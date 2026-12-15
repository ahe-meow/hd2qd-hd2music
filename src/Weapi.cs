using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Hd2Qd.HD2Music;

internal static class Weapi
{
	public const string Key = "0CoJUm6Qyw8W8jud";

	public const string Iv = "0102030405060708";

	public const int Exponent = 65537;

	public const string ModulusHex = "00e0b509f6259df8642dbc35662901477df22677ec152b5ff68ace615bb7b725152b3ab17a876aea8a5aa76d2e417629ec4ee341f56135fccf695280104e0312ecbda92557c93870114af6c9d05c4f7f0c3685b7a46bee255932575cce10b424d813cfe4875d3e82047b97ddef52741d546b8e289dc6935b3ece0462db0a22b8e7";

	private static readonly BigInteger Modulus = BigInteger.Parse(ModulusHex, NumberStyles.HexNumber);

	public static string AesCbcB64(string text)
	{
		using AesCryptoServiceProvider aesCryptoServiceProvider = new AesCryptoServiceProvider();
		aesCryptoServiceProvider.Key = Encoding.UTF8.GetBytes(Key);
		aesCryptoServiceProvider.IV = Encoding.UTF8.GetBytes(Iv);
		aesCryptoServiceProvider.Mode = CipherMode.CBC;
		aesCryptoServiceProvider.Padding = PaddingMode.PKCS7;
		using ICryptoTransform cryptoTransform = aesCryptoServiceProvider.CreateEncryptor();
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		return Convert.ToBase64String(cryptoTransform.TransformFinalBlock(bytes, 0, bytes.Length));
	}

	private static string EncryptWithSecret(string text, string secret)
	{
		using AesCryptoServiceProvider aesCryptoServiceProvider = new AesCryptoServiceProvider();
		aesCryptoServiceProvider.Key = Encoding.UTF8.GetBytes(secret);
		aesCryptoServiceProvider.IV = Encoding.UTF8.GetBytes(Iv);
		aesCryptoServiceProvider.Mode = CipherMode.CBC;
		aesCryptoServiceProvider.Padding = PaddingMode.PKCS7;
		using ICryptoTransform cryptoTransform = aesCryptoServiceProvider.CreateEncryptor();
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		return Convert.ToBase64String(cryptoTransform.TransformFinalBlock(bytes, 0, bytes.Length));
	}

	public static string Secret()
	{
		const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
		byte[] array = new byte[16];
		using (RNGCryptoServiceProvider rNGCryptoServiceProvider = new RNGCryptoServiceProvider())
		{
			rNGCryptoServiceProvider.GetBytes(array);
		}
		StringBuilder stringBuilder = new StringBuilder(16);
		for (int i = 0; i < 16; i++)
		{
			stringBuilder.Append(alphabet[array[i] % alphabet.Length]);
		}
		return stringBuilder.ToString();
	}

	public static string RsaEncrypt(string secret)
	{
		if (secret == null || secret.Length != 16)
		{
			throw new ArgumentException("secret must be 16 characters");
		}
		byte[] bytes = Encoding.UTF8.GetBytes(secret);
		// BigInteger(byte[]) is little-endian. The upstream helper reads the reversed
		// secret as a big-endian integer, which is exactly the original byte order here.
		BigInteger message = new BigInteger(bytes);
		string hex = BigInteger.ModPow(message, Exponent, Modulus).ToString("x").TrimStart('0');
		if (hex.Length == 0) hex = "0";
		return hex.PadLeft(256, '0');
	}

	// The optional secret is a deterministic seam for Verify: normal callers omit it and
	// still get a fresh random secret, so no production encryption byte changes.
	public static Dictionary<string, string> Params(Dictionary<string, object> payload, string csrf, string secret = null)
	{
		Dictionary<string, object> obj = ((payload == null) ? new Dictionary<string, object>() : new Dictionary<string, object>(payload));
		obj["csrf_token"] = csrf ?? "";
		string text = AesCbcB64(Util.Serialize(obj));
		string effective = secret ?? Secret();
		string value = EncryptWithSecret(text, effective);
		return new Dictionary<string, string>
		{
			{ "params", value },
			{
				"encSecKey",
				RsaEncrypt(effective)
			}
		};
	}

	public static string Path(string path)
	{
		if (path == null)
		{
			return "/weapi/";
		}
		if (path.StartsWith("/api/", StringComparison.Ordinal))
		{
			return "/weapi/" + path.Substring(5);
		}
		if (path.StartsWith("/weapi/", StringComparison.Ordinal))
		{
			return path;
		}
		return "/weapi/" + path.TrimStart('/');
	}
}

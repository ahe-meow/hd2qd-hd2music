using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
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
		if (value is decimal dec)
		{
			// JavaScriptSerializer yields decimal for 1.0; JS String(1.0) is "1".
			return dec.ToString("G29", CultureInfo.InvariantCulture);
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
		// Unsigned: BigInteger.Parse(hex, HexNumber) would read the 32 hex digits as a signed
		// two's-complement value and return a negative mid for half of all GUIDs.
		return BigEndianInteger(HexBytes(Md5Hex(guid))).ToString(CultureInfo.InvariantCulture);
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

	// --- AES helpers (util/crypto.js cryptoAesEncrypt/Decrypt + playlistAesEncrypt/Decrypt) ---

	internal static byte[] AesCbc(bool encrypt, byte[] key, byte[] iv, byte[] data)
	{
		using (AesCryptoServiceProvider aes = new AesCryptoServiceProvider())
		{
			aes.Key = key;
			aes.IV = iv;
			aes.Mode = CipherMode.CBC;
			aes.Padding = PaddingMode.PKCS7;
			using (ICryptoTransform transform = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor())
			{
				return transform.TransformFinalBlock(data, 0, data.Length);
			}
		}
	}

	static byte[] HexBytes(string hex)
	{
		byte[] bytes = new byte[hex.Length / 2];
		for (int i = 0; i < bytes.Length; i++)
		{
			bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
		}
		return bytes;
	}

	static string PlainText(object data)
	{
		return data is string text ? text : Util.Serialize(data);
	}

	/// <summary>cryptoAesEncrypt: AES-256 key is the 32 ASCII chars of md5(key), IV the last 16.</summary>
	public static string CryptoAesEncryptHex(object data, string key)
	{
		string derived = Md5Hex(key);
		byte[] cipher = AesCbc(true, Encoding.UTF8.GetBytes(derived.Substring(0, 32)),
			Encoding.UTF8.GetBytes(derived.Substring(16, 16)), Encoding.UTF8.GetBytes(PlainText(data)));
		return Lower(cipher);
	}

	public static KeyValuePair<string, string> CryptoAesEncryptWithKey(object data, string key = null)
	{
		string effective = key ?? RandomString(16).ToLowerInvariant();
		return new KeyValuePair<string, string>(CryptoAesEncryptHex(data, effective), effective);
	}

	/// <summary>cryptoAesEncrypt with an explicit key/iv pair (login_cellphone.js lite t1/t2).</summary>
	public static string CryptoAesEncryptHexWithIv(string data, string key, string iv)
	{
		byte[] cipher = AesCbc(true, Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(iv), Encoding.UTF8.GetBytes(data ?? ""));
		return Lower(cipher);
	}

	public static string CryptoAesDecryptHex(string hex, string key)
	{
		string derived = Md5Hex(key);
		byte[] plain = AesCbc(false, Encoding.UTF8.GetBytes(derived.Substring(0, 32)),
			Encoding.UTF8.GetBytes(derived.Substring(16, 16)), HexBytes(hex));
		return Encoding.UTF8.GetString(plain);
	}

	/// <summary>playlistAesEncrypt: AES-128 key is md5(key)[0..16], IV md5(key)[16..32], base64.</summary>
	public static string PlaylistAesEncryptB64(object data, string key6)
	{
		string derived = Md5Hex(key6);
		byte[] cipher = AesCbc(true, Encoding.UTF8.GetBytes(derived.Substring(0, 16)),
			Encoding.UTF8.GetBytes(derived.Substring(16, 16)), Encoding.UTF8.GetBytes(PlainText(data)));
		return Convert.ToBase64String(cipher);
	}

	public static string PlaylistAesDecryptB64(string base64, string key6)
	{
		string derived = Md5Hex(key6);
		byte[] plain = AesCbc(false, Encoding.UTF8.GetBytes(derived.Substring(0, 16)),
			Encoding.UTF8.GetBytes(derived.Substring(16, 16)), Convert.FromBase64String(base64));
		return Encoding.UTF8.GetString(plain);
	}

	// --- RSA helpers (util/crypto.js cryptoRSAEncrypt/rsaEncrypt2 + generate_simulate.js OAEP) ---

	const string RsaPublicKeyStandard =
		"MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDIAG7QOELSYoIJvTFJhMpe1s/gbjDJX51HBNnEl5HXqTW6lQ7LC8jr9fWZTwusknp+sVGzwd40MwP6U5yDE27M/X1+UR4tvOGOqp94TJtQ1EPnWGWXngpeIW5GxoQGao1rmYWAu6oi1z9XkChrsUdC6DJE5E221wf/4WLFxwAtRQIDAQAB";
	const string RsaPublicKeyLite =
		"MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDECi0Np2UR87scwrvTr72L6oO01rBbbBPriSDFPxr3Z5syug0O24QyQO8bg27+0+4kBzTBTBOZ/WWU0WryL1JSXRTXLgFVxtzIY41Pe7lPOgsfTCn5kZcvKhYKJesKnnJDNr5/abvTGf+rHG3YRwsCHcQ08/q6ifSioBszvb3QiwIDAQAB";
	const string RsaPublicKeyOaep =
		"MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAoW2+Ylo8ALePSQTP0xBF" +
		"lFmEOHvBD9tS+s7DBlfKEu3RzzvZTaX1JtYbX4+AVUqj6ARz8IM+CKByqGFvbHN/" +
		"W64XxNI+q7z36ajCL3VTJ2W5G9MCJitc6oGbire4NQfhaEq0nC+hxBWQvCbIFflA" +
		"2ItrLUbSU7z1bHA/a+jlQm4OWvY+IKnTryOJTPuT1yNOVjbJ8wBLKy2DgQr9pPqW" +
		"PmEQtGpR5IM9V8Kao6PaSdKYOWGbX3i2+RzIKhvZUxxtJwdVbqPlDPlW9h4/xIBc" +
		"56Lgvr4aIl8nFtwbj4UJVUTFuGrs0tY9H/tXvZ22dUCKuGxW/gW7ZF+gXz6vHtYa" +
		"rQIDAQAB";

	sealed class RsaKey
	{
		public BigInteger Modulus;
		public BigInteger Exponent;
		public int ByteLength;
	}

	static RsaKey _keyStandard;
	static RsaKey _keyLite;
	static RsaKey _keyOaep;
	static readonly object KeyLock = new object();

	static byte[] DerElement(byte[] data, ref int offset, out int tag)
	{
		tag = data[offset++];
		int length = data[offset++];
		if ((length & 0x80) != 0)
		{
			int count = length & 0x7f;
			length = 0;
			for (int i = 0; i < count; i++)
			{
				length = (length << 8) | data[offset++];
			}
		}
		byte[] value = new byte[length];
		Array.Copy(data, offset, value, 0, length);
		offset += length;
		return value;
	}

	static BigInteger BigEndianInteger(byte[] data)
	{
		int start = 0;
		while (start < data.Length - 1 && data[start] == 0)
		{
			start++;
		}
		int length = data.Length - start;
		byte[] little = new byte[length + 1];
		for (int i = 0; i < length; i++)
		{
			little[i] = data[data.Length - 1 - i];
		}
		return new BigInteger(little);
	}

	static byte[] BigEndianBytes(BigInteger value, int length)
	{
		byte[] raw = value.ToByteArray();
		int size = raw.Length;
		while (size > 0 && raw[size - 1] == 0)
		{
			size--;
		}
		byte[] result = new byte[length];
		for (int i = 0; i < size && i < length; i++)
		{
			result[length - 1 - i] = raw[i];
		}
		return result;
	}

	static RsaKey ParseSpki(string base64)
	{
		byte[] der = Convert.FromBase64String(base64);
		int offset = 0;
		byte[] outer = DerElement(der, ref offset, out int tag);
		int inner = 0;
		DerElement(outer, ref inner, out tag); // AlgorithmIdentifier SEQUENCE
		byte[] bitString = DerElement(outer, ref inner, out tag);
		byte[] rsaKey = new byte[bitString.Length - 1];
		Array.Copy(bitString, 1, rsaKey, 0, rsaKey.Length);
		int keyOffset = 0;
		byte[] sequence = DerElement(rsaKey, ref keyOffset, out tag);
		int seqOffset = 0;
		byte[] modulusBytes = DerElement(sequence, ref seqOffset, out tag);
		byte[] exponentBytes = DerElement(sequence, ref seqOffset, out tag);
		return new RsaKey
		{
			Modulus = BigEndianInteger(modulusBytes),
			Exponent = BigEndianInteger(exponentBytes),
			ByteLength = modulusBytes.Length > 0 && modulusBytes[0] == 0 ? modulusBytes.Length - 1 : modulusBytes.Length
		};
	}

	static RsaKey Key(bool lite, bool oaep = false)
	{
		lock (KeyLock)
		{
			if (oaep)
			{
				return _keyOaep ?? (_keyOaep = ParseSpki(RsaPublicKeyOaep));
			}
			if (lite)
			{
				return _keyLite ?? (_keyLite = ParseSpki(RsaPublicKeyLite));
			}
			return _keyStandard ?? (_keyStandard = ParseSpki(RsaPublicKeyStandard));
		}
	}

	static byte[] RawRsa(RsaKey key, byte[] block)
	{
		BigInteger message = BigEndianInteger(block);
		BigInteger cipher = BigInteger.ModPow(message, key.Exponent, key.Modulus);
		return BigEndianBytes(cipher, key.ByteLength);
	}

	/// <summary>cryptoRSAEncrypt: the plaintext is right-padded with zeros to the key size and
	/// raised to e mod n (no PKCS#1 padding).</summary>
	public static string CryptoRsaEncrypt(object data, bool lite)
	{
		RsaKey key = Key(lite);
		byte[] plain = Encoding.UTF8.GetBytes(PlainText(data));
		byte[] block = new byte[key.ByteLength];
		Array.Copy(plain, block, Math.Min(plain.Length, block.Length));
		return Lower(RawRsa(key, block));
	}

	/// <summary>rsaEncrypt2: PKCS#1 v1.5 type 2 block. paddingString is a deterministic test seam.</summary>
	public static string RsaEncrypt2(object data, bool lite, byte[] paddingString = null)
	{
		RsaKey key = Key(lite);
		byte[] message = Encoding.UTF8.GetBytes(PlainText(data));
		int paddingLength = key.ByteLength - 3 - message.Length;
		if (paddingLength < 8)
		{
			throw new ArgumentException("message too long for PKCS#1 v1.5");
		}
		byte[] padding = new byte[paddingLength];
		if (paddingString != null)
		{
			if (paddingString.Length != paddingLength)
			{
				throw new ArgumentException("paddingString length mismatch");
			}
			Array.Copy(paddingString, padding, paddingLength);
		}
		else
		{
			byte[] random = new byte[paddingLength];
			using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
			{
				int filled = 0;
				while (filled < paddingLength)
				{
					rng.GetBytes(random);
					foreach (byte b in random)
					{
						if (b != 0 && filled < paddingLength)
						{
							padding[filled++] = b;
						}
					}
				}
			}
		}
		byte[] block = new byte[key.ByteLength];
		block[0] = 0x00;
		block[1] = 0x02;
		Array.Copy(padding, 0, block, 2, paddingLength);
		block[2 + paddingLength] = 0x00;
		Array.Copy(message, 0, block, 3 + paddingLength, message.Length);
		return Lower(RawRsa(key, block));
	}

	static byte[] Sha256(byte[] data)
	{
		using (SHA256 sha = SHA256.Create())
		{
			return sha.ComputeHash(data);
		}
	}

	static byte[] Mgf1(byte[] seed, int length)
	{
		byte[] output = new byte[length];
		byte[] input = new byte[seed.Length + 4];
		Array.Copy(seed, input, seed.Length);
		int written = 0;
		for (int counter = 0; written < length; counter++)
		{
			input[seed.Length] = (byte)(counter >> 24);
			input[seed.Length + 1] = (byte)(counter >> 16);
			input[seed.Length + 2] = (byte)(counter >> 8);
			input[seed.Length + 3] = (byte)counter;
			byte[] digest = Sha256(input);
			int take = Math.Min(digest.Length, length - written);
			Array.Copy(digest, 0, output, written, take);
			written += take;
		}
		return output;
	}

	/// <summary>RSA-OAEP with SHA-256 and MGF1-SHA-256 on the 2048-bit key from
	/// generate_simulate.js. seed is a deterministic test seam (32 bytes).</summary>
	public static string RsaOaepSha256Base64(byte[] message, byte[] seed = null)
	{
		RsaKey key = Key(false, true);
		const int hashLength = 32;
		int keyLength = key.ByteLength;
		if (message.Length > keyLength - 2 * hashLength - 2)
		{
			throw new ArgumentException("message too long for OAEP");
		}
		byte[] lHash = Sha256(new byte[0]);
		byte[] db = new byte[keyLength - hashLength - 1];
		Array.Copy(lHash, 0, db, 0, hashLength);
		int psEnd = keyLength - hashLength - 1 - message.Length - 1;
		db[psEnd] = 0x01;
		Array.Copy(message, 0, db, psEnd + 1, message.Length);
		if (seed == null)
		{
			seed = new byte[hashLength];
			using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
			{
				rng.GetBytes(seed);
			}
		}
		if (seed.Length != hashLength)
		{
			throw new ArgumentException("seed must be 32 bytes");
		}
		byte[] dbMask = Mgf1(seed, db.Length);
		byte[] maskedDb = new byte[db.Length];
		for (int i = 0; i < db.Length; i++)
		{
			maskedDb[i] = (byte)(db[i] ^ dbMask[i]);
		}
		byte[] seedMask = Mgf1(maskedDb, hashLength);
		byte[] maskedSeed = new byte[hashLength];
		for (int i = 0; i < hashLength; i++)
		{
			maskedSeed[i] = (byte)(seed[i] ^ seedMask[i]);
		}
		byte[] em = new byte[keyLength];
		em[0] = 0x00;
		Array.Copy(maskedSeed, 0, em, 1, hashLength);
		Array.Copy(maskedDb, 0, em, 1 + hashLength, maskedDb.Length);
		return Convert.ToBase64String(RawRsa(key, em));
	}

	static readonly byte[] KrcXorKey = { 64, 71, 97, 119, 94, 50, 116, 71, 81, 54, 49, 45, 206, 210, 110, 105 };

	/// <summary>KRC lyrics: base64, drop the 4-byte header, XOR with the 16-byte key, then
	/// zlib inflate (upstream util/util.js decodeLyrics).</summary>
	public static string DecodeKrc(string base64)
	{
		byte[] bytes;
		try
		{
			bytes = Convert.FromBase64String(base64 ?? "");
		}
		catch
		{
			return "";
		}
		if (bytes.Length <= 4)
		{
			return "";
		}
		byte[] data = new byte[bytes.Length - 4];
		for (int i = 0; i < data.Length; i++)
		{
			data[i] = (byte)(bytes[4 + i] ^ KrcXorKey[i % KrcXorKey.Length]);
		}
		int offset = 0;
		// pako.inflate expects the zlib wrapper; DeflateStream expects raw deflate.
		if (data.Length > 2 && (data[0] & 0x0f) == 8 && ((data[0] << 8) | data[1]) % 31 == 0)
		{
			offset = (data[1] & 0x20) != 0 ? 6 : 2;
		}
		try
		{
			using (var input = new MemoryStream(data, offset, data.Length - offset))
			using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
			using (var output = new MemoryStream())
			{
				deflate.CopyTo(output);
				return Encoding.UTF8.GetString(output.ToArray());
			}
		}
		catch
		{
			return "";
		}
	}
}

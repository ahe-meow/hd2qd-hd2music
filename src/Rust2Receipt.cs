using System;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Hd2Qd.HD2Music
{
	/// <summary>1.5.0 and later extended shells deliver the unlock in an RFC 8439 ChaCha20-Poly1305 receipt.
	/// The channel key is pinned by the game shell for each handshake session; the unlock itself
	/// comes from the user-selected ZIP. 1.5.4/1.5.6/1.5.7 keep the same extended shell and rotate
	/// only this channel key — the extended per-module HChaCha20 derivation is entirely game-side.</summary>
	internal static class Rust2Receipt
	{
		public const string ChannelKeyHex = "acd6a048fe56b55d777751a60f0d43cb3272d0415398b5b4fd6828da5e13a1f3";

		public const string ExtendedChannelKeyHex = "43573ae5afa5a0b8e0793050663ed8c59e2b87733b678fc9703f62111abecaa9";

		public const string Extended154ChannelKeyHex = "1bc005f83a868e1a1e325a88b7de087b69db4fb121d6d7b510834ae83907407e";

		public const string Extended156ChannelKeyHex = "6dee12288fa18601b638c5e67871084f02d3d949ca41d15f68fd3f1f94d9cef5";

		public const string Extended157ChannelKeyHex = "785e7d7ddfdb8f24216aed0f6e056cd3daa39b3f53c91e3244719eb593c2aea6";

		static readonly byte[] ChannelKey = Hex(ChannelKeyHex);

		static readonly byte[] ExtendedChannelKey = Hex(ExtendedChannelKeyHex);

		static readonly byte[] Extended154ChannelKey = Hex(Extended154ChannelKeyHex);

		static readonly byte[] Extended156ChannelKey = Hex(Extended156ChannelKeyHex);

		static readonly byte[] Extended157ChannelKey = Hex(Extended157ChannelKeyHex);

		static readonly BigInteger Prime = (BigInteger.One << 130) - 5;

		static readonly BigInteger TagMask = (BigInteger.One << 128) - 1;

		public static byte[] RandomNonce()
		{
			byte[] nonce = new byte[12];
			using (var random = new RNGCryptoServiceProvider())
			{
				random.GetBytes(nonce);
			}
			return nonce;
		}

		public static byte[] Seal(byte[] unlock, byte[] request, byte[] nonce)
		{
			return Seal(unlock, request, nonce, ChannelKeyHex);
		}

		public static byte[] Seal(byte[] unlock, byte[] request, byte[] nonce, string channelKeyHex)
		{
			if (unlock == null || unlock.Length != 32 || request == null || nonce == null || nonce.Length != 12)
			{
				throw new ArgumentException("Rust2 receipt needs a 32-byte unlock, a request and a 12-byte nonce");
			}
			byte[] key = KeyFor(channelKeyHex);
			byte[] polyKey = ChaChaBlock(key, 0, nonce);
			byte[] stream = ChaChaBlock(key, 1, nonce);
			byte[] cipher = new byte[32];
			for (int i = 0; i < cipher.Length; i++)
			{
				cipher[i] = (byte)(unlock[i] ^ stream[i]);
			}
			byte[] tag = Poly1305(polyKey, request, cipher);
			byte[] receipt = new byte[65];
			Encoding.ASCII.GetBytes("HD2R2").CopyTo(receipt, 0);
			Buffer.BlockCopy(nonce, 0, receipt, 5, 12);
			Buffer.BlockCopy(cipher, 0, receipt, 17, 32);
			Buffer.BlockCopy(tag, 0, receipt, 49, 16);
			return receipt;
		}

		/// <summary>True only for the pinned channel keys (case-insensitive). A stored row
		/// carrying any other 64-hex value cannot be sealed.</summary>
		public static bool IsKnownChannelKey(string channelKeyHex)
		{
			return string.Equals(channelKeyHex, ChannelKeyHex, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(channelKeyHex, ExtendedChannelKeyHex, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(channelKeyHex, Extended154ChannelKeyHex, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(channelKeyHex, Extended156ChannelKeyHex, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(channelKeyHex, Extended157ChannelKeyHex, StringComparison.OrdinalIgnoreCase);
		}

		static byte[] KeyFor(string channelKeyHex)
		{
			if (string.Equals(channelKeyHex, ChannelKeyHex, StringComparison.OrdinalIgnoreCase))
			{
				return ChannelKey;
			}
			if (string.Equals(channelKeyHex, ExtendedChannelKeyHex, StringComparison.OrdinalIgnoreCase))
			{
				return ExtendedChannelKey;
			}
			if (string.Equals(channelKeyHex, Extended154ChannelKeyHex, StringComparison.OrdinalIgnoreCase))
			{
				return Extended154ChannelKey;
			}
			if (string.Equals(channelKeyHex, Extended156ChannelKeyHex, StringComparison.OrdinalIgnoreCase))
			{
				return Extended156ChannelKey;
			}
			if (string.Equals(channelKeyHex, Extended157ChannelKeyHex, StringComparison.OrdinalIgnoreCase))
			{
				return Extended157ChannelKey;
			}
			throw new ArgumentException("unknown Rust2 channel key");
		}

		static byte[] ChaChaBlock(byte[] key, uint counter, byte[] nonce)
		{
			uint[] state = new uint[16];
			state[0] = 0x61707865;
			state[1] = 0x3320646e;
			state[2] = 0x79622d32;
			state[3] = 0x6b206574;
			for (int i = 0; i < 8; i++)
			{
				state[4 + i] = BitConverter.ToUInt32(key, i * 4);
			}
			state[12] = counter;
			state[13] = BitConverter.ToUInt32(nonce, 0);
			state[14] = BitConverter.ToUInt32(nonce, 4);
			state[15] = BitConverter.ToUInt32(nonce, 8);
			uint[] x = (uint[])state.Clone();
			for (int round = 0; round < 10; round++)
			{
				Quarter(x, 0, 4, 8, 12);
				Quarter(x, 1, 5, 9, 13);
				Quarter(x, 2, 6, 10, 14);
				Quarter(x, 3, 7, 11, 15);
				Quarter(x, 0, 5, 10, 15);
				Quarter(x, 1, 6, 11, 12);
				Quarter(x, 2, 7, 8, 13);
				Quarter(x, 3, 4, 9, 14);
			}
			byte[] block = new byte[64];
			for (int i = 0; i < 16; i++)
			{
				byte[] word = BitConverter.GetBytes(x[i] + state[i]);
				Buffer.BlockCopy(word, 0, block, i * 4, 4);
			}
			return block;
		}

		static void Quarter(uint[] x, int a, int b, int c, int d)
		{
			x[a] += x[b];
			x[d] ^= x[a];
			x[d] = Rotate(x[d], 16);
			x[c] += x[d];
			x[b] ^= x[c];
			x[b] = Rotate(x[b], 12);
			x[a] += x[b];
			x[d] ^= x[a];
			x[d] = Rotate(x[d], 8);
			x[c] += x[d];
			x[b] ^= x[c];
			x[b] = Rotate(x[b], 7);
		}

		static uint Rotate(uint value, int bits)
		{
			return (value << bits) | (value >> (32 - bits));
		}

		static byte[] Poly1305(byte[] key, byte[] aad, byte[] cipher)
		{
			byte[] rBytes = new byte[16];
			Buffer.BlockCopy(key, 0, rBytes, 0, 16);
			rBytes[3] &= 15;
			rBytes[7] &= 15;
			rBytes[11] &= 15;
			rBytes[15] &= 15;
			rBytes[4] &= 252;
			rBytes[8] &= 252;
			rBytes[12] &= 252;
			BigInteger r = LittleEndian(rBytes, 0, 16);
			BigInteger s = LittleEndian(key, 16, 16);
			BigInteger a = BigInteger.Zero;
			Absorb(ref a, r, aad);
			Absorb(ref a, r, cipher);
			byte[] lengths = new byte[16];
			WriteUInt64(lengths, 0, (ulong)aad.Length);
			WriteUInt64(lengths, 8, (ulong)cipher.Length);
			BigInteger n = LittleEndian(lengths, 0, 16) + (BigInteger.One << 128);
			a = ((a + n) * r) % Prime;
			return ToLittleEndian((a + s) & TagMask, 16);
		}

		static void Absorb(ref BigInteger a, BigInteger r, byte[] data)
		{
			for (int offset = 0; offset < data.Length; offset += 16)
			{
				int count = Math.Min(16, data.Length - offset);
				// aad/ciphertext are zero-padded to 16 bytes before Poly1305 sees them, so even a
				// short tail carries the appended bit at 2^128, not at 2^(8*count)
				BigInteger n = LittleEndian(data, offset, count) + (BigInteger.One << 128);
				a = ((a + n) * r) % Prime;
			}
		}

		static BigInteger LittleEndian(byte[] bytes, int offset, int count)
		{
			byte[] positive = new byte[count + 1];
			Buffer.BlockCopy(bytes, offset, positive, 0, count);
			return new BigInteger(positive);
		}

		static byte[] ToLittleEndian(BigInteger value, int count)
		{
			byte[] bytes = value.ToByteArray();
			byte[] result = new byte[count];
			Buffer.BlockCopy(bytes, 0, result, 0, Math.Min(count, bytes.Length));
			return result;
		}

		static void WriteUInt64(byte[] target, int offset, ulong value)
		{
			for (int i = 0; i < 8; i++)
			{
				target[offset + i] = (byte)(value >> (8 * i));
			}
		}

		static byte[] Hex(string text)
		{
			byte[] result = new byte[text.Length / 2];
			for (int i = 0; i < result.Length; i++)
			{
				result[i] = Convert.ToByte(text.Substring(i * 2, 2), 16);
			}
			return result;
		}
	}
}

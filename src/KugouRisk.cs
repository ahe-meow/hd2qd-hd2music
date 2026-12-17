using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Hd2Qd.HD2Music;

public sealed class KugouSimulation
{
	public string Edt = "";
	public string Sid = "";
	public string Key = "";
}

/// <summary>Behaviour-fingerprint generator ported from KuGouMusicApi v1.6.3 (MIT)
/// util/generate_simulate.js: a bezier mouse path plus scroll/window events encrypted as EDT,
/// with the AES key wrapped as SID via RSA-OAEP-SHA256.</summary>
internal static class KugouRisk
{
	const string SimulateIv = "kugousecurity123";

	static readonly Random Shared = new Random();
	static readonly object SharedLock = new object();

	static Func<double> DefaultRandom()
	{
		return () =>
		{
			lock (SharedLock)
			{
				return Shared.NextDouble();
			}
		};
	}

	static int Ri(Func<double> random, int min, int max)
	{
		return (int)Math.Floor(random() * (max - min + 1)) + min;
	}

	static int RoundHalfUp(double value)
	{
		return (int)Math.Floor(value + 0.5);
	}

	static string F3(long t, int i, int x, int y)
	{
		return "3," + t.ToString(CultureInfo.InvariantCulture) + "," + i.ToString(CultureInfo.InvariantCulture) + ","
			+ x.ToString(CultureInfo.InvariantCulture) + "," + y.ToString(CultureInfo.InvariantCulture);
	}

	static string F5(long t, int i)
	{
		return "5," + t.ToString(CultureInfo.InvariantCulture) + "," + i.ToString(CultureInfo.InvariantCulture);
	}

	static string F6(long t, int i, int x, int y)
	{
		return "6," + t.ToString(CultureInfo.InvariantCulture) + "," + i.ToString(CultureInfo.InvariantCulture) + ","
			+ x.ToString(CultureInfo.InvariantCulture) + "," + y.ToString(CultureInfo.InvariantCulture);
	}

	static string Fs3(int i, int x, int y, long sentinel)
	{
		return "3," + sentinel.ToString(CultureInfo.InvariantCulture) + "," + i.ToString(CultureInfo.InvariantCulture) + ","
			+ x.ToString(CultureInfo.InvariantCulture) + "," + y.ToString(CultureInfo.InvariantCulture);
	}

	static string Fs5(int i, long sentinel)
	{
		return "5," + sentinel.ToString(CultureInfo.InvariantCulture) + "," + i.ToString(CultureInfo.InvariantCulture);
	}

	static string Fs6(int i, int x, int y, long sentinel)
	{
		return "6," + sentinel.ToString(CultureInfo.InvariantCulture) + "," + i.ToString(CultureInfo.InvariantCulture) + ","
			+ x.ToString(CultureInfo.InvariantCulture) + "," + y.ToString(CultureInfo.InvariantCulture);
	}

	public static string GenerateEdtData(int startX, int startY, int endX, int endY, int mousePoints, Func<double> random, long sentinel)
	{
		// Upstream builds the whole bezier path (control points + per-point jitter randoms)
		// before the event loop, so the random stream order must stay path-first.
		double c1x = startX + (endX - startX) * 0.3 + Ri(random, -80, 80);
		double c1y = startY + (endY - startY) * 0.2 + Ri(random, -60, 60);
		double c2x = startX + (endX - startX) * 0.7 + Ri(random, -60, 60);
		double c2y = startY + (endY - startY) * 0.8 + Ri(random, -40, 40);
		var path = new List<KeyValuePair<double, double>>();
		for (int i = 0; i <= mousePoints; i++)
		{
			double t = (double)i / mousePoints;
			double u = 1 - t;
			double x = u * u * u * startX + 3 * u * u * t * c1x + 3 * u * t * t * c2x + t * t * t * endX;
			double y = u * u * u * startY + 3 * u * u * t * c1y + 3 * u * t * t * c2y + t * t * t * endY;
			double jitter = Math.Max(0.5, 3 - t * 2.5);
			path.Add(new KeyValuePair<double, double>(x + (random() - 0.5) * jitter, y + (random() - 0.5) * jitter));
		}

		var entries = new List<string>();
		long ts = 0;
		int ei = 0;
		entries.Add(F5(0, 0));
		entries.Add(Fs5(0, sentinel));
		entries.Add(F5(0, 0));
		entries.Add(Fs5(0, sentinel));

		ts += Ri(random, 5, 20);
		entries.Add(F6(ts, ei, 750, 500));
		entries.Add(Fs6(ei, 750, 500, sentinel));
		ei++;

		for (int i = 0; i < 3; i++)
		{
			ts += Ri(random, 80, 600);
			entries.Add(F5(ts, ei));
			entries.Add(Fs5(ei, sentinel));
			ei++;
		}

		int si = 0;
		for (int i = 0; i < path.Count; i++)
		{
			int px = RoundHalfUp(path[i].Key);
			int py = RoundHalfUp(path[i].Value);
			ts += Ri(random, 8, 50);
			entries.Add(F3(ts, si, px, py));
			entries.Add(Fs3(si, px, py, sentinel));
			if (i > 0 && i % 12 == 0)
			{
				ts += Ri(random, 20, 60);
				entries.Add(F5(ts, ei));
				entries.Add(Fs5(ei, sentinel));
				ei++;
			}
			si = (si + 1) % 2;
		}

		ts += Ri(random, 5, 30);
		int finalX = RoundHalfUp(endX + Ri(random, -5, 5));
		int finalY = RoundHalfUp(endY + Ri(random, -5, 5));
		entries.Add(F3(ts, 1, finalX, finalY));
		entries.Add(Fs3(1, RoundHalfUp(endX), RoundHalfUp(endY), sentinel));
		return string.Join(":", entries);
	}

	public static KugouSimulation GenerateSimulate(string mid, string userId, string dfid, string webglHash, Func<double> random = null, long? timestampMs = null, byte[] oaepSeed = null)
	{
		Func<double> rnd = random ?? DefaultRandom();
		long sentinel = 0xffffffffL - (long)Math.Floor(rnd() * 20);
		string key = KugouCrypto.Md5Hex(KugouCrypto.RandomString(16, rnd)).Substring(0, 16);
		int points = Ri(rnd, 30, 60);
		int startX = Ri(rnd, 200, 600);
		int startY = Ri(rnd, 200, 500);
		int endX = Ri(rnd, 500, 700);
		int endY = Ri(rnd, 80, 150);
		string data = GenerateEdtData(startX, startY, endX, endY, points, rnd, sentinel);
		string webgl = string.IsNullOrEmpty(webglHash) ? KugouCrypto.GenerateWebGlHash() : webglHash;
		long ts = timestampMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		string plain = "mid=" + (string.IsNullOrEmpty(mid) ? "0" : mid)
			+ ";userid=" + (string.IsNullOrEmpty(userId) ? "0" : userId)
			+ ";dfid=" + (string.IsNullOrEmpty(dfid) ? "0" : dfid)
			+ ";webgl=" + webgl
			+ ";webdriver=0;ts=" + ts.ToString(CultureInfo.InvariantCulture)
			+ ";data=" + data;
		byte[] cipher = KugouCrypto.AesCbc(true, Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(SimulateIv), Encoding.UTF8.GetBytes(plain));
		return new KugouSimulation
		{
			Edt = Convert.ToBase64String(cipher),
			Sid = KugouCrypto.RsaOaepSha256Base64(Encoding.UTF8.GetBytes(key), oaepSeed),
			Key = key
		};
	}
}

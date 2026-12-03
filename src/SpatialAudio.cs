using System;
using System.Globalization;
using System.IO;

namespace Hd2Qd.HD2Music;

/// <summary>The game's spatial pose, written to ncm_spatial_pose.txt:
/// "&lt;epoch&gt; &lt;flag&gt; [x y z [ex ey ez delay level]]". The plugin cannot ship the upstream
/// native HRTF DLL (community rule), so this is a managed approximation: distance gain,
/// left/right pan from x, and a short delayed reflection when the game reports one.</summary>
public struct SpatialPose
{
	public bool Valid;
	public bool Reflection;
	public float X;
	public float Y;
	public float Z;
	public float ReflectionDelay;
	public float ReflectionLevel;

	public static SpatialPose Parse(string text, long now)
	{
		var pose = new SpatialPose();
		if (string.IsNullOrWhiteSpace(text))
		{
			return pose;
		}
		string[] parts = text.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length < 2 || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long stamp))
		{
			return pose;
		}
		if (Math.Abs(now - stamp) > 2L)
		{
			return pose;
		}
		if (parts[1] != "1")
		{
			return pose;
		}
		if (parts.Length >= 5)
		{
			pose.Valid = true;
			pose.X = Float(parts[2]);
			pose.Y = Float(parts[3]);
			pose.Z = Float(parts[4]);
		}
		if (parts.Length >= 10)
		{
			pose.Reflection = true;
			pose.ReflectionDelay = Float(parts[7]);
			pose.ReflectionLevel = Float(parts[8]);
		}
		return pose;
	}

	static float Float(string text)
	{
		return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : 0f;
	}
}

/// <summary>Managed spatial mix: stereo pan + distance gain + optional delayed reflection.
/// It is not the upstream HRTF, but it keeps the plugin single-file and degrades to plain
/// stereo when no fresh pose is available.</summary>
public sealed class SpatialProcessor
{
	public volatile bool Enabled;
	public SpatialPose Pose;
	readonly byte[] _delay = new byte[44100 * 4 / 2];
	int _delayAt;

	public byte[] Apply(byte[] pcm)
	{
		SpatialPose pose = Pose;
		if (!Enabled || !pose.Valid || pcm == null || pcm.Length < 4)
		{
			return pcm;
		}
		double distance = Math.Sqrt(pose.X * pose.X + pose.Y * pose.Y + pose.Z * pose.Z);
		double gain = Math.Max(0.15, Math.Min(1.0, 2.0 / Math.Max(1.0, distance)));
		double pan = Math.Max(-1.0, Math.Min(1.0, pose.X / Math.Max(1.0, distance)));
		double left = gain * (1.0 - Math.Max(0.0, pan) * 0.7);
		double right = gain * (1.0 - Math.Max(0.0, -pan) * 0.7);
		byte[] result = new byte[pcm.Length];
		int samples = pcm.Length / 2;
		for (int i = 0; i < samples; i++)
		{
			short value = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
			short l = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, value * left));
			short r = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, value * right));
			if (pose.Reflection && _delay.Length >= 4)
			{
				int at = _delayAt & ~3;
				short old = (short)(_delay[at] | (_delay[at + 1] << 8));
				_delay[at] = (byte)(value & 0xff);
				_delay[at + 1] = (byte)((value >> 8) & 0xff);
				_delayAt = (at + 4) % _delay.Length;
				l = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, l + old * pose.ReflectionLevel));
				r = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, r + old * pose.ReflectionLevel));
			}
			result[i * 2] = (byte)(l & 0xff);
			result[i * 2 + 1] = (byte)((l >> 8) & 0xff);
			result[i * 2 + 2] = (byte)(r & 0xff);
			result[i * 2 + 3] = (byte)((r >> 8) & 0xff);
		}
		return result;
	}

	public static SpatialPose ReadPose(string path, long now)
	{
		try
		{
			return File.Exists(path) ? SpatialPose.Parse(File.ReadAllText(path), now) : new SpatialPose();
		}
		catch
		{
			return new SpatialPose();
		}
	}
}

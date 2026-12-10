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
			pose.ReflectionDelay = Float(parts[8]);
			pose.ReflectionLevel = Float(parts[9]);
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
	const int SampleRate = 44100;

	public volatile bool Enabled;

	/// <summary>The pose is written by the state loop and read by the decoder thread. It is a
	/// struct, so a bare field let one 100 ms buffer mix two poses; both sides copy it under this
	/// gate, which is held for the copy only, never across a buffer.</summary>
	readonly object _poseGate = new object();
	SpatialPose _pose;
	readonly byte[] _delay = new byte[SampleRate * 4 / 2];
	int _delayAt;

	public void SetPose(SpatialPose pose)
	{
		lock (_poseGate)
		{
			_pose = pose;
		}
	}

	public SpatialPose GetPose()
	{
		lock (_poseGate)
		{
			return _pose;
		}
	}

	public byte[] Apply(byte[] pcm)
	{
		SpatialPose pose = GetPose();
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
		// The reflection is the input from pose.ReflectionDelay seconds ago. Reading the ring at
		// the write cursor (what this used to do) always returned the oldest sample, so every
		// reflection came back a fixed half second late: a slapback echo, not a room. A zero
		// delay is no reflection at all: reading at the cursor would echo one ring length back
		// once the ring wrapped, so it must stay silent instead.
		int delayFrames = (int)Math.Round(pose.ReflectionDelay * (double)SampleRate);
		bool reflect = pose.Reflection && delayFrames > 0 && _delay.Length >= 4;
		int delayBytes = 0;
		if (reflect)
		{
			int maxFrames = _delay.Length / 4 - 1;
			delayBytes = Math.Max(0, Math.Min(maxFrames, delayFrames)) * 4;
		}
		// The decoder hands over interleaved 16-bit stereo: L at i*4, R at i*4+2. Iterate whole
		// frames, not pcm.Length/2 mono samples, or the last write runs past the array; a buffer
		// that is not a whole number of frames keeps its tail bytes untouched.
		int frames = pcm.Length / 4;
		for (int i = 0; i < frames; i++)
		{
			int at = i * 4;
			short sampleLeft = (short)(pcm[at] | (pcm[at + 1] << 8));
			short sampleRight = (short)(pcm[at + 2] | (pcm[at + 3] << 8));
			short l = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, sampleLeft * left));
			short r = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, sampleRight * right));
			if (reflect)
			{
				int write = _delayAt & ~3;
				int readAt = (write - delayBytes + _delay.Length) % _delay.Length;
				short oldLeft = (short)(_delay[readAt] | (_delay[readAt + 1] << 8));
				short oldRight = (short)(_delay[readAt + 2] | (_delay[readAt + 3] << 8));
				_delay[write] = (byte)(sampleLeft & 0xff);
				_delay[write + 1] = (byte)((sampleLeft >> 8) & 0xff);
				_delay[write + 2] = (byte)(sampleRight & 0xff);
				_delay[write + 3] = (byte)((sampleRight >> 8) & 0xff);
				_delayAt = (write + 4) % _delay.Length;
				l = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, l + oldLeft * pose.ReflectionLevel));
				r = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, r + oldRight * pose.ReflectionLevel));
			}
			result[at] = (byte)(l & 0xff);
			result[at + 1] = (byte)((l >> 8) & 0xff);
			result[at + 2] = (byte)(r & 0xff);
			result[at + 3] = (byte)((r >> 8) & 0xff);
		}
		int tail = frames * 4;
		if (pcm.Length > tail)
		{
			Buffer.BlockCopy(pcm, tail, result, tail, pcm.Length - tail);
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

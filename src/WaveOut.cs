using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Hd2Qd.HD2Music;

internal sealed class WaveOut : IDisposable
{
	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	private struct WaveFormat
	{
		public ushort Format;

		public ushort Channels;

		public uint Rate;

		public uint ByteRate;

		public ushort Alignment;

		public ushort Bits;

		public ushort Extra;
	}

	private struct WaveHeader
	{
		public IntPtr Data;

		public uint Length;

		public uint Recorded;

		public IntPtr User;

		public uint Flags;

		public uint Loops;

		public IntPtr Next;

		public IntPtr Reserved;
	}

	private struct MediaTime
	{
		public uint Kind;

		public uint Value;
	}

	private sealed class Buffer
	{
		public IntPtr Header;

		public IntPtr DataPointer;

		public GCHandle Pin;

		public double Enqueued;

		public double Duration;

	}

	public const int Rate = 44100;

	public const int Frame = 4;

	private const uint WaveMapper = uint.MaxValue;

	private const uint MmsyserrBadDeviceId = 2u;

	private const uint MmsyserrNoDriver = 6u;

	private const uint WaveFormatPcm = 1u;

	private const uint WhdrDone = 1u;

	private IntPtr _handle;

	private readonly List<Buffer> _buffers = new List<Buffer>();

	private readonly Stopwatch _clock = Stopwatch.StartNew();

	private double _firstEnqueue = -1.0;

	private double? _pausedAt;

	private double _pausedTotal;

	private int _volume = 65;

	public string OpenAttempts { get; private set; } = "";

	public int BuffersCount => _buffers.Count;

	public uint LastPositionCode { get; private set; }

	public uint LastPositionKind { get; private set; }

	public uint LastPositionValue { get; private set; }

	public double EstimatedSeconds
	{
		get
		{
			if (_firstEnqueue < 0.0)
			{
				return 0.0;
			}
			double num = _pausedAt ?? _clock.Elapsed.TotalSeconds;
			return Math.Max(0.0, num - _firstEnqueue - _pausedTotal);
		}
	}

	[DllImport("winmm.dll")]
	private static extern uint waveOutOpen(ref IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

	[DllImport("winmm.dll")]
	private static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutWrite(IntPtr handle, IntPtr header, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutGetPosition(IntPtr handle, ref MediaTime time, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutPause(IntPtr handle);

	[DllImport("winmm.dll")]
	private static extern uint waveOutRestart(IntPtr handle);

	[DllImport("winmm.dll")]
	private static extern uint waveOutSetVolume(IntPtr handle, uint volume);

	[DllImport("winmm.dll", CharSet = CharSet.Unicode)]
	private static extern uint waveOutGetDevCapsW(UIntPtr device, out WaveOutCaps caps, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutGetNumDevs();

	[DllImport("winmm.dll")]
	private static extern uint waveOutReset(IntPtr handle);

	[DllImport("winmm.dll")]
	private static extern uint waveOutClose(IntPtr handle);

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct WaveOutCaps
	{
		public ushort Manufacturer;
		public ushort Product;
		public uint DriverVersion;
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
		public string Name;
		public uint Formats;
		public ushort Channels;
		public ushort Reserved;
		public uint Support;
	}

	public static List<KeyValuePair<string, string>> Devices()
	{
		var result = new List<KeyValuePair<string, string>>();
		uint count = Math.Min(64u, waveOutGetNumDevs());
		uint size = (uint)Marshal.SizeOf(typeof(WaveOutCaps));
		for (uint i = 0u; i < count; i++)
		{
			if (waveOutGetDevCapsW(new UIntPtr(i), out WaveOutCaps caps, size) == 0u)
			{
				result.Add(new KeyValuePair<string, string>(DeviceKey((int)i), caps.Name ?? ("Device " + i)));
			}
		}
		return result;
	}

	public static string DeviceKey(int index)
	{
		byte[] hash = System.Security.Cryptography.SHA256.Create()
			.ComputeHash(System.Text.Encoding.UTF8.GetBytes("waveout:" + index));
		string text = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
		return text.Substring(0, 24);
	}

	public static int IndexFor(string key)
	{
		if (string.IsNullOrEmpty(key))
		{
			return -1;
		}
		uint count = Math.Min(64u, waveOutGetNumDevs());
		for (uint i = 0u; i < count; i++)
		{
			if (DeviceKey((int)i) == key)
			{
				return (int)i;
			}
		}
		return -1;
	}

	public WaveOut(int device = -1)
	{
		WaveFormat format = new WaveFormat
		{
			Format = 1,
			Channels = 2,
			Rate = 44100u,
			ByteRate = 176400u,
			Alignment = 4,
			Bits = 16,
			Extra = 0
		};
		var attempts = new List<string>();
		uint code = 0u;
		if (device >= 0)
		{
			code = waveOutOpen(ref _handle, (uint)device, ref format, IntPtr.Zero, IntPtr.Zero, 0u);
			attempts.Add(device + "=" + code);
			if (code == 0u)
			{
				OpenAttempts = string.Join(",", attempts);
				return;
			}
		}
		_handle = IntPtr.Zero;
		code = waveOutOpen(ref _handle, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0u);
		attempts.Add("mapper=" + code);
		if (code != 0u)
		{
			uint count = waveOutGetNumDevs();
			for (uint index = 0u; index < count; index++)
			{
				_handle = IntPtr.Zero;
				code = waveOutOpen(ref _handle, index, ref format, IntPtr.Zero, IntPtr.Zero, 0u);
				attempts.Add(index + "=" + code);
				if (code == 0u)
				{
					break;
				}
			}
		}
		OpenAttempts = string.Join(",", attempts);
		if (code != 0u)
		{
			throw new AudioOutputError(code, "打开设备", attempts);
		}
	}

	private static void Check(uint code, string action)
	{
		if (code != 0u)
		{
			throw new AudioOutputError(code, action, new string[0]);
		}
	}

	/// <summary>
	/// Only release a buffer after winmm has set WHDR_DONE. The previous wall-clock
	/// timeout moved buffers into a retired list and freed their pinned PCM and WAVEHDR
	/// while the device could still be writing to them — native heap corruption that
	/// killed the host process instead of throwing a managed exception.
	/// </summary>
	public void Reap()
	{
		uint size = (uint)Marshal.SizeOf(typeof(WaveHeader));
		for (int i = _buffers.Count - 1; i >= 0; i--)
		{
			Buffer buffer = _buffers[i];
			uint flags = ((WaveHeader)Marshal.PtrToStructure(buffer.Header, typeof(WaveHeader))).Flags;
			if ((flags & WhdrDone) == 0)
			{
				continue;
			}
			try
			{
				Check(waveOutUnprepareHeader(_handle, buffer.Header, size), "释放缓冲区");
			}
			catch
			{
				// still release the managed side below; winmm has reported the buffer done
			}
			FreeBuffer(buffer);
			_buffers.RemoveAt(i);
		}
	}

	private static byte[] Gain(byte[] pcm, int volume)
	{
		if (volume == 100 || pcm.Length == 0)
		{
			return pcm;
		}
		if (volume == 0)
		{
			return new byte[pcm.Length];
		}
		int count = pcm.Length / 2;
		var values = new short[count];
		System.Buffer.BlockCopy(pcm, 0, values, 0, count * 2);
		double gain = volume / 100.0;
		for (int i = 0; i < count; i++)
		{
			values[i] = (short)Math.Max(-32768.0, Math.Min(32767.0, Math.Round(values[i] * gain)));
		}
		byte[] result = new byte[pcm.Length];
		System.Buffer.BlockCopy(values, 0, result, 0, count * 2);
		return result;
	}

	public void Enqueue(byte[] pcm)
	{
		if (_firstEnqueue < 0.0)
		{
			_firstEnqueue = _clock.Elapsed.TotalSeconds;
		}
		byte[] output = Gain(pcm, _volume);
		Buffer buffer = new Buffer
		{
			Pin = GCHandle.Alloc(output, GCHandleType.Pinned),
			Enqueued = _clock.Elapsed.TotalSeconds,
			Duration = (double)output.Length / 176400.0
		};
		uint num = (uint)Marshal.SizeOf(typeof(WaveHeader));
		try
		{
			buffer.DataPointer = buffer.Pin.AddrOfPinnedObject();
			buffer.Header = Marshal.AllocHGlobal((int)num);
			Marshal.StructureToPtr(new WaveHeader
			{
				Data = buffer.DataPointer,
				Length = (uint)pcm.Length,
				Flags = 0u
			}, buffer.Header, fDeleteOld: false);
			Check(waveOutPrepareHeader(_handle, buffer.Header, num), "准备缓冲区");
			_buffers.Add(buffer);
			Check(waveOutWrite(_handle, buffer.Header, num), "提交音频");
		}
		catch
		{
			_buffers.Remove(buffer);
			FreeBuffer(buffer);
			throw;
		}
	}

	private static void FreeBuffer(Buffer buffer)
	{
		if (buffer.Pin.IsAllocated)
		{
			buffer.Pin.Free();
		}
		if (buffer.Header != IntPtr.Zero)
		{
			Marshal.FreeHGlobal(buffer.Header);
			buffer.Header = IntPtr.Zero;
		}
	}

	public double? Seconds()
	{
		uint[] array = new uint[3] { 2u, 1u, 4u };
		foreach (uint kind in array)
		{
			MediaTime time = new MediaTime
			{
				Kind = kind
			};
			uint num = (LastPositionCode = waveOutGetPosition(_handle, ref time, (uint)Marshal.SizeOf(typeof(MediaTime))));
			LastPositionKind = time.Kind;
			LastPositionValue = time.Value;
			if (num == 0)
			{
				switch (time.Kind)
				{
				case 1u:
					return (double)time.Value / 1000.0;
				case 2u:
					return (double)time.Value / 44100.0;
				case 4u:
					return (double)time.Value / 176400.0;
				}
			}
		}
		return EstimatedSeconds;
	}

	public void SetVolume(int percent)
	{
		_volume = Math.Max(0, Math.Min(100, percent));
	}

	public void Pause()
	{
		if (_handle == IntPtr.Zero)
		{
			return;
		}
		Util.Log("waveout pause h=" + _handle.ToInt64());
		Check(waveOutPause(_handle), "暂停播放");
		if (!_pausedAt.HasValue)
		{
			_pausedAt = _clock.Elapsed.TotalSeconds;
		}
	}

	public void Resume()
	{
		if (_handle == IntPtr.Zero)
		{
			return;
		}
		Util.Log("waveout resume h=" + _handle.ToInt64());
		Check(waveOutRestart(_handle), "继续播放");
		if (_pausedAt.HasValue)
		{
			_pausedTotal += _clock.Elapsed.TotalSeconds - _pausedAt.Value;
			_pausedAt = null;
		}
	}

	public void Close()
	{
		if (_handle == IntPtr.Zero)
		{
			return;
		}
		try
		{
			waveOutReset(_handle);
		}
		catch
		{
		}
		uint size = (uint)Marshal.SizeOf(typeof(WaveHeader));
		foreach (Buffer buffer in _buffers)
		{
			try
			{
				waveOutUnprepareHeader(_handle, buffer.Header, size);
			}
			catch
			{
			}
			FreeBuffer(buffer);
		}
		_buffers.Clear();
		try
		{
			waveOutClose(_handle);
		}
		catch
		{
		}
		_handle = IntPtr.Zero;
	}

	public void Dispose()
	{
		Close();
	}
}

internal sealed class AudioOutputError : Exception
{
	public int Code { get; }

	public string Action { get; }

	public string Attempts { get; }

	public AudioOutputError(uint code, string action, IEnumerable<string> attempts)
		: base("Windows audio error " + code + " for " + action)
	{
		Code = (int)code;
		Action = action;
		Attempts = string.Join(",", attempts ?? new string[0]);
	}

	public string Describe()
	{
		string key = (Code == 2 || Code == 6)
			? "Windows 音频输出设备不可用（{0}）"
			: "Windows 音频输出失败（{0}，{1}）";
		return string.Format(Words.Get(I18n.CurrentLang, key), Action, Code);
	}
}

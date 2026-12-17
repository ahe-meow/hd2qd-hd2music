using System;
using System.Collections.Generic;

namespace Hd2Qd.HD2Music;

public sealed class CoverArt
{
	public string Preview = "";

	public string Tiles = "";

	public byte[] Texture = new byte[0];

	public byte[] Mini = new byte[0];

	// 1.5.7 island cover: same 4x4 tile packet as Mini but with the circular alpha
	// pre-clipped into the tiles (the mod skips its own round corner mask for island files).
	public byte[] Island = new byte[0];

	public static CoverArt Empty => new CoverArt();
}

/// <summary>Bounded LRU for decoded covers. A full-size texture packet is ~900 KB and a preview
/// ~40 KB, so keeping every cover a long session has shown leaks hundreds of MB; the two kinds
/// have separate caps and the oldest entry of the overflowing kind is dropped. Callers hold the
/// engine lock, as the decode pipeline did for the dictionary this replaces.</summary>
internal sealed class ArtCache
{
	public const int FullLimit = 8;

	public const int ThumbLimit = 64;

	readonly Dictionary<string, CoverArt> _values = new Dictionary<string, CoverArt>(StringComparer.Ordinal);
	readonly LinkedList<string> _full = new LinkedList<string>();
	readonly LinkedList<string> _thumbs = new LinkedList<string>();

	public int Count => _values.Count;

	public bool TryGet(string key, bool thumbnail, out CoverArt value)
	{
		if (!_values.TryGetValue(key, out value))
		{
			return false;
		}
		LinkedList<string> order = thumbnail ? _thumbs : _full;
		order.Remove(key);
		order.AddLast(key);
		return true;
	}

	public void Set(string key, CoverArt value, bool thumbnail)
	{
		LinkedList<string> order = thumbnail ? _thumbs : _full;
		int limit = thumbnail ? ThumbLimit : FullLimit;
		// Remove is a scan, but the caps keep the lists at 64 entries at most.
		order.Remove(key);
		order.AddLast(key);
		_values[key] = value;
		while (order.Count > limit)
		{
			string oldest = order.First.Value;
			order.RemoveFirst();
			_values.Remove(oldest);
		}
	}
}

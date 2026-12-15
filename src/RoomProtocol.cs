using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>One room peer: the invitation carries a 16-byte shared key and the host public-key
/// fingerprint, so every packet can be tied to this room without trusting the topic name.</summary>
internal sealed class RoomIdentity : IDisposable
{
	public readonly bool Host;
	public readonly RoomKey Key;
	public readonly string Invitation;
	public readonly string HostFingerprint;
	public readonly byte[] Shared;
	public readonly string FriendHash;
	public readonly string Sender;
	public readonly string Url;

	public RoomIdentity(bool host, string invitation = null, RoomKey savedKey = null, byte[] savedShared = null)
	{
		Host = host;
		Key = savedKey ?? RoomKey.Create();
		if (host)
		{
			byte[] key = savedShared;
			if (key == null)
			{
				key = new byte[16];
				using (var random = RandomNumberGenerator.Create())
				{
					random.GetBytes(key);
				}
			}
			if (key.Length != 16)
			{
				throw new ArgumentException("invalid room key", nameof(savedShared));
			}
			Invitation = RoomHex.Lower(key) + Key.Identity;
		}
		else
		{
			// RoomHex.Hex is lowercase-only: normalize first so an invitation copied through a
			// chat client in upper case still resolves to the same room credentials.
			string lower = invitation == null ? null : invitation.ToLowerInvariant();
			if (!RoomHex.Hex(lower, 96, 96))
			{
				throw new ArgumentException("invalid invitation");
			}
			Invitation = lower;
		}
		HostFingerprint = Invitation.Substring(32);
		Shared = RoomHex.Bytes(Invitation.Substring(0, 32));
		FriendHash = RoomHex.Sha256(Shared);
		Sender = Key.Identity.Substring(0, 16);
		byte[] fingerprint = RoomHex.Bytes(HostFingerprint);
		byte[] topicInput = Encoding.UTF8.GetBytes("HD2-Music/ntfy/topic/v2")
			.Concat(fingerprint).ToArray();
		// Upstream slices 24 BYTES then hex-encodes: a 48-character topic. Slicing the
		// hex string to 24 characters would silently halve the topic namespace.
		string topic = RoomHex.Lower(RoomHex.Hmac(Shared, topicInput)).Substring(0, 48);
		Url = "https://ntfy.sh/hd2music-" + topic;
	}

	public void Dispose()
	{
		Key.Dispose();
	}
}

/// <summary>The replay guard of one room. The ntfy feed thread and the room worker's fallback
/// poll both validate packets through the same instance; a HashSet written from two threads
/// corrupts its buckets, and an Add can then spin forever while the worker holds the room gate,
/// so ncm_state.txt stops. One lock covers every read and write, and the set stays bounded.</summary>
internal sealed class SeenNonces
{
	const int Limit = 4096;

	readonly object _gate = new object();
	readonly Dictionary<string, long> _seen = new Dictionary<string, long>(StringComparer.Ordinal);

	/// <summary>Offline seam: stamp nonces with a controlled wall clock. Null uses the same
	/// UtcNow millisecond clock the room tick's Prune argument comes from.</summary>
	internal static Func<long> NonceClock;

	static long Stamp()
	{
		return NonceClock != null ? NonceClock() : RoomPacket.Now();
	}

	public int Count
	{
		get
		{
			lock (_gate)
			{
				return _seen.Count;
			}
		}
	}

	public bool Contains(string nonce)
	{
		lock (_gate)
		{
			return _seen.ContainsKey(nonce);
		}
	}

	/// <summary>True when the nonce was new and is now recorded; false for a replay, including
	/// one that lost the race to the other thread after the cheap check before the crypto.</summary>
	public bool TryAdd(string nonce)
	{
		lock (_gate)
		{
			if (_seen.ContainsKey(nonce))
			{
				return false;
			}
			_seen[nonce] = Stamp();
			return true;
		}
	}

	/// <summary>Drop only nonces outside the presence window. A captured packet stays
	/// replay-blocked until it actually ages out, even when a busy room sees thousands more
	/// packets inside that window. The hard cap still bounds memory if the tick is delayed.</summary>
	public void Prune(long now)
	{
		lock (_gate)
		{
			long oldest = now - RoomPacket.PresenceMs;
			long newest = now + RoomPacket.PresenceMs;
			List<string> stale = null;
			foreach (KeyValuePair<string, long> pair in _seen)
			{
				if (pair.Value < oldest || pair.Value > newest)
				{
					(stale ?? (stale = new List<string>())).Add(pair.Key);
				}
			}
			if (stale != null)
			{
				foreach (string nonce in stale)
				{
					_seen.Remove(nonce);
				}
			}
			if (_seen.Count > Limit * 2)
			{
				_seen.Clear();
			}
		}
	}
}

/// <summary>The v=2 packet validator. Every field is checked before the HMAC and the ECDSA
/// signature are computed, and the sets of keys must match exactly: an extra field is a
/// forgery, not a forward-compatible extension. Ported from <c>accept_message</c>.</summary>
internal sealed class RoomPacket
{
	public const long PresenceMs = 270000;
	public const long RequestMs = 45000;
	public const long ControlMs = 120000;
	public const int ChatLimit = 120;
	public const int TitleLimit = 32;
	public const int QueueLimit = 12;
	public const int HandoffQueueLimit = 96;
	public const string LobbyUrl = "https://ntfy.sh/hd2music-public-lobby-v1";

	public static readonly Dictionary<string, string[]> Controls = new Dictionary<string, string[]>
	{
		{ "sync_get", new string[0] },
		{ "suggest", new[] { "song", "title" } },
		{ "suggest_result", new[] { "recipient", "request", "accepted" } },
		{ "skip_vote", new[] { "song", "epoch" } },
		{ "vote_status", new[] { "song", "epoch", "enabled", "count", "needed" } },
		{ "settings", new[] { "requests", "review", "voting" } },
		{ "chat", new[] { "text" } },
		{ "title", new[] { "title" } },
		{ "handoff_ready", new string[0] },
		{ "handoff", new[] { "invitation", "room_title", "listed", "requests", "review", "voting",
			"song", "position_ms", "playing", "track_title", "artist", "tracks", "order" } }
	};

	readonly Dictionary<string, object> _body;
	readonly SeenNonces _seen = new SeenNonces();

	public Dictionary<string, object> Body => _body;
	public string Kind => RoomJson.Str(Get("kind"));
	public string Sender => RoomJson.Str(Get("sender"));
	public string Role => RoomJson.Str(Get("role"));
	public string Nonce => RoomJson.Str(Get("nonce"));
	public string Identity { get; private set; }
	public long Time => RoomJson.IsInt(Get("time_ms")) ? RoomJson.Long(Get("time_ms")) : 0L;

	public RoomPacket(Dictionary<string, object> body)
	{
		_body = body;
	}

	public object Get(string key)
	{
		return _body != null && _body.TryGetValue(key, out object value) ? value : null;
	}

	public string Text(string key)
	{
		return RoomJson.Str(Get(key));
	}

	public long Num(string key)
	{
		return RoomJson.IsInt(Get(key)) ? RoomJson.Long(Get(key)) : 0L;
	}

	public bool Flag(string key)
	{
		return Get(key) is bool b && b;
	}

	/// <summary>Build a signed packet. The signature covers the body with the public key in it;
	/// the MAC covers that same body plus the signature. Both exclude their own value.</summary>
	public static string Packet(RoomIdentity room, string kind, string name, string role,
		Dictionary<string, object> details = null)
	{
		if ((role == "host") != room.Host)
		{
			throw new ArgumentException("invalid sender role");
		}
		var body = new Dictionary<string, object>
		{
			{ "v", 2 },
			{ "kind", kind },
			{ "friend_hash", room.FriendHash },
			{ "sender", room.Sender },
			{ "nonce", SixteenBytes() },
			{ "name", RoomHex.Text(name, 48) },
			{ "role", role },
			{ "time_ms", Now() }
		};
		if (details != null)
		{
			foreach (KeyValuePair<string, object> pair in details)
			{
				body[pair.Key] = pair.Value;
			}
		}
		body["public"] = RoomHex.Encode(room.Key.Public);
		body["signature"] = RoomHex.Encode(room.Key.Sign(RoomJson.Bytes(body)));
		body["mac"] = RoomHex.Lower(RoomHex.Hmac(room.Shared, RoomJson.Bytes(body)));
		return RoomJson.Encode(body);
	}

	static string SixteenBytes()
	{
		byte[] bytes = new byte[12];
		using (var random = RandomNumberGenerator.Create())
		{
			random.GetBytes(bytes);
		}
		return RoomHex.Lower(bytes);
	}

	public static long Now()
	{
		return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
	}

	/// <summary>Validate one ntfy message. Returns null for every malformed, stale, forged or
	/// already-seen packet; the caller never gets a half-checked body to act on.</summary>
	public RoomPacket Accept(string payload, RoomIdentity room, long now)
	{
		if (payload == null || Encoding.UTF8.GetByteCount(payload) > 4096)
		{
			return null;
		}
		Dictionary<string, object> body = RoomJson.Parse(payload);
		if (body == null || !body.TryGetValue("kind", out object kindValue) || !(kindValue is string kind))
		{
			return null;
		}
		bool known = kind == "play" || kind == "presence" || kind == "leave" || kind == "queue"
			|| kind == "queue_page" || kind == "queue_get" || Controls.ContainsKey(kind);
		if (!known)
		{
			return null;
		}
		var keys = new HashSet<string>(StringComparer.Ordinal)
		{
			"v", "kind", "friend_hash", "sender", "nonce", "name", "role", "time_ms",
			"mac", "public", "signature"
		};
		if (kind == "play")
		{
			keys.UnionWith(new[] { "song", "epoch", "playing", "position_ms", "title", "artist" });
		}
		if (kind == "queue" || kind == "queue_page")
		{
			keys.UnionWith(new[] { "song", "first", "total", "order", "rows" });
		}
		if (kind == "queue_get")
		{
			keys.UnionWith(new[] { "song", "first" });
		}
		if (kind == "queue_page")
		{
			keys.Add("recipient");
		}
		if (Controls.TryGetValue(kind, out string[] controlFields))
		{
			keys.UnionWith(controlFields);
		}
		if (body.Count != keys.Count || keys.Any(key => !body.ContainsKey(key)))
		{
			return null;
		}
		string name = RoomJson.Str(body["name"]);
		if (!(body["role"] is string role) || (role != "host" && role != "guest")
			|| name != RoomHex.Text(name, 48))
		{
			return null;
		}
		if (!(body["v"] is int v) || v != 2
			|| !string.Equals(RoomJson.Str(body["friend_hash"]), room.FriendHash, StringComparison.Ordinal)
			|| string.Equals(RoomJson.Str(body["sender"]), room.Sender, StringComparison.Ordinal))
		{
			return null;
		}
		string sender = RoomJson.Str(body["sender"]);
		string nonce = RoomJson.Str(body["nonce"]);
		string mac = RoomJson.Str(body["mac"]);
		if (!RoomHex.Hex(sender, 16, 16) || !RoomHex.Hex(nonce, 24, 24) || !RoomHex.Hex(mac, 64, 64))
		{
			return null;
		}
		if (!RoomJson.IsInt(body["time_ms"]))
		{
			return null;
		}
		long timestamp = RoomJson.Long(body["time_ms"]);
		if (timestamp < now - PresenceMs || timestamp > now + 4000)
		{
			return null;
		}
		if (kind == "play" || kind == "queue" || kind == "queue_page" || kind == "queue_get")
		{
			string song = RoomJson.Str(body["song"]);
			string expected = kind == "queue_get" ? "guest" : "host";
			if (role != expected || !RoomHex.Hex(song, 1, 18, "[1-9][0-9]{0,17}"))
			{
				return null;
			}
		}
		if (kind == "play")
		{
			if (!RoomJson.IsInt(body["position_ms"]) || !RoomJson.IsInt(body["epoch"])
				|| RoomJson.Long(body["position_ms"]) < 0 || RoomJson.Long(body["position_ms"]) > 86400000
				|| RoomJson.Long(body["epoch"]) < 0 || RoomJson.Long(body["epoch"]) >= 4294967296L
				|| !(body["playing"] is bool)
				|| RoomJson.Str(body["title"]) != RoomHex.Text(body["title"], 96)
				|| RoomJson.Str(body["artist"]) != RoomHex.Text(body["artist"], 64))
			{
				return null;
			}
		}
		if ((kind == "queue_get" || kind == "queue_page") && timestamp < now - RequestMs)
		{
			return null;
		}
		if (kind == "queue_get" && (!RoomJson.IsInt(body["first"])
			|| RoomJson.Long(body["first"]) < 1 || RoomJson.Long(body["first"]) > 1000000))
		{
			return null;
		}
		if (kind == "queue_page" && !string.Equals(RoomJson.Str(body["recipient"]), room.Sender, StringComparison.Ordinal))
		{
			return null;
		}
		if (kind == "queue" || kind == "queue_page")
		{
			if (!RoomJson.IsInt(body["first"]) || !RoomJson.IsInt(body["total"]))
			{
				return null;
			}
			long first = RoomJson.Long(body["first"]);
			long total = RoomJson.Long(body["total"]);
			string order = RoomJson.Str(body["order"]);
			if (first < 1 || first > total || (order != "order" && order != "shuffle" && order != "repeat")
				|| !(body["rows"] is object[] rows))
			{
				return null;
			}
			if (rows.Length < 1 || rows.Length > Math.Min(QueueLimit, total - first + 1))
			{
				return null;
			}
			foreach (object row in rows)
			{
				if (!(row is string title) || title != RoomHex.Text(title, 56))
				{
					return null;
				}
			}
		}
		if (Controls.ContainsKey(kind))
		{
			if (timestamp < now - ControlMs)
			{
				return null;
			}
			if ((kind == "sync_get" || kind == "suggest" || kind == "skip_vote" || kind == "handoff_ready") && role != "guest")
			{
				return null;
			}
			if ((kind == "suggest_result" || kind == "vote_status" || kind == "settings"
				|| kind == "title" || kind == "queue_page" || kind == "handoff") && role != "host")
			{
				return null;
			}
			if (kind != "handoff" && body.ContainsKey("song") && !RoomHex.Hex(RoomJson.Str(body["song"]), 1, 18, "[1-9][0-9]{0,17}"))
			{
				return null;
			}
			if (body.ContainsKey("epoch") && (!RoomJson.IsInt(body["epoch"])
				|| RoomJson.Long(body["epoch"]) < 0 || RoomJson.Long(body["epoch"]) >= 4294967296L))
			{
				return null;
			}
			if (kind == "suggest" && (RoomJson.Str(body["title"]).Length == 0
				|| RoomJson.Str(body["title"]) != RoomHex.Text(body["title"], 56)))
			{
				return null;
			}
			if (kind == "suggest_result" && (!string.Equals(RoomJson.Str(body["recipient"]), room.Sender, StringComparison.Ordinal)
				|| !RoomHex.Hex(RoomJson.Str(body["request"]), 24, 24) || !(body["accepted"] is bool)))
			{
				return null;
			}
			if (kind == "vote_status" && (!(body["enabled"] is bool) || !RoomJson.IsInt(body["count"])
				|| !RoomJson.IsInt(body["needed"]) || RoomJson.Long(body["count"]) < 0
				|| RoomJson.Long(body["count"]) > 32 || RoomJson.Long(body["needed"]) < 2
				|| RoomJson.Long(body["needed"]) > 32))
			{
				return null;
			}
			if (kind == "settings" && Controls["settings"].Any(field => !(body[field] is bool)))
			{
				return null;
			}
			if (kind == "chat" && (RoomJson.Str(body["text"]).Length == 0
				|| RoomJson.Str(body["text"]) != RoomHex.Text(body["text"], ChatLimit)))
			{
				return null;
			}
			if (kind == "title" && RoomJson.Str(body["title"]) != RoomHex.Text(body["title"], TitleLimit))
			{
				return null;
			}
			if (kind == "handoff")
			{
				string invite = RoomJson.Str(body["invitation"]);
				if (!RoomHex.Hex(invite, 96, 96)
					|| string.Equals(invite.Substring(32), room.HostFingerprint, StringComparison.Ordinal)
					|| RoomJson.Str(body["room_title"]) != RoomHex.Text(body["room_title"], TitleLimit)
					|| RoomJson.Str(body["track_title"]) != RoomHex.Text(body["track_title"], 96)
					|| RoomJson.Str(body["artist"]) != RoomHex.Text(body["artist"], 64)
					|| !(body["listed"] is bool) || !(body["requests"] is bool) || !(body["review"] is bool)
					|| !(body["voting"] is bool) || !(body["playing"] is bool)
					|| !RoomJson.IsInt(body["position_ms"])
					|| RoomJson.Long(body["position_ms"]) < 0 || RoomJson.Long(body["position_ms"]) > 86400000
					|| !(body["tracks"] is object[] tracks) || tracks.Length > HandoffQueueLimit)
				{
					return null;
				}
				string order = RoomJson.Str(body["order"]);
				if (order != "order" && order != "shuffle" && order != "repeat")
				{
					return null;
				}
				string song = RoomJson.Str(body["song"]);
				if (song != "" && !RoomHex.Hex(song, 1, 18, "[1-9][0-9]{0,17}"))
				{
					return null;
				}
				bool found = false;
				foreach (object track in tracks)
				{
					if (!(track is string id) || !RoomHex.Hex(id, 1, 18, "[1-9][0-9]{0,17}"))
					{
						return null;
					}
					if (string.Equals(id, song, StringComparison.Ordinal))
					{
						found = true;
					}
				}
				if (song != "" && !found)
				{
					return null;
				}
			}
			if (kind == "queue_page" && !string.Equals(RoomJson.Str(body["recipient"]), room.Sender, StringComparison.Ordinal))
			{
				return null;
			}
		}
		string publicText = RoomJson.Str(body["public"]);
		string signatureText = RoomJson.Str(body["signature"]);
		if (publicText.Length != 96 || signatureText.Length != 88)
		{
			return null;
		}
		var signed = new Dictionary<string, object>(body);
		signed.Remove("mac");
		if (!string.Equals(mac, RoomHex.Lower(RoomHex.Hmac(room.Shared, RoomJson.Bytes(signed))), StringComparison.Ordinal))
		{
			return null;
		}
		// A cheap early-out before the crypto; SeenNonces locks every access, so the atomic add
		// below is what decides a replay the other thread recorded while this one verified.
		if (_seen.Contains(nonce))
		{
			return null;
		}
		byte[] publicBlob = RoomHex.DecodeBase64(publicText, 72);
		byte[] signature = RoomHex.DecodeBase64(signatureText, 64);
		if (publicBlob == null || signature == null)
		{
			return null;
		}
		string identity = RoomHex.Sha256(publicBlob);
		if (!string.Equals(identity.Substring(0, 16), sender, StringComparison.Ordinal)
			|| (identity == room.HostFingerprint) != (role == "host"))
		{
			return null;
		}
		signed.Remove("signature");
		signed["public"] = publicText;
		if (!RoomKey.Verify(publicBlob, signature, RoomJson.Bytes(signed)))
		{
			return null;
		}
		if (!_seen.TryAdd(nonce))
		{
			return null;
		}
		var packet = new RoomPacket(body) { Identity = identity };
		return packet;
	}

	/// <summary>Drop nonces older than the presence window so a long session cannot grow the
	/// de-duplication set without bound. Called by the room tick, not by every packet.</summary>
	public void Prune(long now)
	{
		// Nonces carry their own arrival stamps, so the room tick drops only the ones that
		// really aged out instead of clearing a busy room's whole replay history.
		_seen.Prune(now);
	}
}

/// <summary>The public lobby (1.3.0) is a v=1 signed listing on a single global topic. Unlike a
/// room packet it is not encrypted; anyone can read it, so only the host is allowed to publish.</summary>
internal sealed class RoomListing
{
	public readonly string Invitation;
	public readonly bool Visible;
	public readonly string Host;
	public readonly int Members;
	public readonly string Track;
	public readonly string Title;
	public readonly long Time;

	public RoomListing(Dictionary<string, object> body)
	{
		Invitation = RoomJson.Str(body["invitation"]);
		Visible = body["visible"] is bool b && b;
		Host = RoomJson.Str(body["host"]);
		Members = RoomJson.IsInt(body["members"]) ? (int)RoomJson.Long(body["members"]) : 0;
		Track = RoomJson.Str(body["track"]);
		Title = RoomJson.Str(body["title"]);
		Time = RoomJson.IsInt(body["time_ms"]) ? RoomJson.Long(body["time_ms"]) : 0L;
	}

	public static string Build(RoomIdentity room, bool visible, string name, int members, string track, string title)
	{
		var body = new Dictionary<string, object>
		{
			{ "v", 1 },
			{ "invitation", room.Invitation },
			{ "visible", visible },
			{ "host", RoomHex.Text(name, 48) },
			{ "members", Math.Max(1, Math.Min(32, members)) },
			{ "track", RoomHex.Text(track, 64) },
			{ "title", RoomHex.Text(title, RoomPacket.TitleLimit) },
			{ "time_ms", RoomPacket.Now() },
			{ "public", RoomHex.Encode(room.Key.Public) }
		};
		body["signature"] = RoomHex.Encode(room.Key.Sign(RoomJson.Bytes(body)));
		return RoomJson.Encode(body);
	}

	public static RoomListing Accept(string payload, long now)
	{
		if (payload == null || Encoding.UTF8.GetByteCount(payload) > 2048)
		{
			return null;
		}
		Dictionary<string, object> body = RoomJson.Parse(payload);
		if (body == null)
		{
			return null;
		}
		var expected = new HashSet<string>(StringComparer.Ordinal)
		{
			"v", "invitation", "visible", "host", "members", "track", "time_ms", "public", "signature"
		};
		if (!body.ContainsKey("title"))
		{
			body["title"] = "";
		}
		if (body.Count != expected.Count + 1 || expected.Any(key => !body.ContainsKey(key)))
		{
			return null;
		}
		string invitation = RoomJson.Str(body["invitation"]);
		if (!RoomHex.Hex(invitation, 96, 96) || !(body["v"] is int v) || v != 1
			|| !(body["visible"] is bool) || !RoomJson.IsInt(body["time_ms"])
			|| !RoomJson.IsInt(body["members"]))
		{
			return null;
		}
		long time = RoomJson.Long(body["time_ms"]);
		int members = (int)RoomJson.Long(body["members"]);
		if (time < now - 125000 || time > now + 4000 || members < 1 || members > 32
			|| RoomJson.Str(body["host"]) != RoomHex.Text(body["host"], 48)
			|| RoomJson.Str(body["track"]) != RoomHex.Text(body["track"], 64)
			|| RoomJson.Str(body["title"]) != RoomHex.Text(body["title"], RoomPacket.TitleLimit)
			|| !(body["public"] is string publicText) || publicText.Length != 96
			|| !(body["signature"] is string signatureText) || signatureText.Length != 88)
		{
			return null;
		}
		byte[] publicBlob = RoomHex.DecodeBase64(publicText, 72);
		byte[] signature = RoomHex.DecodeBase64(signatureText, 64);
		if (publicBlob == null || signature == null
			|| !string.Equals(RoomHex.Sha256(publicBlob), invitation.Substring(32), StringComparison.Ordinal))
		{
			return null;
		}
		body.Remove("signature");
		bool ok = RoomKey.Verify(publicBlob, signature, RoomJson.Bytes(body));
		body["signature"] = signatureText;
		return ok ? new RoomListing(body) : null;
	}
}

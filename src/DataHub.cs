using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Hd2Qd.HD2Music;

/// <summary>
/// Answers the mod's Data Hub handshake from the pack's own .stream file. The mod drops
/// hd2_music_start.dat; we answer hd2_music_data.dat with the .stream verbatim and
/// hd2_music_ready.dat with the request echoed. Nothing is decrypted here — the mod
/// decrypts the stream itself, so this class only moves bytes it can prove are genuine.
///
/// Recovered from 1.2.6's authorize(), whose source ships encrypted but is unsealed by
/// ncm_session_loader.py; see docs/data-hub-handshake.md. 1.2.5 and older ship a
/// zero-byte .stream and load their body straight from the patch, so this stays idle.
/// </summary>
sealed partial class DataHub
{
	sealed class Payload
	{
		public string Session;

		public string Version;

		public long Size;

		public string Digest;

		// The helper manifest's unlock_digest: sha256(Unlock) must equal it. Imported rows
		// pin it from the release ZIP the user explicitly chose; that selection is the trust
		// anchor here — the manifest's own signature is not authenticated by this plugin.
		public string UnlockDigest;

		// Every build since 1.2.7 takes bytes 8..39 of data.dat as key material. The helper
		// overwrites that header with a bundled unlock before replying; the raw .stream
		// cannot work.
		public byte[] Unlock;

		public string UnlockedDigest;

		// 1.5.0 uses the same stream but delivers unlock in a signed receipt instead of in the
		// data header. Its Known row deliberately has no Unlock until the user imports a ZIP.
		public bool Rust2;

		// 1.5.3 keeps the 1.5.0 receipt envelope but the game shell pins a different channel key.
		// It is per handshake row, not per session string parsing, so older rows stay untouched.
		public bool Extended;

		// The channel key the shell pins for this build's HD2R2 receipt. 1.5.0 has no row key and
		// falls back to the original 1.5.0 constant; 1.5.3/1.5.4 pin their own keys.
		public string ChannelKeyHex;
	}

	// stream_size and stream_digest, read from the helper manifest in each version's release ZIP
	static readonly Payload[] Known =
	{
		new Payload
		{
			Session = "4611eedcff5adcb7ba9a36cb",
			Version = "1.2.6",
			Size = 154907L,
			Digest = "0cda0f57f6fc3f2f152b4fb36312bd599450cdb1fa2dab601d1c80906a8ff1d4"
		},
		new Payload
		{
			Session = "b47b8bca95c7b43374b34f41",
			Version = "1.2.7",
			Size = 166097L,
			Digest = "8592e8c576df733aca98146f25c17f75fe85b4725058d1d9fd2fe144ffa0b134",
			Unlock = new byte[]
			{
				0xa6, 0x5c, 0xc6, 0x02, 0xea, 0x13, 0x13, 0x60, 0x1e, 0x04, 0xd9, 0xbb,
				0x4d, 0x4a, 0xd2, 0xee, 0x5a, 0x89, 0x5c, 0x6b, 0xc1, 0x0d, 0xf7, 0x69,
				0xa2, 0x6e, 0xe5, 0xea, 0xf1, 0x5d, 0xc0, 0x5f
			},
			UnlockedDigest = "4d975b059f02fd20de33d1de6de335e73bbf82a529c210742ca7fa6fb93fe9d9"
		},
		new Payload
		{
			Session = "7dea08078b415ba5837cd776",
			Version = "1.2.9",
			Size = 189851L,
			Digest = "981387e41ea6c6e08411ef98848c284df673246fd05110ba55c515fd23cbcf01",
			Unlock = new byte[]
			{
				0x03, 0xb7, 0xe7, 0xf6, 0x11, 0x21, 0x6a, 0xa6, 0xd3, 0xf8, 0x15, 0xa3,
				0x68, 0x0f, 0x78, 0x6d, 0x11, 0x2e, 0x83, 0xa2, 0x6e, 0xfc, 0xf4, 0xb5,
				0xb5, 0x83, 0x3b, 0x2f, 0x7d, 0x99, 0x55, 0x5d
			},
			UnlockedDigest = "dd023f42acc521cd8833820bd44902c85f711810f7b37ace66095fe8059146de"
		},
		new Payload
		{
			Session = "3d45ee8ae0aafbe21a5d96cf",
			Version = "1.3.0",
			Size = 187144L,
			Digest = "72bfdee9a9d52ba71e1b21d2bfbcd2fbb3dbb711b08b916c840f869cbd1afc4e",
			Unlock = new byte[]
			{
				0x3b, 0x06, 0xc0, 0xbb, 0xf5, 0x67, 0x14, 0x07, 0x80, 0xc5, 0x7e, 0x24,
				0x8f, 0xbe, 0x1f, 0xc6, 0xe0, 0x12, 0xfa, 0x2b, 0xd1, 0x3c, 0xe1, 0xbe,
				0x36, 0x94, 0xb3, 0xc7, 0xdf, 0x0d, 0xd2, 0x3e
			},
			UnlockedDigest = "7e3a23902f821cae306d0dc753b4c8c837e5d2f1ed35bb43f3c1e2ca335c4e0c"
		},
		new Payload
		{
			Session = "70909d96cbf1cec5555cec47",
			Version = "1.3.5",
			Size = 199205L,
			Digest = "7d2df4115aa9ac5b7b41f14f4235a176f73eaf8deb5bfd981c29fa5c8da12c8f",
			Unlock = new byte[]
			{
				0x8f, 0xba, 0xcd, 0xb1, 0xb2, 0xc2, 0x06, 0xff, 0x18, 0x8e, 0x86, 0x8a,
				0xc1, 0xc1, 0xc0, 0xc7, 0x7d, 0x1f, 0x68, 0x3a, 0x4e, 0x03, 0xf2, 0x0c,
				0x5f, 0xff, 0xfe, 0x7f, 0x34, 0x03, 0xd9, 0x37
			},
			UnlockedDigest = "04cf821de922e13755d9f9ee8cd4e05902b5be8432330664ebcf2c28ad1e569c"
		},
		new Payload
		{
			Session = "3b9834fb0d87ce46ba92dfb1",
			Version = "1.3.7",
			Size = 240465L,
			Digest = "d3b6a8843ce84d327445c5b7b128d62e6c9dac3e77fd7de533c978b464d8909f",
			Unlock = new byte[]
			{
				0xfd, 0x8a, 0x79, 0x80, 0xf4, 0x87, 0xdf, 0x9c, 0xeb, 0xfe, 0xd1, 0x33,
				0x4c, 0x3a, 0xef, 0x3b, 0xe0, 0xbb, 0x60, 0x77, 0x60, 0xda, 0x02, 0x63,
				0x47, 0x80, 0x08, 0x2c, 0x8b, 0x69, 0xb2, 0x91
			},
			UnlockedDigest = "5193e35aed3274d1d56649a50c7fae595ab01f3926e8bc4ce4a066569a98134a"
		},
		new Payload
		{
			Session = "2c4ca020b6b724917e873fe8",
			Version = "1.3.9",
			Size = 232599L,
			Digest = "5e84c44513d2471e856bb69378b19673827cdd44780ced808c38364f55c916b4",
			Unlock = new byte[]
			{
				0xa7, 0x7a, 0x3f, 0xc0, 0x91, 0xaf, 0x46, 0xa6, 0xdf, 0x2f, 0xf2, 0x50,
				0x28, 0xfd, 0x06, 0x5f, 0x46, 0xb4, 0xe6, 0x8c, 0x0a, 0x78, 0x61, 0xba,
				0x8f, 0x8d, 0xba, 0xc7, 0x6e, 0x05, 0x3a, 0x8c
			},
			UnlockedDigest = "cadd8f640a3910f8a8eb5c2c93bb48b3c2b53528371fcd49f85e25718255afb1"
		},
		new Payload
		{
			Session = "15116804c3fe493b73ce96db",
			Version = "1.4.0",
			Size = 299444L,
			Digest = "64c9df9b9998816fb77b8ef91ffe7ff2fc29105cd74c7bf0191f40c12c3bb09e",
			Unlock = new byte[]
			{
				0x4f, 0xd4, 0xe9, 0xa5, 0x3a, 0x99, 0xf0, 0x86, 0x77, 0x06, 0x84, 0xa5,
				0x98, 0x09, 0x58, 0xd5, 0x2b, 0x19, 0x24, 0x3e, 0x2f, 0x01, 0xda, 0xe5,
				0xfe, 0xaf, 0x52, 0xdc, 0x4e, 0x4c, 0x1e, 0x66
			},
			UnlockedDigest = "92a749461dcc37ea2d3f5530f186c4d8c695194d9c8442d5a9d24816df168ab5"
		},
		new Payload
		{
			Session = "f1cf0ce90f76fb1f01814a70",
			Version = "1.5.0",
			Size = 348069L,
			Digest = "b9d43a35fd8917ff78aab6d00a4ca0374ea9c7984e57e9962efabc1c7472e536",
			Rust2 = true
		},
		new Payload
		{
			Session = "f3e2d492cac28f23",
			Version = "1.5.3",
			Size = 354386L,
			Digest = "e580647aa1b287f031b8eacc5b5367e70cb6686673ac7510f66677304572e9e9",
			// Recovered from the 1.5.3 helper: sha256(Unlock) is the manifest's unlock_digest.
			// Unlike 1.5.0 this row carries the key itself, so a shell with no imported
			// unlocks.json row still gets a receipt.
			Unlock = new byte[]
			{
				0xf7, 0xd0, 0x09, 0xaf, 0x8d, 0x99, 0xdd, 0xf6, 0xaa, 0xb3, 0x30, 0x97,
				0x3f, 0x45, 0x06, 0x71, 0x5f, 0xda, 0x52, 0xe9, 0xcb, 0xbd, 0x0d, 0x72,
				0x51, 0x47, 0x01, 0x79, 0xe1, 0x62, 0xc5, 0xa9
			},
			UnlockDigest = "41262a5c6472a33a2d2d260ee4c43f6dbf724c822a0e6423c926aff1666d122d",
			Rust2 = true,
			Extended = true,
			ChannelKeyHex = Rust2Receipt.ExtendedChannelKeyHex
		},
		new Payload
		{
			Session = "17ffad3ac90cc79762e20042",
			Version = "1.5.4",
			Size = 380382L,
			Digest = "08aeaea961f68cc690734cf1984645b2125e2dd8f9c9a3b9a629c567ca8e0407",
			Unlock = new byte[]
			{
				0x94, 0x55, 0x2c, 0xd6, 0x9c, 0x9a, 0x84, 0x46, 0x9c, 0x96, 0x6a, 0x47,
				0xcc, 0x73, 0x55, 0x43, 0x60, 0xe5, 0x83, 0x26, 0x25, 0x6e, 0x3c, 0xa8,
				0x71, 0xca, 0x40, 0xfb, 0xa9, 0x91, 0x8e, 0x06
			},
			UnlockDigest = "94f72c6b8c846b6557884e6be93a555353bee408f86f066281d41a6f69ce466f",
			Rust2 = true,
			Extended = true,
			ChannelKeyHex = Rust2Receipt.Extended154ChannelKeyHex
		},
		new Payload
		{
			Session = "bf30acc9dd7e061f17d65e45",
			Version = "1.5.6",
			Size = 382363L,
			Digest = "c3b039548ac9783bc97177a1ddbcf232a1f0dd0e0447e770cdbd7431b425e96c",
			Unlock = new byte[]
			{
				0x87, 0xbf, 0x4f, 0xd8, 0x57, 0xac, 0xa3, 0xc0, 0xc4, 0xed, 0xc1, 0x53,
				0xad, 0x12, 0x33, 0x65, 0x3c, 0x21, 0x4a, 0x34, 0x54, 0x45, 0x09, 0x4d,
				0x38, 0x02, 0x56, 0x0b, 0xf5, 0x2d, 0x71, 0x35
			},
			UnlockDigest = "ec8530c55a2da0a0622c71d44c42c91bc153022f7f81307fb61be31a808bbbc4",
			Rust2 = true,
			Extended = true,
			ChannelKeyHex = Rust2Receipt.Extended156ChannelKeyHex
		},
		new Payload
		{
			Session = "ecad73a94ead3e0b8a438f78",
			Version = "1.5.7",
			Size = 443207L,
			Digest = "6bd8e92e0e776ef3ed63b114545dae1acb56a99c8cda1048bf12ce1f74fc636f",
			Unlock = new byte[]
			{
				0x26, 0x84, 0x6b, 0x0b, 0xf2, 0x11, 0xad, 0x60, 0xd9, 0x0e, 0x3f, 0xfd,
				0xa6, 0xb5, 0x05, 0x8d, 0xc4, 0x9c, 0x1c, 0xdf, 0xa6, 0xb9, 0x84, 0x04,
				0x22, 0xac, 0x76, 0x43, 0xd5, 0x3a, 0x40, 0x99
			},
			UnlockDigest = "d5853582b550f2908a6266d2c09cc183e36bb5be1fb4338e4db1458d9597e89f",
			Rust2 = true,
			Extended = true,
			ChannelKeyHex = Rust2Receipt.Extended157ChannelKeyHex
		}
	};

	const int MaxPayload = 1048576;

	const string ProtocolMarker = "hd2qd_mod_protocol.txt";

	readonly string _root;

	readonly string _rustRoot;

	readonly string _rustModRoot;

	readonly Func<int> _pid;

	readonly Action<string> _onResult;

	readonly object _stateLock = new object();

	string _approved;

	// Raised by the import Task thread, consumed by Peek on the engine state thread. The
	// import thread must never touch _approved/_media/_mediaSession/_nextScan itself: Tick
	// owns them, and a reset landing mid-tick would be overwritten or null _media mid-delivery.
	bool _redeliver;

	string _session;

	string _modVersion;

	string _pendingRequest;

	bool _rust2;

	string _importStage;

	int _importPercent;

	int _importBusy;

	byte[] _media;

	string _mediaSession;

	DateTime _nextScan;

	DateTime _nextModInstalledScan;

	bool _modInstalled;

	DateTime _nextRust2DeployScan;

	// What the visible deployed 9ba626afa44a3aa3.patch_*.stream says about the installed
	// build: a Rust2 row size, a legacy row size, or nothing recognizable. Only Legacy
	// proves the 1.5.x mod is gone; Unknown (e.g. a manual deploy in the game folder while
	// the game is closed) keeps trusting marker/receipt evidence.
	DeployedBuild _deployedBuild;

	enum DeployedBuild
	{
		Unknown,
		Rust2,
		Legacy
	}

	/// <summary>Test seam: when set, library scanning reads only these folders.</summary>
	internal static string[] LibrariesOverride;

	/// <summary>The manager's settings folder as its host names it; the default covers a
	/// plugin opened outside a manager.</summary>
	internal static string HomeOverride;

	DateTime _nextPresenceScan;

	ModPresence _presence;

	string _note;

	bool _handshaked;

	int _handshakePid;

	public string Note
	{
		get
		{
			return _note;
		}
	}

	/// <summary>Version resolved from the session in the mod's current handshake request.</summary>
	public string ModVersion
	{
		get
		{
			lock (_stateLock)
			{
				return _modVersion ?? "";
			}
		}
	}

	public string ImportStage
	{
		get
		{
			lock (_stateLock)
			{
				return _importStage ?? "";
			}
		}
	}

	public int ImportPercent
	{
		get
		{
			lock (_stateLock)
			{
				return _importPercent;
			}
		}
	}

	public bool ImportBusy => Volatile.Read(ref _importBusy) != 0;

	internal object StateLock => _stateLock;

	internal Action<string> OnResult => _onResult;

	/// <summary>
	/// True once we have answered a handshake for the game process that is running now. A
	/// new session has a new pid, so the flag lapses by itself instead of leaking across
	/// restarts; see GameWatch.Modern for why this counts as "the mod is alive".
	/// </summary>
	public bool Handshaked
	{
		get
		{
			return _handshaked && (_handshakePid <= 0 || _handshakePid == _pid());
		}
	}

	/// <summary>
	/// True when the mod's deployed patch is on disk — in the running game's data folder or
	/// in a configured library. This is disk presence, not proof the mod loaded: 1.2.6+ keeps
	/// its body behind the handshake, so liveness is Handshaked/GameWatch.Beat instead. The
	/// result is cached for one second because the status bar asks on every 300 ms refresh.
	/// </summary>
	public bool ModInstalled
	{
		get
		{
			if (DateTime.UtcNow >= _nextModInstalledScan)
			{
				_modInstalled = ScanModInstalled();
				_nextModInstalledScan = DateTime.UtcNow.AddSeconds(1.0);
			}
			return _modInstalled;
		}
	}

	/// <summary>Whether the manager's library holds the mod, has it on, and the game's data
	/// folder has its patch. Cached for one second because the status bar reads it every
	/// 300 ms. Known is false while the library is unreadable, so the status bar can keep
	/// its disk-only fallback instead of claiming the mod is missing.</summary>
	public bool ModManagerKnown => Presence.Known;

	public bool ModInLibrary => Presence.InLibrary;

	public bool ModEnabled => Presence.Enabled;

	public bool ModDeployed => Presence.Deployed;

	ModPresence Presence
	{
		get
		{
			if (DateTime.UtcNow >= _nextPresenceScan)
			{
				_presence = ModPresence.Read(HomeOverride ?? Util.SettingsHome, GameDataDir(_pid != null ? _pid() : 0));
				_nextPresenceScan = DateTime.UtcNow.AddSeconds(1.0);
			}
			return _presence ?? new ModPresence();
		}
	}

	public DataHub(string root, Func<int> pid) : this(root, null, null, pid, null)
	{
	}

	public DataHub(string root, Func<int> pid, Action<string> onResult) : this(root, null, null, pid, onResult)
	{
	}

	public DataHub(string root, string rustRoot, string rustModRoot, Func<int> pid, Action<string> onResult)
	{
		_root = root;
		_rustRoot = rustRoot;
		_rustModRoot = rustModRoot;
		_pid = pid;
		_onResult = onResult;
	}

	/// <summary>The directory whose ncm_* files the current mod version reads.</summary>
	public string ModRoot => _rust2 ? (_rustModRoot ?? _root) : _root;

	/// <summary>True while a 1.5.0 stream and unlock are ready but the receipt is still pending.</summary>
	public bool Rust2Pending
	{
		get
		{
			Payload row = FindRow(_session);
			return _rust2 && _session != null && _media != null && row != null
				&& row.Unlock != null && !Handshaked;
		}
	}

	// Older rows pin the full 24-hex handshake session. The 1.5.3 shell appends a per-run
	// suffix to its 16-hex build prefix, so that row pins the prefix and matches by prefix.
	static bool SameSession(string pinned, string offered)
	{
		if (string.IsNullOrEmpty(pinned) || string.IsNullOrEmpty(offered)
			|| offered.Length < pinned.Length)
		{
			return false;
		}
		return string.Compare(pinned, 0, offered, 0, pinned.Length, StringComparison.OrdinalIgnoreCase) == 0;
	}

	Payload FindRow(string session)
	{
		if (string.IsNullOrEmpty(session))
		{
			return null;
		}
		foreach (Payload item in Rows())
		{
			if (SameSession(item.Session, session))
			{
				return item;
			}
		}
		return null;
	}

	static Payload KnownRow(string session)
	{
		if (string.IsNullOrEmpty(session))
		{
			return null;
		}
		foreach (Payload item in Known)
		{
			if (SameSession(item.Session, session))
			{
				return item;
			}
		}
		return null;
	}

	string ResolveVisibleVersion(string session)
	{
		Payload row = FindRow(session);
		if (row == null || (row.Rust2 && row.Unlock == null))
		{
			return "";
		}
		return row.Version ?? "";
	}

	/// <summary>Applies a pending import redelivery reset on the state thread (lock held). A
	/// successful import re-answers the same request; doing it here keeps every write to these
	/// four fields on the thread that reads them in Tick.</summary>
	void ConsumeRedeliver()
	{
		if (!_redeliver)
		{
			return;
		}
		_redeliver = false;
		_approved = null;
		_media = null;
		_mediaSession = null;
		_nextScan = DateTime.MinValue;
	}

	public void Peek()
	{
		string legacy = ReadRequest(_root);
		string rust = _rustRoot == null ? null : ReadRequest(_rustRoot);
		string request = null;
		string root = null;
		if (rust != null && (legacy == null || RequestStamp(_rustRoot) >= RequestStamp(_root)))
		{
			request = rust;
			root = _rustRoot;
		}
		else if (legacy != null)
		{
			request = legacy;
			root = _root;
		}
		_pendingRequest = request;
		if (request == null)
		{
			// A delivered shell stops rewriting start.dat. Keep the protocol root for this pid,
			// including after a manager restart: the game pins its data root once and never
			// asks again, so falling back to HD2Phone would strand every later F7 state write.
			string markerSession;
			bool marked = TryRust2Marker(out markerSession);
			// The official helper answers the rust2 handshake without writing our marker and the
			// shell stops rewriting start.dat after the first receipt. Keep the 1.5.x root when
			// the rust data root still holds rust2 evidence (a stale start.dat naming a Rust2
			// row, or the HD2R2 ready.dat receipt) and no deployed stream proves the installed
			// build is a legacy one. A marker whose pid no longer matches the running game is
			// rejected by TryRust2Marker and must not hide that evidence; a deployed legacy
			// stream also makes a stale marker inadmissible.
			DeployedBuild deployed = Deployment();
			bool trustedMarker = marked && deployed != DeployedBuild.Legacy;
			string evidenceSession = null;
			bool evidenced = !trustedMarker && deployed != DeployedBuild.Legacy && HasRust2Evidence(out evidenceSession);
			// A legacy handshake also sets Handshaked; only keep the rust2 root when this
			// instance was already on it, never turn a 1.2.x handshake into HD2Music.
			_rust2 = trustedMarker || evidenced || (_rust2 && Handshaked);
			lock (_stateLock)
			{
				ConsumeRedeliver();
				_session = trustedMarker ? markerSession : null;
				if (trustedMarker)
				{
					_modVersion = ResolveVisibleVersion(markerSession);
				}
				else if (!Handshaked)
				{
					_modVersion = evidenced ? ResolveVisibleVersion(evidenceSession) : null;
				}
			}
			return;
		}
		_rust2 = root != null && _rustRoot != null
			&& string.Equals(root, _rustRoot, StringComparison.OrdinalIgnoreCase);
		string asked = request.Substring(0, request.IndexOf(':'));
		lock (_stateLock)
		{
			ConsumeRedeliver();
			_session = asked;
			_modVersion = ResolveVisibleVersion(asked);
		}
	}

	static DateTime RequestStamp(string root)
	{
		try
		{
			return File.GetLastWriteTimeUtc(Path.Combine(root, "hd2_music_start.dat"));
		}
		catch
		{
			return DateTime.MinValue;
		}
	}

	bool TryRust2Marker(out string session)
	{
		session = null;
		string text = Util.ReadText(Path.Combine(_root, ProtocolMarker));
		if (string.IsNullOrEmpty(text))
		{
			return false;
		}
		string protocol = null;
		string pidText = null;
		string markedSession = null;
		foreach (string line in text.Split('\n'))
		{
			int at = line.IndexOf('=');
			if (at <= 0)
			{
				continue;
			}
			string key = line.Substring(0, at).Trim();
			string value = line.Substring(at + 1).Trim();
			if (key == "protocol") protocol = value;
			else if (key == "pid") pidText = value;
			else if (key == "session") markedSession = value;
		}
		if (protocol != "rust2" || !int.TryParse(pidText, out int pid) || !IsSession(markedSession))
		{
			return false;
		}
		// The marker is only written by a real rust2 handshake, so with the game closed it
		// still names the mod the plugin is talking to: picks and settings written between
		// sessions must stay on the 1.5.x root. A running game with a different pid is a new
		// session and must handshake on its own.
		int live = _pid();
		if (live > 0 && pid != live)
		{
			return false;
		}
		session = markedSession.ToLowerInvariant();
		return true;
	}

	bool HasRust2Evidence(out string session)
	{
		session = null;
		if (string.IsNullOrEmpty(_rustRoot) || Deployment() == DeployedBuild.Legacy)
		{
			return false;
		}
		bool evidenced = false;
		try
		{
			byte[] head = new byte[5];
			using (FileStream stream = File.OpenRead(Path.Combine(_rustRoot, "hd2_music_ready.dat")))
			{
				if (stream.Read(head, 0, head.Length) == head.Length)
				{
					string magic = Encoding.ASCII.GetString(head);
					if (magic == "HD2R2")
					{
						evidenced = true;
					}
				}
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		try
		{
			FileInfo info = new FileInfo(Path.Combine(_rustRoot, "hd2_music_start.dat"));
			if (info.Exists && info.Length > 0 && info.Length <= 128)
			{
				string text = File.ReadAllText(info.FullName, Encoding.ASCII);
				int at = text.IndexOf(':');
				if (at > 0)
				{
					string candidate = text.Substring(0, at);
					foreach (Payload item in Rows())
					{
						if (item.Rust2 && SameSession(item.Session, candidate))
						{
							session = candidate;
							return true;
						}
					}
				}
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		return evidenced;
	}

	/// <summary>Classifies the visible deployed 9ba626afa44a3aa3.patch_*.stream against the
	/// pinned rows: a Rust2 row size, a legacy row size, or nothing recognizable. The first
	/// recognized candidate decides in Candidates order (game data folder, then libraries),
	/// so a leftover library copy cannot outvote the stream installed in the game folder.
	/// Stale helper evidence or a stale marker is only rejected when a legacy stream is
	/// visibly deployed. Cached for one second like ModInstalled.</summary>
	DeployedBuild Deployment()
	{
		if (DateTime.UtcNow >= _nextRust2DeployScan)
		{
			_deployedBuild = ScanDeployedBuild();
			_nextRust2DeployScan = DateTime.UtcNow.AddSeconds(1.0);
		}
		return _deployedBuild;
	}

	DeployedBuild ScanDeployedBuild()
	{
		foreach (string path in Candidates(false))
		{
			string name = Path.GetFileName(path);
			if (!name.StartsWith("9ba626afa44a3aa3.patch_", StringComparison.OrdinalIgnoreCase)
				|| !name.EndsWith(".stream", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			long length;
			try
			{
				FileInfo info = new FileInfo(path);
				if (!info.Exists)
				{
					continue;
				}
				length = info.Length;
			}
			catch (IOException)
			{
				continue;
			}
			catch (UnauthorizedAccessException)
			{
				continue;
			}
			if (length <= 0 || length > MaxPayload)
			{
				continue;
			}
			foreach (Payload item in Rows())
			{
				if (item.Size != length)
				{
					continue;
				}
				return item.Rust2 ? DeployedBuild.Rust2 : DeployedBuild.Legacy;
			}
		}
		return DeployedBuild.Unknown;
	}

	public void Tick()
	{
		Peek();
		string request = _pendingRequest;
		if (request == null)
		{
			_approved = null;
			return;
		}
		if (string.Equals(request, _approved, StringComparison.Ordinal))
		{
			return;
		}
		string asked = request.Substring(0, request.IndexOf(':'));
		Payload row = FindRow(asked);
		if (_media != null && !string.Equals(asked, _mediaSession, StringComparison.OrdinalIgnoreCase))
		{
			_media = null;
			_mediaSession = null;
			_nextScan = DateTime.MinValue;
		}
		if (_rust2)
		{
			if (_media == null && !FindMedia(request))
			{
				_note = "找不到模组主体（HD2 Music 的 .patch_0.stream）";
				return;
			}
			if (row == null || row.Unlock == null)
			{
				_note = "未知版本，需要导入发布 ZIP";
				return;
			}
			DeliverRust2(request, row.Unlock, row.ChannelKeyHex ?? (row.Extended ? Rust2Receipt.ExtendedChannelKeyHex : null));
			return;
		}
		if (_media == null && !FindMedia(request))
		{
			// FindMedia already diagnosed the missing stream. Acknowledge clears _note on
			// success, so carry that diagnosis across the call. Only an unknown session needs
			// the import hint: importing cannot restore a stream for a version we already know.
			string missingNote = _note ?? "找不到模组主体（HD2 Music 的 .patch_0.stream）";
			Acknowledge(request);
			if (_note == null)
			{
				_note = row == null ? "未知版本，需要导入发布 ZIP" : missingNote;
			}
			return;
		}
		Deliver(request);
	}

	string ReadRequest(string root)
	{
		if (string.IsNullOrEmpty(root))
		{
			return null;
		}
		try
		{
			FileInfo info = new FileInfo(Path.Combine(root, "hd2_music_start.dat"));
			if (!info.Exists || info.Length <= 0 || info.Length > 128)
			{
				return null;
			}
			// a mod that is still waiting rewrites this file every second; an untouched one is
			// a leftover from an earlier session (an older mod, or a payload already delivered)
			// and answering it would claim a handshake nobody is waiting for
			if ((DateTime.UtcNow - info.LastWriteTimeUtc).TotalSeconds > 120.0)
			{
				return null;
			}
			string text = File.ReadAllText(Path.Combine(root, "hd2_music_start.dat"), Encoding.ASCII);
			// the mod's own reader demands "session:epoch:..." and a trailing newline
			if (!text.EndsWith("\n", StringComparison.Ordinal))
			{
				return null;
			}
			int first = text.IndexOf(':');
			int second = (first < 0) ? (-1) : text.IndexOf(':', first + 1);
			if (first <= 0 || second <= first + 1)
			{
				return null;
			}
			return text;
		}
		catch (IOException)
		{
			return null;
		}
		catch (UnauthorizedAccessException)
		{
			return null;
		}
	}

	bool FindMedia(string request)
	{
		if (DateTime.UtcNow < _nextScan)
		{
			return false;
		}
		_nextScan = DateTime.UtcNow.AddSeconds(1.0);
		string session = request.Substring(0, request.IndexOf(':'));
		Payload known = null;
		foreach (Payload item in Rows())
		{
			if (SameSession(item.Session, session))
			{
				known = item;
				break;
			}
		}
		foreach (string path in Candidates(known != null))
		{
			try
			{
				FileInfo info = new FileInfo(path);
				if (!info.Exists || info.Length <= 0 || info.Length > MaxPayload)
				{
					continue;
				}
				// a known session pins the exact build; an unknown one still gets served when
				// the bytes hash to a digest we trust, so a patch bump does not break delivery
				if (known != null && info.Length != known.Size)
				{
					continue;
				}
				byte[] data = File.ReadAllBytes(path);
				if (data.Length <= 0 || data.Length > MaxPayload)
				{
					continue;
				}
				string digest = Hash(data);
				if (!Trusted(digest))
				{
					continue;
				}
				// Trusted() can accept an imported row for the same session. A known session
				// still pins one exact build: another build's stream must never be delivered.
				if (known != null && !string.Equals(digest, known.Digest, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				// the helper does not reply with the bare stream: it swaps the 32-byte header
				// for the unlocked key before writing data.dat. Every shell since 1.2.7 reads
				// that header as key material, so a raw stream decrypts to garbage and the
				// body gives up silently. Refuse anything that does not hash to the pin.
				if (known != null && !known.Rust2 && known.Unlock != null)
				{
					if (data.Length < 8 + known.Unlock.Length)
					{
						continue;
					}
					data = (byte[])data.Clone();
					Buffer.BlockCopy(known.Unlock, 0, data, 8, known.Unlock.Length);
					if (!string.Equals(Hash(data), known.UnlockedDigest, StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
				}
				_media = data;
				_mediaSession = session;
				_note = null;
				return true;
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}
		_note = "找不到模组主体（HD2 Music 的 .patch_0.stream）";
		return false;
	}

	bool Trusted(string digest)
	{
		foreach (Payload item in Rows())
		{
			if (string.Equals(item.Digest, digest, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	IEnumerable<string> Candidates(bool includeCache)
	{
		string game = GameDataDir(_pid());
		if (game != null)
		{
			foreach (string path in Sorted(game, "*.patch_*.stream"))
			{
				yield return path;
			}
		}
		foreach (string library in Libraries())
		{
			foreach (string folder in Directories(library, "*HD2 Music*"))
			{
				string data = Path.Combine(folder, "data");
				foreach (string path in Sorted(data, "*.patch_*.stream"))
				{
					yield return path;
				}
			}
		}
		if (includeCache)
		{
			string cache = Path.Combine(_root, "hd2_music_stream.bin");
			if (File.Exists(cache))
			{
				yield return cache;
			}
		}
	}

	/// <summary>
	/// Arsenal writes a zero-byte .stream next to the deployed patch, so the library copy is
	/// the one that still holds the body. The manager's own config names the folders.
	/// </summary>
	IEnumerable<string> Libraries()
	{
		List<string> found = new List<string>();
		if (LibrariesOverride != null)
		{
			found.AddRange(LibrariesOverride);
			return found;
		}
		string config = Path.Combine(Util.SettingsHome, "config.json");
		string raw = Util.ReadText(config);
		if (raw != null)
		{
			foreach (string value in JsonStrings(raw, "library_folders"))
			{
				found.Add(value);
			}
			foreach (string value in JsonStrings(raw, "mods_dir"))
			{
				found.Add(value);
			}
		}
		string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
		found.Add(Path.Combine(documents, "Helldivers2", "mods"));
		found.Add(Path.Combine(documents, "Helldivers2", "library"));
		return found;
	}

	static IEnumerable<string> JsonStrings(string json, string key)
	{
		int at = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
		if (at < 0)
		{
			yield break;
		}
		int colon = json.IndexOf(':', at);
		if (colon < 0)
		{
			yield break;
		}
		int i = colon + 1;
		while (i < json.Length)
		{
			char c = json[i];
			if (c == ']')
			{
				yield break;
			}
			if (c != '"')
			{
				i++;
				continue;
			}
			StringBuilder builder = new StringBuilder();
			i++;
			while (i < json.Length && json[i] != '"')
			{
				if (json[i] == '\\' && i + 1 < json.Length)
				{
					i++;
					builder.Append(json[i] == '\\' ? '\\' : json[i]);
				}
				else
				{
					builder.Append(json[i]);
				}
				i++;
			}
			i++;
			yield return builder.ToString();
		}
	}

	static IEnumerable<string> Sorted(string folder, string pattern)
	{
		string[] files;
		try
		{
			if (!Directory.Exists(folder))
			{
				return new string[0];
			}
			files = Directory.GetFiles(folder, pattern);
		}
		catch (IOException)
		{
			return new string[0];
		}
		catch (UnauthorizedAccessException)
		{
			return new string[0];
		}
		Array.Sort(files, StringComparer.OrdinalIgnoreCase);
		return files;
	}

	/// <summary>Same contract as Sorted, but for a folder pattern. Library mods are
	/// directories named *HD2 Music*, so GetFiles can never find them.</summary>
	static IEnumerable<string> Directories(string folder, string pattern)
	{
		string[] folders;
		try
		{
			if (!Directory.Exists(folder))
			{
				return new string[0];
			}
			folders = Directory.GetDirectories(folder, pattern);
		}
		catch (IOException)
		{
			return new string[0];
		}
		catch (UnauthorizedAccessException)
		{
			return new string[0];
		}
		Array.Sort(folders, StringComparer.OrdinalIgnoreCase);
		return folders;
	}

	/// <summary>
	/// A deployed mod is a patch file in the game's data folder or in a *HD2 Music* library
	/// folder. The plugin's own hd2_music_stream.bin cache is deliberately not a hit: having
	/// once served a payload is not the same as the game having the mod installed.
	/// </summary>
	bool ScanModInstalled()
	{
		if (HasAny(GameDataDir(_pid()), "9ba626afa44a3aa3.patch_*"))
		{
			return true;
		}
		foreach (string library in Libraries())
		{
			foreach (string folder in Directories(library, "*HD2 Music*"))
			{
				if (HasAny(Path.Combine(folder, "data"), "*.patch_*"))
				{
					return true;
				}
			}
		}
		return false;
	}

	static bool HasAny(string folder, string pattern)
	{
		if (folder == null)
		{
			return false;
		}
		foreach (string file in Sorted(folder, pattern))
		{
			return true;
		}
		return false;
	}

	void Deliver(string request)
	{
		try
		{
			Util.AtomicWrite(Path.Combine(_root, "hd2_music_data.dat"), _media);
			Acknowledge(request);
		}
		catch (IOException error)
		{
			_note = "无法交付模组主体：" + error.Message;
		}
		catch (UnauthorizedAccessException error2)
		{
			_note = "无法交付模组主体：" + error2.Message;
		}
	}

	void DeliverRust2(string request, byte[] unlock, string channelKeyHex)
	{
		try
		{
			byte[] data = (byte[])_media.Clone();
			for (int i = 8; i < 40; i++)
			{
				data[i] = 0;
			}
			Util.AtomicWrite(Path.Combine(_rustRoot, "hd2_music_data.dat"), data);
			byte[] requestBytes = Encoding.ASCII.GetBytes(request);
			byte[] nonce = Rust2Receipt.RandomNonce();
			byte[] receipt = channelKeyHex == null
				? Rust2Receipt.Seal(unlock, requestBytes, nonce)
				: Rust2Receipt.Seal(unlock, requestBytes, nonce, channelKeyHex);
			Util.AtomicWrite(Path.Combine(_rustRoot, "hd2_music_ready.dat"), receipt);
			string session = request.Substring(0, request.IndexOf(':')).ToLowerInvariant();
			Util.AtomicWrite(Path.Combine(_root, ProtocolMarker),
				"protocol=rust2\npid=" + _pid().ToString(System.Globalization.CultureInfo.InvariantCulture)
				+ "\nsession=" + session + "\n");
			_approved = request;
			_handshaked = true;
			_handshakePid = _pid();
			_note = null;
		}
		catch (IOException error)
		{
			_note = "无法交付模组主体：" + error.Message;
		}
		catch (UnauthorizedAccessException error2)
		{
			_note = "无法交付模组主体：" + error2.Message;
		}
		catch (ArgumentException error3)
		{
			// An unknown channel key would otherwise escape Tick's swallowing loop and leave
			// no note and no handshake at all.
			_note = "无法交付模组主体：" + error3.Message;
		}
	}

	void Acknowledge(string request)
	{
		try
		{
			Util.AtomicWrite(Path.Combine(_root, "hd2_music_ready.dat"), Encoding.ASCII.GetBytes(request));
			// The legacy handshake means the installed mod is the 1.2.x one: drop the rust2
			// marker and any rust2 evidence so a closed game and later restarts resolve HD2Phone again.
			try
			{
				File.Delete(Path.Combine(_root, ProtocolMarker));
				if (!string.IsNullOrEmpty(_rustRoot))
				{
					File.Delete(Path.Combine(_rustRoot, "hd2_music_start.dat"));
					File.Delete(Path.Combine(_rustRoot, "hd2_music_ready.dat"));
				}
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
			_approved = request;
			_handshaked = true;
			_handshakePid = _pid();
			_note = null;
		}
		catch (IOException error)
		{
			_note = "无法交付模组主体：" + error.Message;
		}
		catch (UnauthorizedAccessException error2)
		{
			_note = "无法交付模组主体：" + error2.Message;
		}
	}

	static string Hash(byte[] data)
	{
		using (SHA256 sha = SHA256.Create())
		{
			byte[] digest = sha.ComputeHash(data);
			StringBuilder builder = new StringBuilder(digest.Length * 2);
			foreach (byte b in digest)
			{
				builder.Append(b.ToString("x2"));
			}
			return builder.ToString();
		}
	}

	static string GameDataDir(int pid)
	{
		if (pid <= 0)
		{
			return null;
		}
		IntPtr handle = OpenProcess(4096u, false, pid);
		if (handle == IntPtr.Zero)
		{
			return null;
		}
		try
		{
			StringBuilder buffer = new StringBuilder(32768);
			int size = buffer.Capacity;
			if (!QueryFullProcessImageName(handle, 0u, buffer, ref size))
			{
				return null;
			}
			string executable = buffer.ToString();
			if (!string.Equals(Path.GetFileName(executable), "helldivers2.exe", StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			DirectoryInfo folder = new DirectoryInfo(Path.GetDirectoryName(executable));
			for (int depth = 0; depth < 2; depth++)
			{
				if (folder == null)
				{
					break;
				}
				string data = Path.Combine(folder.FullName, "data");
				if (Directory.Exists(data))
				{
					return data;
				}
				folder = folder.Parent;
			}
			return null;
		}
		finally
		{
			CloseHandle(handle);
		}
	}

	[DllImport("kernel32", SetLastError = true)]
	static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

	[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
	static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

	[DllImport("kernel32", SetLastError = true)]
	static extern bool CloseHandle(IntPtr handle);
}

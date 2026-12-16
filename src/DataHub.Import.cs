using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Hd2Qd.HD2Music;

/// <summary>The 1.5.0 Rust helper ships its deployment manifest as plain JSON in the exe.</summary>
internal sealed class RustManifest
{
	public string Session;
	public long Size;
	public string Digest;
	public string UnlockDigest;
	public byte[] Unlock;
}

/// <summary>
/// Import side of the Data Hub handshake. A release ZIP carries the helper's manifest and
/// BUNDLED_UNLOCK inside _hd2runtime*.pyd; the game-side pack never carries that header.
/// We extract them with the runtime shipped in the same ZIP, check that sha256(BUNDLED_UNLOCK)
/// equals the manifest's unlock_digest, derive the delivered digest from the matching raw
/// stream, and cache the row. Both values come from the same pyd: the trust anchor is the
/// release ZIP the user explicitly selected, not an authenticated manifest signature.
/// </summary>
sealed partial class DataHub
{
	sealed class StoredRow
	{
		public string Session { get; set; }
		public string Version { get; set; }
		public long Size { get; set; }
		public string Digest { get; set; }
		public string Unlock { get; set; }
		public string UnlockDigest { get; set; }
		public string UnlockedDigest { get; set; }
		public bool Rust2 { get; set; }
		public bool Extended { get; set; }
		public string ChannelKeyHex { get; set; }
	}

	sealed class Store
	{
		public int V { get; set; }
		public List<StoredRow> Rows { get; set; }
	}

	sealed class ProbeResult
	{
		public string session { get; set; }
		public long size { get; set; }
		public string digest { get; set; }
		public string unlock_digest { get; set; }
		public string unlock { get; set; }
	}

	static readonly object ImportedLock = new object();
	static List<Payload> _imported;

	// RegisterImported keeps its bool "fresh import" meaning for callers; this side channel
	// records whether the no-import path really repaired a pinned Rust2 Known row, so DoImport
	// never claims a repair for a plain duplicate or a legacy non-Rust2 session.
	bool _lastImportRepaired;

	const string StoreName = "hd2_music_unlocks.json";

	// The release ZIP is user-selected (the trust anchor), but a hostile or corrupt archive
	// must fail like any bad import instead of filling memory or the disk.
	const long MaxEntryBytes = 64L << 20;
	const long MaxTotalExtractBytes = 512L << 20;

	// A manifest is a small JSON blob; reading this many bytes from an anchor is plenty for
	// any of its four values and keeps GetString off the rest of a 64 MB exe.
	const int ManifestWindow = 4096;

	// ncm_update_version.txt is a short version string (IsVersion allows 16 chars). A ZIP
	// entry claiming more than this is a hostile or corrupt archive, not a version note.
	const int MaxVersionEntryBytes = 256;

	const string ProbeScript = @"
import base64, json, os, sys
runtime = os.environ['HD2QD_RUNTIME']
isolated = os.environ['HD2QD_ISOLATED']
os.environ['LOCALAPPDATA'] = isolated
os.makedirs(isolated, exist_ok=True)
sys.path.insert(0, runtime)
import _hd2runtime as h
raw = h.SIGNED_PAYLOAD
if isinstance(raw, str):
    raw = raw.encode('ascii')
if raw[:1] != b'{':
    raw = base64.b64decode(raw)
m = json.loads(raw)
unlock = bytes(h.BUNDLED_UNLOCK)
print(json.dumps({'session': m['session'], 'size': m['stream_size'], 'digest': m['stream_digest'], 'unlock_digest': m['unlock_digest'], 'unlock': unlock.hex()}))
";

	CancellationTokenSource _importCts;

	static string StorePathOverride;

	static string StorePath => StorePathOverride ?? Path.Combine(Util.Root, StoreName);

	IEnumerable<Payload> Rows()
	{
		List<Payload> rows = new List<Payload>(Known);
		lock (ImportedLock)
		{
			EnsureImported();
			rows.AddRange(_imported);
		}
		return rows;
	}

	void EnsureImported()
	{
		if (_imported != null)
		{
			return;
		}
		_imported = new List<Payload>();
		string text = Util.ReadText(StorePath);
		if (string.IsNullOrEmpty(text))
		{
			return;
		}
		try
		{
			Store store = Util.Parse<Store>(text);
			if (store == null || store.Rows == null)
			{
				return;
			}
			foreach (StoredRow row in store.Rows)
			{
				Payload payload = FromStored(row);
				if (payload == null)
				{
					continue;
				}
				if (payload.Rust2 && !ApplyKnownRust2(payload))
				{
					continue;
				}
				if ((BuiltInSession(payload.Session) && !payload.Rust2) || Duplicate(payload))
				{
					continue;
				}
				_imported.Add(payload);
			}
		}
		catch (Exception error)
		{
			Util.Log("unlock store: " + error.Message);
		}
	}

	static bool ApplyKnownRust2(Payload row)
	{
		if (!row.Rust2)
		{
			return true;
		}
		foreach (Payload known in Known)
		{
			if (known.Rust2 && SameSession(known.Session, row.Session))
			{
				if (!string.IsNullOrEmpty(known.UnlockDigest)
					&& !string.Equals(known.UnlockDigest, row.UnlockDigest, StringComparison.OrdinalIgnoreCase))
				{
					return false;
				}
				known.Unlock = row.Unlock;
				known.UnlockDigest = row.UnlockDigest;
				if (!string.IsNullOrEmpty(known.ChannelKeyHex))
				{
					row.ChannelKeyHex = known.ChannelKeyHex;
				}
				return true;
			}
		}
		return true;
	}

	// ApplyKnownRust2 returns true even when it rewrites a Known row with byte-identical values
	// (or when no Known row matched — EnsureImported relies on that), so the duplicate path needs
	// its own check before claiming a repair happened. Only a pinned Rust2 row whose Unlock is
	// still null genuinely needs the in-memory repair: 1.5.0 ships no Unlock and relies on the
	// import to restore it after a restart, while 1.5.3/1.5.4 already pin a non-null Unlock, so
	// re-importing their ZIP changes nothing and must report a plain duplicate. A differing
	// UnlockDigest is rejected earlier in RegisterImported, so only the null case counts here.
	static bool KnownNeedsUnlockRepair(Payload row)
	{
		foreach (Payload known in Known)
		{
			if (known.Rust2 && SameSession(known.Session, row.Session))
			{
				return known.Unlock == null;
			}
		}
		return false;
	}

	static bool BuiltInSession(string session)
	{
		foreach (Payload item in Known)
		{
			if (SameSession(item.Session, session))
			{
				return true;
			}
		}
		return false;
	}

	bool Duplicate(Payload row)
	{
		foreach (Payload item in _imported)
		{
			if (string.Equals(item.Session, row.Session, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(item.Digest, row.Digest, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	static Payload FromStored(StoredRow row)
	{
		if (row == null || !IsSession(row.Session) || !IsVersion(row.Version)
			|| row.Size <= 0 || row.Size > MaxPayload || !IsHex64(row.Digest)
			|| !IsHex64(row.UnlockDigest) || (!row.Rust2 && !IsHex64(row.UnlockedDigest))
			|| string.IsNullOrEmpty(row.Unlock) || row.Unlock.Length != 64)
		{
			return null;
		}
		string channelKey = string.IsNullOrEmpty(row.ChannelKeyHex) ? null : row.ChannelKeyHex;
		Payload known = KnownRow(row.Session);
		if (known != null && !string.IsNullOrEmpty(known.UnlockDigest)
			&& !string.Equals(known.UnlockDigest, row.UnlockDigest, StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		if (string.IsNullOrEmpty(channelKey) && row.Extended)
		{
			channelKey = known != null && !string.IsNullOrEmpty(known.ChannelKeyHex)
				? known.ChannelKeyHex : Rust2Receipt.ExtendedChannelKeyHex;
		}
		if (!string.IsNullOrEmpty(channelKey)
			&& (!IsHex64(channelKey) || !Rust2Receipt.IsKnownChannelKey(channelKey)))
		{
			return null;
		}
		Payload payload = new Payload
		{
			Session = row.Session.ToLowerInvariant(),
			Version = row.Version,
			Size = row.Size,
			Digest = row.Digest.ToLowerInvariant(),
			UnlockDigest = row.UnlockDigest.ToLowerInvariant(),
			UnlockedDigest = row.UnlockedDigest,
			Rust2 = row.Rust2,
			Extended = row.Extended,
			ChannelKeyHex = channelKey
		};
		try
		{
			payload.Unlock = Hex(row.Unlock);
		}
		catch
		{
			return null;
		}
		return Valid(payload) ? payload : null;
	}

	static bool Valid(Payload row, bool requireDelivered = true)
	{
		return row != null && IsSession(row.Session) && IsVersion(row.Version)
			&& row.Size > 0 && row.Size <= MaxPayload && IsHex64(row.Digest)
			&& row.Unlock != null && row.Unlock.Length == 32 && IsHex64(row.UnlockDigest)
			&& (!requireDelivered || row.Rust2 || IsHex64(row.UnlockedDigest))
			&& string.Equals(Hash(row.Unlock), row.UnlockDigest, StringComparison.OrdinalIgnoreCase);
	}

	static bool IsSession(string value) => Regex.IsMatch(value ?? "", "^[0-9a-f]{24}$", RegexOptions.IgnoreCase);
	static bool IsHex64(string value) => Regex.IsMatch(value ?? "", "^[0-9a-f]{64}$", RegexOptions.IgnoreCase);
	static bool IsVersion(string value) => Regex.IsMatch(value ?? "", "^[0-9A-Za-z.\\-]{1,16}$");

	static byte[] Hex(string text)
	{
		byte[] result = new byte[text.Length / 2];
		for (int i = 0; i < result.Length; i++)
		{
			result[i] = Convert.ToByte(text.Substring(i * 2, 2), 16);
		}
		return result;
	}

		/// <summary>Read one release exe with a bounded buffer and dispose its ZIP stream before
		/// returning. The caller drops the buffer as soon as the parse is done, so only one
		/// 64 MB array is ever reachable at a time.</summary>
		static byte[] ReadExe(ZipArchiveEntry exe)
		{
			try
			{
				using (Stream stream = exe.Open())
				{
					return ReadAll(stream, (int)MaxEntryBytes);
				}
			}
			catch
			{
				return null;
			}
		}

		static RustManifest ParseRustManifest(byte[] exe)
		{
			if (exe == null || exe.Length == 0 || exe.Length > MaxEntryBytes)
			{
				throw new InvalidDataException("Rust helper exe is empty or too large");
			}
			// Decode only a bounded window at each anchor. GetString on the whole 64 MB exe
			// allocated a ~128 MB UTF-16 string and ran four regexes over it; a release ZIP
			// with several exes could stall or OOM the manager before the first parse finished.
			string session = ManifestField(exe, "\"session\"", "\"session\"\\s*:\\s*\"([0-9a-fA-F]{24})\"");
			string sizeText = ManifestField(exe, "\"stream_size\"", "\"stream_size\"\\s*:\\s*(\\d+)");
			string digest = ManifestField(exe, "\"stream_digest\"", "\"stream_digest\"\\s*:\\s*\"([0-9a-fA-F]{64})\"");
			string unlockDigest = ManifestField(exe, "\"unlock_digest\"", "\"unlock_digest\"\\s*:\\s*\"([0-9a-fA-F]{64})\"");
			if (!IsSession(session) || !long.TryParse(sizeText, out long size) || !IsHex64(digest) || !IsHex64(unlockDigest))
			{
				throw new InvalidDataException("Rust helper manifest is incomplete");
			}
			int marker = IndexAscii(exe, "unlock-file");
			if (marker < 0)
			{
				throw new InvalidDataException("Rust helper does not expose its unlock slot");
			}
			int start = Math.Max(0, marker - 8192);
			int end = Math.Min(exe.Length, marker + "unlock-file".Length + 8192);
			for (int i = start; i + 32 <= end; i++)
			{
				byte[] candidate = new byte[32];
				Buffer.BlockCopy(exe, i, candidate, 0, 32);
				if (string.Equals(Hash(candidate), unlockDigest, StringComparison.OrdinalIgnoreCase))
				{
					return new RustManifest
					{
						Session = session.ToLowerInvariant(),
						Size = size,
						Digest = digest.ToLowerInvariant(),
						UnlockDigest = unlockDigest.ToLowerInvariant(),
						Unlock = candidate
					};
				}
			}
			throw new InvalidDataException("Rust helper unlock did not match unlock_digest");
		}

		static string ManifestField(byte[] exe, string anchor, string pattern)
		{
			// The first anchor can be a decoy — e.g. an early "expected \"session\"" diagnostic
			// string, or an older manifest layout — whose window holds no valid value. Walking
			// every anchor and returning the first full-pattern match finds the real manifest
			// further into the exe instead of rejecting the whole release as incomplete.
			int from = 0;
			while (from <= exe.Length - anchor.Length)
			{
				int at = IndexAscii(exe, anchor, from);
				if (at < 0)
				{
					break;
				}
				int end = Math.Min(exe.Length, at + ManifestWindow);
				string window = Encoding.UTF8.GetString(exe, at, end - at);
				Match match = Regex.Match(window, pattern);
				if (match.Success && match.Groups[1].Success && match.Groups[1].Length > 0)
				{
					return match.Groups[1].Value;
				}
				from = at + anchor.Length;
			}
			return null;
		}

		static int IndexAscii(byte[] data, string needle, int from)
		{
			for (int i = from; i + needle.Length <= data.Length; i++)
			{
				bool same = true;
				for (int j = 0; j < needle.Length; j++)
				{
					if (data[i + j] != (byte)needle[j])
					{
						same = false;
						break;
					}
				}
				if (same)
				{
					return i;
				}
			}
			return -1;
		}

		static int IndexAscii(byte[] data, string needle)
		{
			return IndexAscii(data, needle, 0);
		}

		static Payload CreateRustRow(RustManifest manifest, string version)
		{
			Payload known = KnownRow(manifest.Session);
			return new Payload
			{
				Session = manifest.Session,
				Version = IsVersion(version) ? version : "unknown",
				Size = manifest.Size,
				Digest = manifest.Digest,
				UnlockDigest = manifest.UnlockDigest,
				Unlock = manifest.Unlock,
				Rust2 = true,
				Extended = known != null && known.Extended,
				ChannelKeyHex = known != null ? known.ChannelKeyHex : null
			};
		}

	void SaveImported(List<Payload> rows)
	{
		Store store = new Store { V = 2, Rows = new List<StoredRow>() };
		foreach (Payload item in rows)
		{
			store.Rows.Add(new StoredRow
			{
				Session = item.Session,
				Version = item.Version,
				Size = item.Size,
				Digest = item.Digest,
				Unlock = BitConverter.ToString(item.Unlock).Replace("-", "").ToLowerInvariant(),
				UnlockDigest = item.UnlockDigest,
				UnlockedDigest = item.UnlockedDigest,
				Rust2 = item.Rust2,
				Extended = item.Extended,
				ChannelKeyHex = item.ChannelKeyHex
			});
		}
		Util.AtomicWrite(StorePath, Util.Serialize(store));
	}

	bool RegisterImported(Payload row)
	{
		_lastImportRepaired = false;
		lock (ImportedLock)
		{
			// EnsureImported re-applies stored unlocks to Known. Capture whether this import is a
			// real repair BEFORE that happens, or the 1.5.0 null-unlock case is already gone.
			bool builtIn = BuiltInSession(row.Session);
			bool needsUnlockRepair = builtIn && row.Rust2 && KnownNeedsUnlockRepair(row);
			EnsureImported();
			if (builtIn && row.Rust2)
			{
				// 1.5.0 keeps its size/session pin in Known, but its unlock still has to survive
				// a manager restart. Validate against the pin without mutating Known yet.
				foreach (Payload known in Known)
				{
					if (known.Rust2 && SameSession(known.Session, row.Session)
						&& !string.IsNullOrEmpty(known.UnlockDigest)
						&& !string.Equals(known.UnlockDigest, row.UnlockDigest, StringComparison.OrdinalIgnoreCase))
					{
						throw new InvalidDataException("unlock digest does not match pinned session");
					}
				}
			}
			if (Duplicate(row) || (builtIn && !row.Rust2))
			{
				// A restart can leave the built-in pin's unlock null while the store already
				// carries the row (Duplicate). Repair the in-memory Known row here, but keep
				// returning false so DoImport reports no fresh import and never rewrites the store.
				if (needsUnlockRepair && ApplyKnownRust2(row))
				{
					_lastImportRepaired = true;
				}
				return false;
			}
			// Persist the candidate list before touching _imported or Known. If the store is
			// locked, AtomicWrite throws and memory stays clean, so a retry sees an
			// unregistered row and writes again instead of reporting a false success.
			List<Payload> candidate = new List<Payload>(_imported) { row };
			SaveImported(candidate);
			_imported.Add(row);
			if (builtIn && row.Rust2)
			{
				ApplyKnownRust2(row);
			}
		}
		lock (_stateLock)
		{
			if (string.Equals(_session, row.Session, StringComparison.OrdinalIgnoreCase))
			{
				_modVersion = row.Version;
				// The same request was acknowledged without a payload; re-answer it now that
				// its unlock is known instead of waiting for the shell to change the text. The
				// reset of the delivery fields happens in Peek on the state thread, never here:
				// this runs on the import Task thread and must not race Tick.
				_redeliver = true;
			}
		}
		return true;
	}

	void SetProgress(string stage, int percent)
	{
		lock (_stateLock)
		{
			_importStage = stage;
			_importPercent = percent;
		}
	}

	void Report(string localizedKey)
	{
		Action<string> callback = OnResult;
		if (callback != null)
		{
			try
			{
				callback(localizedKey);
			}
			catch (Exception error)
			{
				Util.Log("import result callback: " + error.Message);
			}
		}
	}

	public bool ImportUnlock(string zipPath)
	{
		if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath))
		{
			Report("导入失败：文件不是有效的发布 ZIP");
			return false;
		}
		// Create the CTS before claiming the busy flag: once the flag is claimed the import
		// is observable, and a CancelImport in that window must find a source to cancel.
		CancellationTokenSource cts = new CancellationTokenSource();
		if (Interlocked.CompareExchange(ref _importBusy, 1, 0) != 0)
		{
			cts.Dispose();
			return false;
		}
		_importCts = cts;
		SetProgress("正在解压发布包…", 0);
		CancellationToken token = _importCts.Token;
		Task.Run(() => DoImport(zipPath, token));
		return true;
	}

	public void CancelImport()
	{
		CancellationTokenSource source = _importCts;
		if (source != null)
		{
			try
			{
				source.Cancel();
			}
			catch
			{
			}
		}
	}

	void DoImport(string zipPath, CancellationToken token)
	{
		string temporary = Path.Combine(Path.GetTempPath(), "hd2qd-unlock-" + Guid.NewGuid().ToString("N"));
		try
		{
			Directory.CreateDirectory(temporary);
			Payload row;
			string version = "unknown";
			using (ZipArchive zip = ZipFile.OpenRead(zipPath))
			{
				List<ZipArchiveEntry> entries = new List<ZipArchiveEntry>(zip.Entries);
				ZipArchiveEntry python = entries.Find(entry => Normalize(entry.FullName).EndsWith("/runtime/python.exe", StringComparison.OrdinalIgnoreCase));
				if (python == null)
				{
					// No Python helper: the 1.5.x release ships a Rust exe with the manifest embedded.
					// A ZIP can hold several exes (launcher, installer, the actual helper), so take the
					// first that really parses as a manifest, preferring those carrying unlock_digest
					// — picking the first .exe by name stranded valid releases. Read one entry at a
					// time instead of buffering every exe: each can be 64 MB, so a ZIP full of exes
					// used to allocate gigabytes before the first parse was even attempted.
					List<ZipArchiveEntry> exeEntries = entries.FindAll(entry =>
						Normalize(entry.FullName).EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
					RustManifest manifest = null;
					// Keep the small parsed objects, never the 64 MB buffers. Each entry is read at
					// most once: pass 1 drops its buffer before the next read, and pass 2 reuses the
					// parse instead of reopening an entry it already examined.
					RustManifest[] parsed = new RustManifest[exeEntries.Count];
					bool[] visited = new bool[exeEntries.Count];
					bool loggedParseError = false;
					// Pass 1: exes carrying unlock_digest, in ZIP order.
					ThrowIfImportCancelled(token);
					for (int i = 0; i < exeEntries.Count; i++)
					{
						ThrowIfImportCancelled(token);
						byte[] bytes = ReadExe(exeEntries[i]);
						visited[i] = true;
						if (bytes == null || IndexAscii(bytes, "unlock_digest") < 0)
						{
							bytes = null;
							continue;
						}
						try
						{
							parsed[i] = ParseRustManifest(bytes);
						}
						catch (Exception error)
						{
							// keep looking: a later digest exe may be the real Rust manifest, but log
							// the first failure so a genuine parser regression is diagnosable instead
							// of every rejected exe looking like "no manifest" in the status bar.
							if (!loggedParseError)
							{
								loggedParseError = true;
								Util.Log("rust manifest parse: " + error.GetType().Name + " " + error.Message);
							}
						}
						bytes = null;
						if (parsed[i] != null)
						{
							manifest = parsed[i];
							break;
						}
					}
					// Pass 2: every exe in ZIP order, when no digest-carrying exe parsed. Entries
					// already visited in pass 1 are skipped; their parse (if any) is reused.
					if (manifest == null)
					{
						ThrowIfImportCancelled(token);
						for (int i = 0; i < exeEntries.Count; i++)
						{
							ThrowIfImportCancelled(token);
							RustManifest candidate = parsed[i];
							if (candidate == null && !visited[i])
							{
								byte[] bytes = ReadExe(exeEntries[i]);
								visited[i] = true;
								if (bytes != null)
								{
									try
									{
										candidate = ParseRustManifest(bytes);
									}
									catch
									{
										// keep looking: a later exe may be the real Rust manifest
									}
									bytes = null;
									parsed[i] = candidate;
								}
							}
							if (candidate != null)
							{
								manifest = candidate;
								break;
							}
						}
					}
					if (manifest == null)
					{
						throw new InvalidDataException("release ZIP has neither a Python helper nor a Rust manifest");
					}
					Match versionMatch = Regex.Match(Path.GetFileNameWithoutExtension(zipPath), @"(\d+\.\d+\.\d+)");
					version = versionMatch.Success ? versionMatch.Groups[1].Value : "unknown";
					SetProgress("正在解压发布包…", 55);
					row = CreateRustRow(manifest, version);
				}
				else
				{
					string runtimePrefix = Normalize(python.FullName);
					runtimePrefix = runtimePrefix.Substring(0, runtimePrefix.Length - "python.exe".Length);
					if (entries.Find(entry => Normalize(entry.FullName).StartsWith(runtimePrefix, StringComparison.OrdinalIgnoreCase)
						&& Path.GetFileName(Normalize(entry.FullName)).StartsWith("_hd2runtime", StringComparison.OrdinalIgnoreCase)
						&& Normalize(entry.FullName).EndsWith(".pyd", StringComparison.OrdinalIgnoreCase)) == null)
					{
						throw new InvalidDataException("no _hd2runtime pyd in release ZIP");
					}
					List<ZipArchiveEntry> runtimeEntries = entries.FindAll(entry =>
						Normalize(entry.FullName).StartsWith(runtimePrefix, StringComparison.OrdinalIgnoreCase));
					int done = 0;
					long extracted = 0L;
					foreach (ZipArchiveEntry entry in runtimeEntries)
					{
						if (token.IsCancellationRequested)
						{
							throw new OperationCanceledException();
						}
						if (entry.Length > MaxEntryBytes)
						{
							throw new InvalidDataException("release ZIP entry is too large");
						}
						extracted += SafeExtract(entry, temporary);
						if (extracted > MaxTotalExtractBytes)
						{
							throw new InvalidDataException("release ZIP expands beyond the import size limit");
						}
						done++;
						SetProgress("正在解压发布包…", 10 + (int)(50L * done / Math.Max(1, runtimeEntries.Count)));
					}
					string versionText = ReadEntry(entries, "ncm_update_version.txt");
					version = IsVersion(versionText) ? versionText : "unknown";
					SetProgress("正在解密解锁头…", 60);
					ProbeResult probe = RunProbe(temporary, runtimePrefix, token);
					if (probe == null || !IsSession(probe.session) || probe.size <= 0 || probe.size > MaxPayload
						|| !IsHex64(probe.digest) || !IsHex64(probe.unlock_digest)
						|| string.IsNullOrEmpty(probe.unlock) || probe.unlock.Length != 64)
					{
						throw new InvalidDataException("probe returned an incomplete manifest");
					}
					row = new Payload
					{
						Session = probe.session.ToLowerInvariant(),
						Version = version,
						Size = probe.size,
						Digest = probe.digest.ToLowerInvariant(),
						UnlockDigest = probe.unlock_digest.ToLowerInvariant(),
						Unlock = Hex(probe.unlock)
					};
				}
			}
			SetProgress("正在校验解锁头…", 75);
			if (!Valid(row, false))
			{
				throw new InvalidDataException("unlock header did not verify");
			}
			byte[] raw = FindRawStream(zipPath, row);
			if (raw == null)
			{
				throw new InvalidDataException("no matching raw stream");
			}
			if (!row.Rust2)
			{
				byte[] delivered = (byte[])raw.Clone();
				Buffer.BlockCopy(row.Unlock, 0, delivered, 8, row.Unlock.Length);
				row.UnlockedDigest = Hash(delivered);
				if (!Valid(row))
				{
					throw new InvalidDataException("delivered digest did not verify");
				}
			}
			SetProgress("正在校验解锁头…", 95);
			// Cancel is still observable while the header is validated: a late click must not
			// register the session or rewrite the cached raw stream.
			token.ThrowIfCancellationRequested();
			bool registered = RegisterImported(row);
			Util.AtomicWrite(Path.Combine(Util.Root, "hd2_music_stream.bin"), raw);
			if (registered)
			{
				Report("新版解锁头导入成功，握手已更新");
				Util.Log("imported unlock for " + row.Version + " session " + row.Session);
			}
			else if (_lastImportRepaired)
			{
				// A built-in Rust2 row is already in the store, so RegisterImported returns false,
				// but it still repaired a null Unlock left on the pinned Known row after a restart.
				// Without this the only feedback was the progress bar snapping back to 0.
				Report("解锁头已导入过，握手信息已修复");
				Util.Log("import repair for built-in " + row.Version + " session " + row.Session);
			}
			else
			{
				// Plain duplicate: a non-built-in row or a legacy non-Rust2 release whose session
				// is a Known row. Nothing was repaired, so don't claim it was.
				Report("解锁头已导入过");
				Util.Log("import skipped: already imported " + row.Version + " session " + row.Session);
			}
		}
		catch (OperationCanceledException)
		{
			Util.Log("import cancelled");
		}
		catch (Exception error)
		{
			Util.Log("import failed: " + error.GetType().Name + " " + error.Message);
			string key = error is InvalidDataException && error.Message.IndexOf("unlock", StringComparison.OrdinalIgnoreCase) >= 0
				? "导入失败：解锁头校验未通过"
				: error.Message.IndexOf("ZIP", StringComparison.OrdinalIgnoreCase) >= 0
					? "导入失败：文件不是有效的发布 ZIP"
					: "导入失败：发布包不含匹配的解锁数据";
			Report(key);
		}
		finally
		{
			SetProgress("", 0);
			Interlocked.Exchange(ref _importBusy, 0);
			CancellationTokenSource source = Interlocked.Exchange(ref _importCts, null);
			if (source != null)
			{
				source.Dispose();
			}
			try
			{
				if (Directory.Exists(temporary))
				{
					Directory.Delete(temporary, true);
				}
			}
			catch
			{
			}
		}
	}

	// Re-checked on every candidate read in the Rust exe scan so CancelImport stops large
	// archive scans promptly; the exception is handled by DoImport's cancelled path.
	static void ThrowIfImportCancelled(CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
	}

	static ZipArchiveEntry FindEntry(IEnumerable<ZipArchiveEntry> entries, Func<ZipArchiveEntry, bool> predicate)
	{
		foreach (ZipArchiveEntry entry in entries)
		{
			if (predicate(entry))
			{
				return entry;
			}
		}
		return null;
	}

	static string Normalize(string name)
	{
		return (name ?? "").Replace('\\', '/');
	}

	static long SafeExtract(ZipArchiveEntry entry, string temporary)
	{
		string name = Normalize(entry.FullName);
		if (name.Length == 0 || name.StartsWith("/", StringComparison.Ordinal)
			|| Regex.IsMatch(name, "^[A-Za-z]:") || name.EndsWith("/", StringComparison.Ordinal))
		{
			return 0L;
		}
		foreach (string part in name.Split('/'))
		{
			if (part == ".." || part == ".")
			{
				return 0L;
			}
		}
		string root = Path.GetFullPath(temporary) + Path.DirectorySeparatorChar;
		string target = Path.GetFullPath(Path.Combine(temporary, name.Replace('/', Path.DirectorySeparatorChar)));
		if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
		{
			return 0L;
		}
		Directory.CreateDirectory(Path.GetDirectoryName(target));
		long written = 0L;
		using (Stream input = entry.Open())
		using (FileStream output = File.Create(target))
		{
			byte[] buffer = new byte[81920];
			int read;
			while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
			{
				written += read;
				if (written > MaxEntryBytes)
				{
					throw new InvalidDataException("release ZIP entry expands beyond the import size limit");
				}
				output.Write(buffer, 0, read);
			}
		}
		return written;
	}

	static string ReadEntry(List<ZipArchiveEntry> entries, string suffix)
	{
		ZipArchiveEntry entry = entries.Find(item => Normalize(item.FullName).EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(Normalize(item.FullName), suffix, StringComparison.OrdinalIgnoreCase));
		if (entry == null || entry.Length <= 0 || entry.Length > MaxVersionEntryBytes)
		{
			return null;
		}
		try
		{
			using (Stream stream = entry.Open())
			{
				byte[] bytes = ReadAll(stream, MaxVersionEntryBytes);
				using (StreamReader reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8))
				{
					return reader.ReadToEnd().Trim();
				}
			}
		}
		catch
		{
			return null;
		}
	}

	ProbeResult RunProbe(string temporary, string runtimePrefix, CancellationToken token)
	{
		string runtime = Path.GetFullPath(Path.Combine(temporary, runtimePrefix.Replace('/', Path.DirectorySeparatorChar)));
		string executable = Path.Combine(runtime, "python.exe");
		if (!File.Exists(executable))
		{
			throw new InvalidDataException("helper python.exe missing");
		}
		string isolated = Path.Combine(temporary, "isolated");
		Directory.CreateDirectory(isolated);
		string script = Path.Combine(temporary, "hd2qd_probe.py");
		Util.AtomicWrite(script, ProbeScript);

		ProcessStartInfo start = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = runtime,
			Arguments = "-I -B \"" + script + "\""
		};
		start.EnvironmentVariables["HD2QD_RUNTIME"] = runtime;
		start.EnvironmentVariables["HD2QD_ISOLATED"] = isolated;
		using (Process process = new Process { StartInfo = start })
		{
			StringBuilder errors = new StringBuilder();
			process.ErrorDataReceived += (sender, args) =>
			{
				if (errors.Length < 2048 && args.Data != null)
				{
					errors.AppendLine(args.Data);
				}
			};
			process.Start();
			process.BeginErrorReadLine();
			DateTime deadline = DateTime.UtcNow.AddSeconds(15.0);
			while (!process.HasExited)
			{
				if (token.IsCancellationRequested || DateTime.UtcNow >= deadline)
				{
					try
					{
						process.Kill();
					}
					catch
					{
					}
					break;
				}
				process.WaitForExit(200);
			}
			// A cancelled probe must surface as cancellation, not as "probe returned an
			// incomplete manifest". A timeout (token still live) keeps the real failure path.
			token.ThrowIfCancellationRequested();
			string output = process.StandardOutput.ReadToEnd();
			if (errors.Length > 0)
			{
				Util.Log("probe stderr: " + errors.ToString().Replace("\n", " ").Substring(0, Math.Min(400, errors.Length)));
			}
			foreach (string line in output.Split('\n'))
			{
				string text = line.Trim();
				if (text.StartsWith("{", StringComparison.Ordinal))
				{
					return Util.Parse<ProbeResult>(text);
				}
			}
			return null;
		}
	}

	byte[] FindRawStream(string zipPath, Payload row)
	{
		try
		{
			using (ZipArchive outer = ZipFile.OpenRead(zipPath))
			{
				ZipArchiveEntry inner = FindEntry(outer.Entries, entry =>
					Normalize(entry.FullName).EndsWith("HD2 Music - Arsenal.zip", StringComparison.OrdinalIgnoreCase));
				if (inner != null)
				{
					using (Stream stream = inner.Open())
					using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read))
					{
						foreach (ZipArchiveEntry entry in archive.Entries)
						{
							if (!Normalize(entry.FullName).EndsWith(".patch_0.stream", StringComparison.OrdinalIgnoreCase)
								|| entry.Length != row.Size)
							{
								continue;
							}
							byte[] candidate = ReadAll(entry.Open(), MaxPayload);
							if (candidate.Length == row.Size && string.Equals(Hash(candidate), row.Digest, StringComparison.OrdinalIgnoreCase))
							{
								return candidate;
							}
						}
					}
				}
			}
		}
		catch (Exception error)
		{
			Util.Log("import inner archive: " + error.Message);
		}
		foreach (string path in Candidates(true))
		{
			try
			{
				FileInfo info = new FileInfo(path);
				if (!info.Exists || info.Length != row.Size)
				{
					continue;
				}
				byte[] candidate = File.ReadAllBytes(path);
				if (string.Equals(Hash(candidate), row.Digest, StringComparison.OrdinalIgnoreCase))
				{
					return candidate;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	internal static byte[] ReadAll(Stream stream, int limit)
	{
		using (MemoryStream buffer = new MemoryStream())
		{
			byte[] chunk = new byte[8192];
			int read;
			while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
			{
				if (buffer.Length + read > limit)
				{
					throw new InvalidDataException("release ZIP entry exceeds the import size limit");
				}
				buffer.Write(chunk, 0, read);
			}
			return buffer.ToArray();
		}
	}
}

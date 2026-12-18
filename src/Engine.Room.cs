using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Hd2Qd.HD2Music;

/// <summary>
/// The listening room as the plugin knows it. The tab draws the snapshot published by
/// <see cref="RoomSession"/>; playback stays with the engine, and the helper's rows are only
/// mirrored while the helper owns the lock.
/// </summary>
public sealed partial class Engine
{
	readonly RoomView _room = new RoomView();
	readonly RoomSession _session;
	const string NicknameFile = "ncm_room_nickname.txt";
	const string NicknameSuffix = "（离线插件）";
	static readonly int NicknameLimit = 48 - NicknameSuffix.Length; // wire limit includes the suffix
	string _roomNickname = LoadRoomNickname();
	string _roomName;

	static string LoadRoomNickname()
	{
		return NormalizeRoomNickname(Util.ReadText(Path.Combine(Util.Root, NicknameFile)));
	}

	static string NormalizeRoomNickname(string raw)
	{
		string clean = RoomHex.Text(raw, NicknameLimit);
		if (clean.EndsWith(NicknameSuffix, StringComparison.Ordinal))
		{
			clean = clean.Substring(0, clean.Length - NicknameSuffix.Length);
		}
		clean = clean.Trim();
		return clean.Length == 0 ? "HD2 Music" : clean;
	}

	public static string RoomDisplayName(string raw)
	{
		return NormalizeRoomNickname(raw) + NicknameSuffix;
	}

	public string RoomNickname
	{
		get { lock (_lock) { return _roomNickname; } }
	}

	public string RoomName
	{
		get { lock (_lock) { return _roomName; } }
	}

	/// <summary>The tab and the F7 command path share the same role snapshot.</summary>
	public string RoomRole
	{
		get { lock (_lock) { return _room.Role; } }
	}

	/// <summary>ntfy positions drift by a few seconds between play packets. Chasing every
	/// packet fights the decoder, so only a real drift moves the playhead; the tail of a
	/// song is left to finish naturally.</summary>
	public static bool RoomSeekNeeded(double position, double local, double duration)
	{
		if (duration > 0.0 && position >= duration - 0.25)
		{
			return false;
		}
		return Math.Abs(position - local) > 2.5;
	}

	/// <summary>Only the plugin's own nickname carries the offline suffix; a name pushed by
	/// the game mod is left alone. Saving also updates a live room without recreating it.</summary>
	public void SetRoomNickname(string raw)
	{
		// While the helper owns the lock this side is read-only: saving a nickname must not
		// write ncm_room_nickname.txt or queue a room command that starts the worker.
		if (_lockedOut)
		{
			lock (_lock)
			{
				_notice = LockedOutNotice();
			}
			Util.Log("room nickname refused: the helper owns the lock");
			return;
		}
		string nickname = NormalizeRoomNickname(raw);
		string display = nickname + NicknameSuffix;
		lock (_lock)
		{
			_roomNickname = nickname;
			_roomName = display;
		}
		try
		{
			Util.AtomicWrite(Path.Combine(Root, NicknameFile), nickname);
		}
		catch
		{
		}
		_session.Act("name", RoomHex.Lower(Encoding.UTF8.GetBytes(display)));
		Util.Log("room nickname -> " + display);
	}

	/// <summary>Called with the engine lock released: Publish takes the room gate, and the room
	/// worker takes that gate and then the engine lock, so the opposite order here would deadlock.</summary>
	RoomView SnapshotRoom(bool lockedOut)
	{
		if (lockedOut)
		{
			return _session.Snapshot(_room);
		}
		// The host's current queue row is the engine's index + 1, read under the engine lock
		// before the room gate: the worker takes the room gate and then the engine lock.
		int hostCurrent;
		lock (_lock)
		{
			hostCurrent = _index + 1;
		}
		_session.PublishHost(_room, hostCurrent);
		// the lobby poll has no other plugin-side trace: mirror its outcome into the same
		// bounded file the game's diagnostics page reads, once per transition.
		if (_room.LobbyState != _lastLobbyDiagnostic)
		{
			_lastLobbyDiagnostic = _room.LobbyState;
			if (_room.LobbyState == "error")
			{
				Diagnostic("lobby-refresh-failed", "state=error");
			}
			else if (_room.LobbyState == "ready")
			{
				Diagnostic("lobby-refresh-ok", "state=ready");
			}
		}
		// The copy goes through the room gate too: a second Snapshot caller and the room worker
		// both write this view, and a List<T> copied mid-rebuild tears (a null row, a count that
		// never existed). Copy() touches no engine state, so the gate is not nested here.
		return _session.Snapshot(_room);
	}

	/// <summary>A guest sees the same vote progress as the host; on that side it comes from
	/// vote_status, not the local ballot box.</summary>
	static void AppendVoteRows(List<string> rows, RoomView room)
	{
		if (!room.VoteEnabled)
		{
			return;
		}
		rows.Add("room_vote_count=" + room.VoteCount.ToString(CultureInfo.InvariantCulture));
		rows.Add("room_vote_needed=" + room.VoteNeeded.ToString(CultureInfo.InvariantCulture));
		rows.Add("room_voted=" + (room.Voted ? 1 : 0));
	}

	/// <summary>While the plugin owns the play lock it also owns ncm_state.txt. The game's F7
	/// renders the room from room_* rows, so a room created from either UI has to be written
	/// here too — the manager tab is otherwise the only place that knows it exists.</summary>
	void AppendRoomRows(List<string> rows, int currentRow)
	{
		if (_lockedOut)
		{
			return;
		}
		var room = new RoomView();
		_session.Publish(room);
		if (string.IsNullOrEmpty(room.Role))
		{
			return;
		}
		rows.Add("room_role=" + room.Role);
		string selfName = "";
		foreach (RoomMember member in room.Members)
		{
			if (member.Self)
			{
				selfName = member.Name;
				break;
			}
		}
		rows.Add("room_name_known=" + (string.IsNullOrEmpty(selfName) ? 0 : 1));
		rows.Add("room_auto=" + (room.Auto ? 1 : 0));
		rows.Add("room_notice=" + Util.Clean(room.Notice));
		rows.Add("room_public=" + (room.Public ? 1 : 0));
		rows.Add("room_title=" + Util.Clean(room.Title));
		rows.Add("lobby_state=" + Util.Clean(room.LobbyState));
		foreach (RoomMember member in room.Members)
		{
			rows.Add("room_member=" + member.Role + "\t" + (member.Self ? "1" : "0")
				+ "\t" + Util.Clean(member.Name));
		}
		if (!string.IsNullOrEmpty(room.TrackTitle))
		{
			rows.Add("room_track=" + Util.Clean(room.TrackTitle));
			rows.Add("room_artist=" + Util.Clean(room.TrackArtist));
			rows.Add("room_track_state=" + room.TrackState);
			rows.Add("room_position=" + room.Position.ToString("0.000", CultureInfo.InvariantCulture));
			string cover = _roomCoverKey;
			if (!string.IsNullOrEmpty(cover))
			{
				rows.Add("room_cover_key=" + cover);
			}
		}
		if (room.QueueTotal > 0)
		{
			rows.Add("room_queue_total=" + room.QueueTotal.ToString(CultureInfo.InvariantCulture));
			rows.Add("room_queue_order=" + room.QueueOrder);
			rows.Add("room_queue_current=" + (room.Role == "host" ? currentRow : room.QueueCurrent)
				.ToString(CultureInfo.InvariantCulture));
			for (int i = 0; i < room.QueueRows.Count; i++)
			{
				rows.Add("room_queue_row=" + (room.QueueFirst + i) + "\t" + Util.Clean(room.QueueRows[i]));
			}
		}
		if (room.QueuePending > 0)
		{
			rows.Add("room_queue_pending=" + room.QueuePending.ToString(CultureInfo.InvariantCulture));
		}
		if (room.QueueError)
		{
			rows.Add("room_queue_error=1");
		}
		rows.Add("room_reconnecting=" + (room.Reconnecting ? 1 : 0));
		if (room.Role == "host")
		{
			rows.Add("room_voting=" + (room.VotingOn ? 1 : 0));
			rows.Add("room_requests=" + (room.RequestsOn ? 1 : 0));
			rows.Add("room_review=" + (room.ReviewOn ? 1 : 0));
		}
		AppendVoteRows(rows, room);
		foreach (RoomSuggestion suggestion in room.Suggestions)
		{
			rows.Add("room_suggestion=" + suggestion.Nonce + "\t" + Util.Clean(suggestion.Name)
				+ "\t" + Util.Clean(suggestion.Title));
		}
		foreach (RoomChatLine line in room.Chat)
		{
			rows.Add("room_chat=" + line.Nonce + "\t" + (line.Mine ? "1" : "0")
				+ "\t" + Util.Clean(line.Name) + "\t" + Util.Clean(line.Text));
		}
		if (!string.IsNullOrEmpty(room.ChatDraft))
		{
			rows.Add("room_chat_draft=" + Util.Clean(room.ChatDraft));
			rows.Add("room_chat_draft_id=" + Util.Clean(room.ChatDraftId));
			rows.Add("room_chat_draft_kind=" + Util.Clean(room.ChatDraftKind));
		}
		if (!string.IsNullOrEmpty(room.PendingNonce))
		{
			rows.Add("room_request=" + room.PendingNonce);
			rows.Add("room_song=" + Util.Clean(room.PendingSong));
		}
		foreach (LobbyRoom lobby in room.LobbyRooms)
		{
			rows.Add("lobby_room=" + lobby.Invitation + "\t" + lobby.Members.ToString(CultureInfo.InvariantCulture)
				+ "\t" + Util.Clean(lobby.Host) + "\t" + Util.Clean(lobby.Track)
				+ "\t" + Util.Clean(lobby.Title));
		}
	}

	/// <summary>One entry point for both UIs: the tab's buttons and the mod's
	/// <c>together …</c> commands land here, so there is only ever one implementation. While the
	/// helper owns the lock this side is read-only: queueing the command would start the room
	/// worker, post to ntfy and write room files the helper also owns, leaving an orphan room
	/// and a second client behind a button that looks like it worked.</summary>
	public void RoomAct(string action, string value = null)
	{
		if (string.IsNullOrEmpty(action))
		{
			return;
		}
		if (_lockedOut)
		{
			lock (_lock)
			{
				_notice = LockedOutNotice();
			}
			Util.Log("room action " + action + " refused: the helper owns the lock");
			return;
		}
		_session.Act(action, value);
		Util.Log("room action " + action + (string.IsNullOrEmpty(value) ? "" : " " + value));
	}

	// --- IRoomHost: the protocol side calls these, never the decoder directly ----------

	string IRoomHost.Name
	{
		get { return _roomName; }
		set { _roomName = value ?? "HD2 Music"; }
	}

	RoomCue IRoomHost.Cue()
	{
		lock (_lock)
		{
			if (!(_state == "playing" || _state == "paused") || _index < 0 || _index >= _queueTracks.Count)
			{
				return null;
			}
			Track track = _queueTracks[_index];
			double pos = Player != null ? Player.Status.Pos : 0.0;
			return new RoomCue
			{
				Song = track.Id ?? "",
				Title = track.Title ?? "",
				Artist = track.Artist ?? "",
				Epoch = _seekSerial,
				PositionMs = (long)Math.Max(0.0, Math.Min(86400000.0, pos * 1000.0)),
				Playing = _state == "playing",
				Ready = Player != null && Player.Active && !Player.AwaitingPlay && !_seeking,
				Sender = _session.SelfSender
			};
		}
	}

	RoomQueuePage IRoomHost.Queue(int first, int limit)
	{
		lock (_lock)
		{
			if (_queueTracks.Count == 0 || _index < 0 || _index >= _queueTracks.Count)
			{
				return null;
			}
			string song = _queueTracks[_index].Id;
			if (song == null || !RoomHex.Hex(song, 1, 18, "[1-9][0-9]{0,17}"))
			{
				return null;
			}
			int from = first > 0 ? first : Math.Max(1, _index + 1);
			if (from < 1 || from > _queueTracks.Count)
			{
				return null;
			}
			var rows = new List<string>();
			for (int i = from - 1; i < _queueTracks.Count && rows.Count < limit; i++)
			{
				rows.Add(RoomHex.Text(_queueTracks[i].Title, 56));
			}
			string order = _order == "shuffle" ? "shuffle" : (_order == "repeat" || _order == "loop" ? "repeat" : "order");
			return new RoomQueuePage
			{
				Song = song, First = from, Total = _queueTracks.Count, Order = order, Rows = rows
			};
		}
	}

	void IRoomHost.Follow(RoomCue cue)
	{
		if (cue == null || string.IsNullOrEmpty(cue.Song))
		{
			return;
		}
		double position = RoomSession.RoomPosition(cue);
		// Give each follow cue its own play intent on the caller thread. Two host song-change
		// cues in one batch then carry distinct epochs, so the newer cue wins instead of being
		// dropped by the older cue's stale check.
		int epoch = BeginPlayIntent();
		PostAtEpoch(epoch, delegate
		{
			// A follow action queued under an older play intent must not replace playback after
			// a Stop or newer play. Same-epoch replacement also needs a fresh intent before the
			// queue/stream changes, so queued Recover/auto-next work from the displaced stream
			// goes stale instead of running against the room song.
			int followEpoch = epoch;
			if (!PlayEpochCurrent(followEpoch))
			{
				return;
			}
			string current;
			lock (_lock)
			{
				current = (_index >= 0 && _index < _queueTracks.Count) ? _queueTracks[_index].Id : "";
			}
			bool switching = current != cue.Song;
			// A new song always starts at the host's position. For the same song, ignore the
			// small jitter every new play packet carries; otherwise the decoder is seeked
			// several times a minute while the listener hears no difference.
			if (switching || RoomSeekNeeded(position, Player == null ? 0.0 : Player.Status.Pos, TrackDuration()))
			{
				if (switching)
				{
					Dictionary<string, Track> found;
					try
					{
						Func<string, object> lookup = RoomTrackLookup;
						if (lookup != null)
						{
							Track stub = lookup(cue.Song) as Track;
							found = stub == null ? new Dictionary<string, Track>()
								: new Dictionary<string, Track> { { stub.Id, stub } };
						}
						else
						{
							found = Api.TrackNames(new[] { cue.Song });
						}
					}
					catch (Exception)
					{
						if (!PlayEpochCurrent(followEpoch))
						{
							return;
						}
						Notice("点歌音源不可用，请稍后重试");
						return;
					}
					if (found == null || !found.TryGetValue(cue.Song, out Track track) || track == null)
					{
						if (!PlayEpochCurrent(followEpoch))
						{
							return;
						}
						Notice("点歌音源不可用，请稍后重试");
						return;
					}
					if (!PlayEpochCurrent(followEpoch))
					{
						return;
					}
					// Fold the fresh intent into the observed epoch with a CAS: a Stop that
					// landed between the check above and here must win instead of being
					// overwritten by a stale follow.
					if (!TryBeginPlayIntent(followEpoch, out int startedEpoch))
					{
						return;
					}
					followEpoch = startedEpoch;
					WithScheduledPlayEpoch(startedEpoch, delegate
					{
						lock (_lock)
						{
							if (!PlayEpochCurrent(startedEpoch))
							{
								return;
							}
							_currentListId = "together";
							_currentList = "一起听";
							_queueTracks.Clear();
							_queueTracks.Add(track);
							_index = 0;
							_priorityNext = null;
							ResetShuffleLocked();
							_queueRevision++;
						}
						StartPlayAt(0, position);
					});
				}
				else
				{
					// The drift seek stays on the cue's stream; pass the carried flag explicitly so
					// Seek keeps followEpoch instead of relying on another thread's ambient epoch.
					Seek(position, carriedEpoch: true);
					// A drift seek stays on the current stream; keep its epoch so Step's
					// auto-next/Recover still match the stream this cue just seeked.
					Volatile.Write(ref _streamEpoch, followEpoch);
				}
			}
			else
			{
				// A no-op cue still owns the current stream; keep its epoch so Step's auto-next/Recover match this song.
				Volatile.Write(ref _streamEpoch, followEpoch);
			}
			if (!PlayEpochCurrent(followEpoch))
			{
				return;
			}
			if (!cue.Playing)
			{
				lock (_lock)
				{
					if (_state == "playing" && Player != null && Player.Pause(true))
					{
						_state = "paused";
					}
				}
			}
			else
			{
				lock (_lock)
				{
					if (_state == "paused" && Player != null && Player.Active && Player.Pause(false))
					{
						_state = "playing";
					}
				}
			}
		});
	}

	void IRoomHost.Pause(bool paused)
	{
		Post(delegate
		{
			lock (_lock)
			{
				if (Player != null && Player.Pause(paused))
				{
					_state = paused ? "paused" : "playing";
				}
			}
		});
	}

	void IRoomHost.Skip()
	{
		Next();
	}

	void IRoomHost.Enqueue(string song, string title, bool next)
	{
		if (string.IsNullOrEmpty(song))
		{
			return;
		}
		Post(delegate
		{
			Dictionary<string, Track> found;
			try
			{
				Func<string, object> lookup = RoomTrackLookup;
				if (lookup != null)
				{
					Track stub = lookup(song) as Track;
					found = stub == null ? new Dictionary<string, Track>()
						: new Dictionary<string, Track> { { stub.Id, stub } };
				}
				else
				{
					found = Api.TrackNames(new[] { song });
				}
			}
			catch (Exception)
			{
				Notice("点歌音源不可用，请稍后重试");
				return;
			}
			if (found == null || !found.TryGetValue(song, out Track track) || track == null)
			{
				if (!string.IsNullOrEmpty(title))
				{
					track = new Track { Id = song, Title = title };
				}
				else
				{
					Notice("点歌音源不可用，请稍后重试");
					return;
				}
			}
			bool insertedNext = false;
			lock (_lock)
			{
				if (_queueTracks.Count == 0)
				{
					_currentListId = "together";
					_currentList = "一起听";
					_queueTracks.Add(track);
				}
				else if (next)
				{
					int at = Math.Min(_queueTracks.Count, Math.Max(0, _index + 1));
					_queueTracks.Insert(at, track);
					ShiftShuffleHistoryLocked(at);
					if (_priorityNext.HasValue && _priorityNext.Value >= at)
					{
						_priorityNext = _priorityNext.Value + 1;
					}
					insertedNext = at == _index + 1;
				}
				else
				{
					_queueTracks.Add(track);
				}
				_queueRevision++;
			}
			if (insertedNext)
			{
				// The insert moved the old next row down one: cancel any prefetch armed for it so
				// EOF cannot crossfade into that row. Outside _lock because CancelNext can join
				// the prefetch reader, which must not hold up state readers.
				ResetMix();
			}
		});
	}

	public void Notice(string text)
	{
		lock (_lock)
		{
			_notice = I18n.Text(text);
		}
	}

	/// <summary>Rows of the helper's state file, in order, so repeated keys
	/// (<c>room_member</c>, <c>room_chat</c>, <c>lobby_room</c>, <c>room_queue_row</c>) survive:
	/// the plain dictionary the rest of the mirror uses keeps only the last one.</summary>
	List<KeyValuePair<string, string>> HelperRows()
	{
		var rows = new List<KeyValuePair<string, string>>();
		string text = Util.ReadText(Path.Combine(StateRootWithFreshFile(), "ncm_state.txt"));
		if (string.IsNullOrEmpty(text))
		{
			return rows;
		}
		foreach (string line in text.Split('\n'))
		{
			int at = line.IndexOf('=');
			if (at > 0)
			{
				rows.Add(new KeyValuePair<string, string>(line.Substring(0, at), line.Substring(at + 1).TrimEnd('\r')));
			}
		}
		return rows;
	}

	/// <summary>Mirror the helper's room rows into the tab's view. Called only while the helper
	/// holds the lock: this side must not invent a second room.</summary>
	void MirrorRoom(UiState obj)
	{
		List<KeyValuePair<string, string>> rows = HelperRows();
		if (rows.Count == 0)
		{
			return;
		}
		RoomView room = obj.Room ?? (obj.Room = new RoomView());
		room.Members.Clear();
		room.Suggestions.Clear();
		room.Chat.Clear();
		room.QueueRows.Clear();
		room.LobbyRooms.Clear();
		foreach (KeyValuePair<string, string> row in rows)
		{
			string value = row.Value;
			switch (row.Key)
			{
			case "room_role":
				room.Role = value;
				break;
			case "room_notice":
				room.Notice = value;
				break;
			case "room_auto":
				room.Auto = value == "1";
				break;
			case "room_public":
				room.Public = value == "1";
				break;
			case "room_title":
				room.Title = value;
				break;
			case "room_track":
				room.TrackTitle = value;
				break;
			case "room_artist":
				room.TrackArtist = value;
				break;
			case "room_track_state":
				room.TrackState = value;
				break;
			case "room_position":
				room.Position = Num(value);
				break;
			case "room_reconnecting":
				room.Reconnecting = value == "1";
				break;
			case "room_queue_first":
				room.QueueFirst = Math.Max(1, (int)Num(value));
				break;
			case "room_queue_total":
				room.QueueTotal = (int)Num(value);
				break;
			case "room_queue_order":
				room.QueueOrder = value;
				break;
			case "room_queue_current":
				room.QueueCurrent = (int)Num(value);
				break;
			case "room_queue_pending":
				room.QueuePending = (int)Num(value);
				break;
			case "room_queue_error":
				room.QueueError = value == "1";
				break;
			case "room_vote_count":
				room.VoteCount = (int)Num(value);
				break;
			case "room_vote_needed":
				room.VoteNeeded = (int)Num(value);
				break;
			case "room_voted":
				room.Voted = value == "1";
				break;
			case "room_voting":
				room.VotingOn = value == "1";
				break;
			case "room_requests":
				room.RequestsOn = value == "1";
				break;
			case "room_review":
				room.ReviewOn = value == "1";
				break;
			case "room_chat_draft":
				room.ChatDraft = value;
				break;
			case "lobby_state":
				room.LobbyState = value;
				break;
			case "room_member":
				{
					string[] parts = value.Split('\t');
					if (parts.Length >= 3)
					{
						room.Members.Add(new RoomMember { Role = parts[0], Self = parts[1] == "1", Name = parts[2] });
					}
					break;
				}
			case "room_suggestion":
				{
					string[] parts = value.Split('\t');
					if (parts.Length >= 3)
					{
						room.Suggestions.Add(new RoomSuggestion { Nonce = parts[0], Name = parts[1], Title = parts[2] });
					}
					break;
				}
			case "room_chat":
				{
					string[] parts = value.Split('\t');
					if (parts.Length >= 4)
					{
						room.Chat.Add(new RoomChatLine { Nonce = parts[0], Mine = parts[1] == "1", Name = parts[2], Text = parts[3] });
					}
					break;
				}
			case "room_queue_row":
				{
					string[] parts = value.Split('\t');
					if (parts.Length >= 2)
					{
						int index = (int)Num(parts[0]);
						if (index > 0)
						{
							room.QueueRows.Add(parts[1]);
							if (room.QueueFirst <= 1)
							{
								room.QueueFirst = index;
							}
						}
					}
					break;
				}
			case "lobby_room":
				{
					string[] parts = value.Split('\t');
					if (parts.Length >= 4)
					{
						room.LobbyRooms.Add(new LobbyRoom
						{
							Invitation = parts[0],
							Members = (int)Num(parts[1]),
							Host = parts[2],
							Track = parts[3],
							Title = parts.Length >= 5 ? parts[4] : ""
						});
					}
					break;
				}
			}
		}
	}

	static double Num(string text)
	{
		return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0.0;
	}
}

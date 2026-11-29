using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Hd2Qd.HD2Music;

/// <summary>
/// The listening room as the plugin knows it. The protocol (crypto, ntfy transport, the room
/// state machine) is a separate milestone: until it lands this type carries the state the tab
/// draws, mirrors the helper's rows when the helper owns the lock, and answers every action
/// with one honest notice instead of pretending a room was created.
/// </summary>
public sealed partial class Engine
{
	readonly RoomView _room = new RoomView();

	RoomView SnapshotRoom()
	{
		return _room.Copy();
	}

	/// <summary>One entry point for both UIs: the tab's buttons and the mod's
	/// <c>together …</c> commands land here, so there is only ever one implementation.</summary>
	public void RoomAct(string action, string value = null)
	{
		if (string.IsNullOrEmpty(action))
		{
			return;
		}
		lock (_lock)
		{
			_room.Notice = "一起听协议尚未接入（下一步 M1–M4）";
		}
		Util.Log("room action " + action + (string.IsNullOrEmpty(value) ? "" : " " + value));
	}

	/// <summary>Rows of the helper's state file, in order, so repeated keys
	/// (<c>room_member</c>, <c>room_chat</c>, <c>lobby_room</c>, <c>room_queue_row</c>) survive:
	/// the plain dictionary the rest of the mirror uses keeps only the last one.</summary>
	static List<KeyValuePair<string, string>> HelperRows()
	{
		var rows = new List<KeyValuePair<string, string>>();
		string text = Util.ReadText(Path.Combine(Util.Root, "ncm_state.txt"));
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
	static void MirrorRoom(UiState obj)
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

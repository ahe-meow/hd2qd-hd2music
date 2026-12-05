using System.Collections.Generic;

namespace Hd2Qd.HD2Music;

/// <summary>One member of a listening room, as published by the helper's
/// <c>room_member=&lt;role&gt;\t&lt;self&gt;\t&lt;name&gt;</c> rows.</summary>
public sealed class RoomMember
{
	public string Role = "";

	public string Name = "";

	public bool Self;
}

/// <summary>A friend's request waiting for the host to accept or refuse it.</summary>
public sealed class RoomSuggestion
{
	public string Nonce = "";

	public string Name = "";

	public string Title = "";
}

/// <summary>One chat line. <c>Mine</c> is the helper's second column, which is what lets
/// the panel mark our own messages without guessing from the name.</summary>
public sealed class RoomChatLine
{
	public string Nonce = "";

	public bool Mine;

	public string Name = "";

	public string Text = "";

	public long At;
}

/// <summary>A room listed in the public lobby. It is only a pointer: the invitation is
/// the credential, everything else is for the human choosing a room.</summary>
public sealed class LobbyRoom
{
	public string Invitation = "";

	public string Host = "";

	public int Members;

	public string Track = "";

	public string Title = "";

	public long At;
}

/// <summary>The listening room as the tab draws it. Filled from the engine's own room
/// state, or mirrored from the helper's state file while the helper owns the lock; the
/// tab never talks to the network itself.</summary>
public sealed class RoomView
{
	public string Role = "";

	public string Notice = "";

	public bool Reconnecting;

	public string PendingNonce = "";

	public string PendingSong = "";

	public bool Auto;

	public string TrackTitle = "";

	public string TrackArtist = "";

	public string TrackState = "";

	public double Position;

	public double Duration;

	public int QueueFirst = 1;

	public int QueueTotal;

	public string QueueOrder = "order";

	public int QueueCurrent;

	public List<string> QueueRows = new List<string>();

	public int QueuePending;

	public bool QueueError;

	public List<RoomMember> Members = new List<RoomMember>();

	public List<RoomSuggestion> Suggestions = new List<RoomSuggestion>();

	public bool VoteEnabled;

	public int VoteCount;

	public int VoteNeeded;

	public bool Voted;

	public bool VotingOn = true;

	public bool RequestsOn = true;

	public bool ReviewOn = true;

	public bool Public;

	public string Title = "";

	public List<RoomChatLine> Chat = new List<RoomChatLine>();

	public string ChatDraft = "";

	public string ChatDraftId = "";

	public string ChatDraftKind = "";

	public string LobbyState = "idle";

	public List<LobbyRoom> LobbyRooms = new List<LobbyRoom>();

	public string LastInvitation = "";

	public string LastRole = "";

	public string LastTitle = "";

	public string LastHost = "";

	public int LastMembers;

	public long LastSavedAt;

	public string RejoinState = "idle";

	public bool InRoom => Role == "host" || Role == "guest";

	public bool IsHost => Role == "host";

	/// <summary>A copy for the UI thread: the engine keeps writing its own instance.</summary>
	public RoomView Copy()
	{
		RoomView copy = (RoomView)MemberwiseClone();
		copy.QueueRows = new List<string>(QueueRows ?? new List<string>());
		copy.Members = new List<RoomMember>(Members ?? new List<RoomMember>());
		copy.Suggestions = new List<RoomSuggestion>(Suggestions ?? new List<RoomSuggestion>());
		copy.Chat = new List<RoomChatLine>(Chat ?? new List<RoomChatLine>());
		copy.LobbyRooms = new List<LobbyRoom>(LobbyRooms ?? new List<LobbyRoom>());
		return copy;
	}
}

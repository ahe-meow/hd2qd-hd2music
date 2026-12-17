using System.Web.Script.Serialization;

namespace Hd2Qd.HD2Music;

public sealed class Track
{
	public string Id;

	public string Title = "";

	public string Artist = "";

	public string Album = "";

	public double Duration;

	public string CoverUrl = "";

	/// <summary>Online source id: "" or "netease" is NetEase, "kugou" is Kugou Music. Older
	/// queue/history files carry no source and default to NetEase.</summary>
	public string Source = "";

	/// <summary>Non-empty for local-library tracks: the file path handed to the decoder.</summary>
	public string LocalPath = "";

	/// <summary>Cover bytes already in hand for a local track. The engine leaves this empty and
	/// reads the art from the file on demand (Engine.LocalCoverBytes), keyed by LocalPath and
	/// CoverStamp; a caller that already has the bytes may set it to skip that read. Never
	/// written to ncm_queue.json: a whole local library's art would rewrite tens of megabytes
	/// every ten seconds.</summary>
	[ScriptIgnore]
	public byte[] CoverBytes = new byte[0];

	/// <summary>art_stamp of the chosen sidecar (size + mtime), empty for an embedded cover. Part
	/// of the art cache key so replacing the image invalidates the decoded texture.</summary>
	public string CoverStamp = "";

	/// <summary>Populated only for radio programs: publish time in milliseconds since epoch.</summary>
	public long PublishTime;

	public override string ToString()
	{
		return Title + (string.IsNullOrEmpty(Artist) ? "" : (" - " + Artist));
	}
}

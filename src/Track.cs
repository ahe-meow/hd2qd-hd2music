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

	/// <summary>Non-empty for local-library tracks: the file path handed to the decoder.</summary>
	public string LocalPath = "";

	/// <summary>Embedded cover bytes of a local track, decoded by CoverService.LoadBytes. A sidecar
	/// image is read into this same field at index time so the decode path stays shared. Never
	/// written to ncm_queue.json: a whole local library's art would rewrite tens of megabytes
	/// every ten seconds. Engine.RestoreQueueFrom re-attaches it from the local index by id.</summary>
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

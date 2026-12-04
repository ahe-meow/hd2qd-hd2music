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

	/// <summary>Embedded cover bytes of a local track, decoded by CoverService.LoadBytes.</summary>
	public byte[] CoverBytes = new byte[0];

	/// <summary>Populated only for radio programs: publish time in milliseconds since epoch.</summary>
	public long PublishTime;

	public override string ToString()
	{
		return Title + (string.IsNullOrEmpty(Artist) ? "" : (" - " + Artist));
	}
}

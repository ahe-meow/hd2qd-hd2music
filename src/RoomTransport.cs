using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>The ntfy.sh side of 一起听: one POST to publish, one long-poll to read. Both are
/// deliberately synchronous and called from the room's own worker, never from the UI thread.
/// The limits and headers mirror the helper so a packet accepted there is accepted here.</summary>
internal static class RoomTransport
{
	public const string LobbyUrl = "https://ntfy.sh/hd2music-public-lobby-v1";

	/// <summary>Verify seam: an offline feed supplies the lines the room worker would read from
	/// ntfy. The production stream is the default; no room code depends on the injection.</summary>
	internal static Action<string, string, Action<string>> StreamSource;

	/// <summary>Verify seam: an offline poll supplies the response body the room worker would
	/// read from ntfy. The production request is the default; no room code depends on it.</summary>
	internal static Func<string, string, string> PollBodySource;

	static HttpWebRequest Request(string url, string method, int timeout)
	{
		var request = (HttpWebRequest)WebRequest.Create(url);
		if (HttpProxyHelper.TryGet(new Uri(url), out WebProxy proxy))
		{
			request.Proxy = proxy;
		}
		request.Method = method;
		request.AllowAutoRedirect = false;
		request.Timeout = timeout;
		request.ReadWriteTimeout = timeout;
		request.KeepAlive = false;
		request.Headers["Firebase"] = "no";
		return request;
	}

	public static void Send(string url, string payload, int timeout = 5000)
	{
		HttpWebRequest request = Request(url, "POST", timeout);
		request.ContentType = "text/plain; charset=utf-8";
		byte[] bytes = new UTF8Encoding(false).GetBytes(payload ?? "");
		request.ContentLength = bytes.Length;
		using (Stream stream = request.GetRequestStream())
		{
			stream.Write(bytes, 0, bytes.Length);
		}
		using (WebResponse response = request.GetResponse())
		{
			response.Close();
		}
	}

	/// <summary>ntfy's streaming endpoint: lines arrive as they are published and the request
	/// stays open until the relay closes it. A 429 carries Retry-After in a response header.</summary>
	public static void Stream(string url, string since, Action<string> line, int timeout = 65000)
	{
		Action<string, string, Action<string>> source = StreamSource;
		if (source != null)
		{
			source(url, since, line);
			return;
		}
		HttpWebRequest request = Request(url + "/json?since=" + since, "GET", timeout);
		using (WebResponse response = request.GetResponse())
		using (StreamReader reader = new StreamReader(response.GetResponseStream(), new UTF8Encoding(false, false)))
		{
			string row;
			while ((row = reader.ReadLine()) != null)
			{
				if (row.Length <= 32768)
				{
					line(row);
				}
			}
		}
	}

	/// <summary>Read one batch of ntfy events. Returns only the message bodies, already size
	/// checked; a response over 256 KiB is rejected the same way the helper rejects it.</summary>
	public static List<string> Poll(string url, string since, int timeout = 5000)
	{
		var messages = new List<string>();
		string body;
		Func<string, string, string> source = PollBodySource;
		if (source != null)
		{
			body = source(url, since) ?? "";
		}
		else
		{
			HttpWebRequest request = Request(url + "/json?poll=1&since=" + since, "GET", timeout);
			using (WebResponse response = request.GetResponse())
			using (var stream = new MemoryStream())
			{
				byte[] chunk = new byte[8192];
				int read;
				while ((read = response.GetResponseStream().Read(chunk, 0, chunk.Length)) > 0)
				{
					stream.Write(chunk, 0, read);
					if (stream.Length > 262144)
					{
						throw new IOException("ntfy response too large");
					}
				}
				body = new UTF8Encoding(false, false).GetString(stream.ToArray());
			}
		}
		foreach (string line in body.Split('\n'))
		{
			if (line.Length == 0)
			{
				continue;
			}
			// The topic is public: any JSON object or half-written line can arrive. One bad
			// line is not a transport failure, so skip only it and keep the valid messages
			// behind it in this batch, exactly as RoomFeed.Drain already does for streaming.
			try
			{
				Dictionary<string, object> envelope = RoomJson.Parse(line.TrimEnd('\r'));
				if (envelope == null || !envelope.TryGetValue("event", out object eventValue)
					|| !string.Equals(RoomJson.Str(eventValue), "message", StringComparison.Ordinal))
				{
					continue;
				}
				if (envelope.TryGetValue("message", out object message) && message is string text)
				{
					messages.Add(text);
				}
			}
			catch
			{
				// A bad envelope is one bad line, not a relay failure.
			}
		}
		return messages;
	}
}

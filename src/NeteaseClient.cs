using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Hd2Qd.HD2Music;

/// <summary>The cookies a successful QR poll produced. Scan hands these back instead of
/// writing them into Api.Session: a poll already in flight may be stale by the time its
/// result is inspected, and only the caller knows whether its auth generation is current.</summary>
internal sealed class QrLoginCookies
{
	public readonly Dictionary<string, string> Cookies;

	public QrLoginCookies(Dictionary<string, string> cookies)
	{
		Cookies = cookies;
	}
}

public sealed class NeteaseClient
{
	public const string Base = "https://music.163.com";

	public const string QrApi = "https://interface.music.163.com/api/login/qrcode/";

	public static readonly string[] QualityLevels = new string[5] { "standard", "higher", "exhigh", "lossless", "hires" };

	private static readonly Dictionary<int, string> QrVerification = new Dictionary<int, string>
	{
		{ -462, "网易云要求完成安全验证（-462）" },
		{ 8810, "网易云提示当前网络环境存在风险（8810）" },
		{ 8821, "网易云要求切换登录方式（8821）" }
	};

	public Session Session { get; set; }

	public Session QrSession { get; private set; }

	// Test seam for the QR HTTP response. Lets Verify drive the real Scan()/Save() path
	// without a network call; production always uses QrRequest's plain HttpJson.Send.
	internal static Func<string, Dictionary<string, object>, KeyValuePair<int?, Dictionary<string, object>>> QrRequestSource;

	private string Root
	{
		get
		{
			string directoryName = Path.GetDirectoryName(Session.FilePath);
			if (!string.IsNullOrEmpty(directoryName))
			{
				return directoryName;
			}
			return Util.Root;
		}
	}

	public NeteaseClient(Session session)
	{
		Session = session;
	}

	private Session SideSession(string name)
	{
		return new Session(Path.Combine(Root, name));
	}

	/// <summary>The one place a side session is seeded with the caller's auth cookies. Clear the
	/// cookies read from disk first, then copy the supplied set so an endpoint never runs with a
	/// stale or anonymous identity.</summary>
	private Session SideSession(string name, Dictionary<string, string> cookies)
	{
		Session session = SideSession(name);
		if (cookies == null)
		{
			return session;
		}
		session.Cookies.Clear();
		foreach (KeyValuePair<string, string> cookie in cookies)
		{
			session.Cookies[cookie.Key] = cookie.Value;
		}
		return session;
	}

	private KeyValuePair<int?, Dictionary<string, object>> QrRequest(string path, Dictionary<string, object> extra = null)
	{
		if (QrRequestSource != null)
		{
			return QrRequestSource(path, extra);
		}
		Dictionary<string, string> dictionary = new Dictionary<string, string> { { "type", "3" } };
		if (extra != null)
		{
			foreach (KeyValuePair<string, object> item in extra)
			{
				dictionary[item.Key] = HttpJson.FormValue(item.Value);
			}
		}
		Dictionary<string, object> dictionary2;
		try
		{
			dictionary2 = Util.Obj(Util.Parse(HttpJson.Send("https://interface.music.163.com/api/login/qrcode/" + path, QrSession, dictionary, "POST")));
		}
		catch (ApiException ex)
		{
			int? num = ex.Code ?? HttpJson.ExtractCode(ex.Body);
			if (num.HasValue && QrVerification.ContainsKey(num.Value))
			{
				throw new QrVerificationRequired(QrVerification[num.Value]);
			}
			throw;
		}
		if (dictionary2 == null)
		{
			throw new ApiException("invalid QR response");
		}
		int? key = (dictionary2.ContainsKey("code") ? new int?((int)Util.Long(dictionary2, "code", 0L)) : ((int?)null));
		if (key.HasValue && QrVerification.ContainsKey(key.Value))
		{
			throw new QrVerificationRequired(QrVerification[key.Value]);
		}
		return new KeyValuePair<int?, Dictionary<string, object>>(key, dictionary2);
	}

	public string Qr()
	{
		QrSession = SideSession("ncm_pending_login.json");
		QrSession.Cookies.Clear();
		KeyValuePair<int?, Dictionary<string, object>> keyValuePair = QrRequest("unikey");
		string text = Util.Str(keyValuePair.Value, "unikey");
		if (keyValuePair.Key != 200 || string.IsNullOrEmpty(text))
		{
			throw new ApiException("missing QR key");
		}
		return text;
	}

	public object Scan(string key)
	{
		if (QrSession == null)
		{
			throw new ApiException("no QR session");
		}
		KeyValuePair<int?, Dictionary<string, object>> keyValuePair = QrRequest("client/login", new Dictionary<string, object> { { "key", key } });
		int? key2 = keyValuePair.Key;
		if (key2 == 803)
		{
			object value = null;
			keyValuePair.Value.TryGetValue("cookie", out value);
			string text = value as string;
			if (text == null)
			{
				List<object> source = Util.List(value);
				text = string.Join("; ", source.OfType<string>());
			}
			if (!string.IsNullOrEmpty(text))
			{
				QrSession.SetCookie(text);
			}
			if (!QrSession.Cookies.TryGetValue("MUSIC_U", out var _))
			{
				return "missing_cookie";
			}
			Dictionary<string, string> dictionary = new Dictionary<string, string>();
			string[] array = new string[3] { "MUSIC_U", "__csrf", "NMTID" };
			foreach (string key3 in array)
			{
				if (QrSession.Cookies.TryGetValue(key3, out var value3))
				{
					dictionary[key3] = value3;
				}
			}
			// Never write the live session here. This poll can outlive the QR request it
			// belongs to; ScanLogin publishes these cookies only after its generation check.
			return new QrLoginCookies(dictionary);
		}
		if (!key2.HasValue)
		{
			return 0;
		}
		return key2.Value;
	}

	public Dictionary<string, object> ApiCall(string path, Dictionary<string, object> payload = null, string method = "GET")
	{
		return ApiCallWith(Session, path, payload, method);
	}

	private Dictionary<string, object> ApiCallWith(Session session, string path, Dictionary<string, object> payload, string method)
	{
		Dictionary<string, object> dictionary = payload ?? new Dictionary<string, object>();
		string text = "";
		try
		{
			string text2;
			if (method == "GET")
			{
				Dictionary<string, string> dictionary2 = new Dictionary<string, string>();
				foreach (KeyValuePair<string, object> item in dictionary)
				{
					dictionary2[item.Key] = HttpJson.FormValue(item.Value);
				}
				text2 = HttpJson.Send("https://music.163.com" + path + HttpJson.Query(dictionary2), session);
			}
			else
			{
				Dictionary<string, string> dictionary3 = new Dictionary<string, string>();
				foreach (KeyValuePair<string, object> item2 in dictionary)
				{
					dictionary3[item2.Key] = HttpJson.FormValue(item2.Value);
				}
				text2 = HttpJson.Send("https://music.163.com" + path, session, dictionary3, "POST");
			}
			Dictionary<string, object> dictionary4;
			try
			{
				dictionary4 = Util.Obj(Util.Parse(text2));
			}
			catch (ArgumentException)
			{
				// JavaScriptSerializer rejects an anti-bot HTML page. Treat that like a
				// non-200 code so the weapi fallback below still gets a chance to answer.
				throw new ApiException("plain endpoint returned non-JSON for " + path, null, text2);
			}
			if (dictionary4 == null)
			{
				throw new ApiException("invalid JSON from " + path);
			}
			int num = (int)Util.Long(dictionary4, "code", 200L);
			if (num == 200 || !dictionary4.ContainsKey("code"))
			{
				return dictionary4;
			}
			text = "plain endpoint answered code " + num;
		}
		catch (ApiException ex)
		{
			text = ex.Message;
		}
		Dictionary<string, string> form = Weapi.Params(dictionary, session.Csrf);
		string text3 = HttpJson.Send("https://music.163.com" + Weapi.Path(path), session, form, "POST");
		Dictionary<string, object> weapi;
		try
		{
			weapi = Util.Obj(Util.Parse(text3));
		}
		catch (ArgumentException)
		{
			throw new ApiException(text + "\nweapi fallback returned non-JSON", null, text3);
		}
		return weapi ?? throw new ApiException(text + "\nweapi fallback returned invalid JSON", null, text3);
	}

	private List<Track> TrackRows(object rows)
	{
		List<Track> list = new List<Track>();
		foreach (object item in Util.List(rows))
		{
			Dictionary<string, object> dictionary = Util.Obj(item);
			if (dictionary == null || !dictionary.TryGetValue("id", out var value))
			{
				continue;
			}
			string text = Util.IdOf(value);
			if (!string.IsNullOrEmpty(text))
			{
				Track track = SongRow(dictionary);
				track.Id = text;
				if (track.Duration <= 0.0 && dictionary.ContainsKey("duration"))
				{
					track.Duration = Util.Double(dictionary, "duration") / 1000.0;
				}
				list.Add(track);
			}
		}
		return list;
	}

	public AccountInfo Account()
	{
		Dictionary<string, object> dictionary = ApiCall("/api/nuser/account/get");
		int num = (int)Util.Long(dictionary, "code", 0L);
		if (num != 0 && num != 200)
		{
			throw new ApiException("account request failed");
		}
		Dictionary<string, object> dictionary2 = Util.Obj(dictionary.ContainsKey("profile") ? dictionary["profile"] : null);
		Dictionary<string, object> dictionary3 = Util.Obj(dictionary.ContainsKey("account") ? dictionary["account"] : null);
		string text = ((dictionary2 != null) ? Util.Str(dictionary2, "userId") : null);
		if (string.IsNullOrEmpty(text) && dictionary3 != null)
		{
			text = Util.Str(dictionary3, "id");
		}
		return new AccountInfo
		{
			Uid = (text ?? ""),
			Nickname = ((dictionary2 != null) ? Util.Clean(Util.Str(dictionary2, "nickname")) : "")
		};
	}

	public List<Playlist> Playlists(string uid)
	{
		List<Playlist> list = new List<Playlist>();
		for (int i = 0; i < 2000; i += 100)
		{
			Dictionary<string, object> dictionary = ApiCall("/api/user/playlist", new Dictionary<string, object>
			{
				{ "uid", uid },
				{ "limit", 100 },
				{ "offset", i }
			});
			if ((int)Util.Long(dictionary, "code", 0L) != 200)
			{
				throw new ApiException("playlist request failed");
			}
			List<object> list2 = Util.List(dictionary.ContainsKey("playlist") ? dictionary["playlist"] : null);
			foreach (object item in list2)
			{
				Dictionary<string, object> dictionary2 = Util.Obj(item);
				if (dictionary2 != null)
				{
					list.Add(new Playlist
					{
						Id = Util.IdOf(dictionary2.ContainsKey("id") ? dictionary2["id"] : null),
						Name = Util.Clean(Util.Str(dictionary2, "name")),
						CoverUrl = (Util.Str(dictionary2, "coverImgUrl") ?? "")
					});
				}
			}
			if (!Util.Bool(dictionary, "more") || list2.Count == 0)
			{
				break;
			}
		}
		return list;
	}

	public List<Track> Tracks(string playlist)
	{
		Dictionary<string, object> dictionary = ApiCall("/api/v6/playlist/detail", new Dictionary<string, object>
		{
			{ "id", playlist },
			{ "n", 1000 },
			{ "s", 8 }
		});
		Dictionary<string, object> dictionary2 = Util.Obj(dictionary.ContainsKey("playlist") ? dictionary["playlist"] : null);
		if (dictionary2 == null)
		{
			throw new ApiException("playlist detail request failed");
		}
		Dictionary<string, Track> dictionary3 = new Dictionary<string, Track>(StringComparer.Ordinal);
		foreach (object item in Util.List(dictionary2.ContainsKey("tracks") ? dictionary2["tracks"] : null))
		{
			Dictionary<string, object> dictionary4 = Util.Obj(item);
			if (dictionary4 != null)
			{
				Track track = SongRow(dictionary4);
				dictionary3[track.Id] = track;
			}
		}
		List<Track> list = new List<Track>();
		foreach (object item2 in Util.List(dictionary2.ContainsKey("trackIds") ? dictionary2["trackIds"] : null))
		{
			Dictionary<string, object> dictionary5 = Util.Obj(item2);
			if (dictionary5 != null)
			{
				string text = Util.IdOf(dictionary5.ContainsKey("id") ? dictionary5["id"] : null);
				// trackIds can be longer than the partial tracks payload. A row with only an
				// id has no title or artist: fabricating a Track here produced the blank detail
				// rows that Play All then enqueued. Keep only rows we actually have data for.
				if (dictionary3.TryGetValue(text, out var value))
				{
					list.Add(value);
				}
			}
		}
		return list;
	}

	public List<Playlist> Recommendations()
	{
		Session session = SideSession("ncm_public_recommendations.json");
		List<Playlist> rows = new List<Playlist>();
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		string lastCause = null;
		Collect("/api/personalized/playlist", new Dictionary<string, object>
		{
			{ "limit", 48 },
			{ "total", true },
			{ "n", 48 }
		}, "result");
		if (rows.Count < 24)
		{
			Random random = new Random();
			Collect("/api/playlist/list", new Dictionary<string, object>
			{
				{ "cat", "全部" },
				{ "order", "hot" },
				{ "limit", 24 },
				{
					"offset",
					(new int[4] { 0, 24, 48, 72 })[random.Next(4)]
				},
				{ "total", true }
			}, "playlists");
		}
		if (rows.Count == 0)
		{
			throw new ApiException(string.IsNullOrEmpty(lastCause)
				? "recommendation request returned no playlists"
				: "recommendation request returned no playlists: " + lastCause);
		}
		return rows;
		void Collect(string endpoint, Dictionary<string, object> parameters, string field)
		{
			try
			{
				Dictionary<string, object> dictionary = ApiCallOn(session, endpoint, parameters, "POST");
				if ((int)Util.Long(dictionary, "code", 0L) != 200)
				{
					return;
				}
				foreach (object item in Util.List(dictionary.ContainsKey(field) ? dictionary[field] : null))
				{
					Dictionary<string, object> dictionary2 = Util.Obj(item);
					if (dictionary2 != null)
					{
						string text = Util.IdOf(dictionary2.ContainsKey("id") ? dictionary2["id"] : null);
						string text2 = Util.Clean(Util.Str(dictionary2, "name"));
						if (!string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(text2) && text.All(char.IsDigit) && !seen.Contains(text))
						{
							seen.Add(text);
							rows.Add(new Playlist
							{
								Id = text,
								Name = ((text2.Length > 120) ? text2.Substring(0, 120) : text2),
								CoverUrl = (Util.Str(dictionary2, "picUrl") ?? Util.Str(dictionary2, "coverImgUrl") ?? "")
							});
							if (rows.Count >= 48)
							{
								break;
							}
						}
					}
				}
			}
			catch (Exception ex)
			{
				// Keep the concrete cause (405, weapi code 400, ...) so the status bar can
				// say why there were no playlists instead of only reporting an empty result.
				lastCause = ex.Message;
			}
		}
	}

	public List<Track> PersonalizedTracks(string kind, Dictionary<string, string> cookies)
	{
		Session session = SideSession("ncm_personalized_tracks.json", cookies);
		string path = ((kind == "daily") ? "/api/v3/discovery/recommend/songs" : "/api/v1/radio/get");
		Dictionary<string, object> dictionary = ApiCallOn(session, path, null, "POST");
		if ((int)Util.Long(dictionary, "code", 0L) != 200)
		{
			throw new ApiException("personalized music request failed");
		}
		object obj = (dictionary.ContainsKey("data") ? dictionary["data"] : null);
		if (kind == "daily")
		{
			Dictionary<string, object> dictionary2 = Util.Obj(obj);
			return TrackRows((dictionary2 != null && dictionary2.ContainsKey("dailySongs")) ? dictionary2["dailySongs"] : null);
		}
		return TrackRows(obj);
	}

	public BrowsePage<Track> SearchTracksPage(string keyword, Dictionary<string, string> cookies, int offset)
	{
		Session session = SideSession("ncm_song_search.json", cookies);
		Dictionary<string, object> dictionary = ApiCallOn(session, "/api/cloudsearch/pc", new Dictionary<string, object>
		{
			{ "s", keyword },
			{ "type", 1 },
			{ "limit", 25 },
			{ "offset", offset }
		}, "POST");
		if ((int)Util.Long(dictionary, "code", 0L) != 200)
		{
			throw new ApiException("search request failed");
		}
		Dictionary<string, object> result = Util.Obj(dictionary.ContainsKey("result") ? dictionary["result"] : null);
		var page = new BrowsePage<Track>();
		page.Rows = TrackRows((result != null && result.ContainsKey("songs")) ? result["songs"] : null).Take(25).ToList();
		page.Offset = Math.Max(0, offset) + page.Rows.Count;
		long total = Util.Long(result, "songCount", 0L);
		page.More = page.Rows.Count > 0 && ((total > 0 && page.Offset < total) || page.Rows.Count == 25);
		return page;
	}

	public BrowsePage<Playlist> RecommendationPage(int offset, HashSet<string> exclude)
	{
		Session session = SideSession("ncm_public_recommendations.json");
		Dictionary<string, object> dictionary = ApiCallOn(session, "/api/playlist/list", new Dictionary<string, object>
		{
			{ "cat", "全部" },
			{ "order", "hot" },
			{ "limit", 8 },
			{ "offset", offset },
			{ "total", true }
		}, "POST");
		if ((int)Util.Long(dictionary, "code", 0L) != 200)
		{
			throw new ApiException("playlist page request failed");
		}
		var page = new BrowsePage<Playlist>();
		int next = Math.Max(0, offset);
		foreach (object item in Util.List(dictionary.ContainsKey("playlists") ? dictionary["playlists"] : null))
		{
			Dictionary<string, object> row = Util.Obj(item);
			next++;
			if (row == null)
			{
				continue;
			}
			string id = Util.Str(row, "id", "");
			string name = Util.Clean(Util.Str(row, "name", ""));
			if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit) || string.IsNullOrEmpty(name)
				|| (exclude != null && exclude.Contains(id)))
			{
				continue;
			}
			page.Rows.Add(new Playlist
			{
				Id = id,
				Name = name.Length > 120 ? name.Substring(0, 120) : name,
				CoverUrl = Util.Str(row, "picUrl", Util.Str(row, "coverImgUrl", ""))
			});
			if (exclude != null)
			{
				exclude.Add(id);
			}
			if (page.Rows.Count == 8)
			{
				break;
			}
		}
		page.Offset = next;
		page.More = Util.Bool(dictionary, "more", page.Rows.Count == 8) && page.Rows.Count > 0;
		return page;
	}

	public BrowsePage<RadioChannel> SearchRadios(string keyword, Dictionary<string, string> cookies, int offset)
	{
		if (string.IsNullOrWhiteSpace(keyword))
		{
			return new BrowsePage<RadioChannel> { Offset = offset };
		}
		Session session = SideSession("ncm_radio_directory.json", cookies);
		Dictionary<string, object> dictionary = ApiCallOn(session, "/api/search/get/web", new Dictionary<string, object>
		{
			{ "s", keyword },
			{ "type", 1009 },
			{ "limit", 30 },
			{ "offset", offset },
			{ "total", true }
		}, "POST");
		if ((int)Util.Long(dictionary, "code", 0L) != 200)
		{
			throw new ApiException("radio search request failed");
		}
		Dictionary<string, object> result = Util.Obj(dictionary.ContainsKey("result") ? dictionary["result"] : null);
		List<object> raw = Util.List((result != null && result.ContainsKey("djRadios")) ? result["djRadios"] : null).Take(30).ToList();
		BrowsePage<RadioChannel> page = new BrowsePage<RadioChannel>();
		page.Rows = RadioRows(raw);
		page.Offset = offset + raw.Count;
		long total = Util.Long(result, "djRadiosCount", Util.Long(result, "djRadioCount", 0L));
		page.More = raw.Count > 0 && (Util.Bool(result, "hasMore", false) || (total > 0 && page.Offset < total) || raw.Count == 30);
		return page;
	}

	/// <summary>The rows of a radio listing, dropping anything the game could not open: an id that
	/// is not a number, or a channel with no name.</summary>
	private static List<RadioChannel> RadioRows(List<object> raw)
	{
		var list = new List<RadioChannel>();
		foreach (object item in raw)
		{
			Dictionary<string, object> row = Util.Obj(item);
			if (row == null)
			{
				continue;
			}
			string id = Util.Str(row, "id", "");
			string name = Util.Clean(Util.Str(row, "name", ""));
			if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit) || string.IsNullOrEmpty(name))
			{
				continue;
			}
			list.Add(new RadioChannel
			{
				Id = id,
				Name = name,
				Description = Util.Clean(Util.Str(row, "desc", Util.Str(row, "category", "")))
			});
		}
		return list;
	}

	public List<Track> SearchTracks(string keyword, Dictionary<string, string> cookies)
	{
		Session session = SideSession("ncm_song_search.json", cookies);
		Dictionary<string, object> dictionary = ApiCallOn(session, "/api/cloudsearch/pc", new Dictionary<string, object>
		{
			{ "s", keyword },
			{ "type", 1 },
			{ "limit", 25 },
			{ "offset", 0 }
		}, "POST");
		if ((int)Util.Long(dictionary, "code", 0L) != 200)
		{
			throw new ApiException("search request failed");
		}
		Dictionary<string, object> dictionary2 = Util.Obj(dictionary.ContainsKey("result") ? dictionary["result"] : null);
		object rows = ((dictionary2 != null && dictionary2.ContainsKey("songs")) ? dictionary2["songs"] : null);
		return TrackRows(rows).Take(25).ToList();
	}

	public BrowsePage<RadioChannel> RadioDirectory(Dictionary<string, string> cookies, int offset)
	{
		Session session = SideSession("ncm_radio_directory.json", cookies);
		Dictionary<string, object> dictionary = ApiCallOn(session, "/api/djradio/hot/v1", new Dictionary<string, object>
		{
			{ "limit", 20 },
			{ "offset", offset }
		}, "POST");
		if ((int)Util.Long(dictionary, "code", 0L) != 200)
		{
			throw new ApiException("radio directory request failed");
		}
		List<object> raw = Util.List(dictionary.ContainsKey("djRadios") ? dictionary["djRadios"] : null).Take(20).ToList();
		BrowsePage<RadioChannel> page = new BrowsePage<RadioChannel>();
		page.Rows = RadioRows(raw);
		page.Offset = offset + raw.Count;
		page.More = raw.Count > 0 && Util.Bool(dictionary, "more", raw.Count == 20);
		return page;
	}

	public BrowsePage<Track> RadioPrograms(string identifier, Dictionary<string, string> cookies, int offset)
	{
		Session session = SideSession("ncm_radio_programs.json", cookies);
		Dictionary<string, object> dictionary = ApiCallOn(session, "/api/dj/program/byradio", new Dictionary<string, object>
		{
			{ "radioId", identifier },
			{ "limit", 20 },
			{ "offset", offset },
			{ "asc", false }
		}, "POST");
		if ((int)Util.Long(dictionary, "code", 0L) != 200)
		{
			throw new ApiException("radio programs request failed");
		}
		List<object> raw = Util.List(dictionary.ContainsKey("programs") ? dictionary["programs"] : null).Take(20).ToList();
		BrowsePage<Track> page = new BrowsePage<Track>();
		foreach (object item in raw)
		{
			Dictionary<string, object> dictionary2 = Util.Obj(item);
			if (dictionary2 == null)
			{
				continue;
			}
			Dictionary<string, object> dictionary3 = Util.Obj(dictionary2.ContainsKey("mainSong") ? dictionary2["mainSong"] : null);
			if (dictionary3 == null)
			{
				continue;
			}
			Track track = SongRow(dictionary3);
			if (!string.IsNullOrEmpty(track.Id))
			{
				track.Title = Util.Clean(Util.Str(dictionary2, "name")) ?? track.Title;
				track.CoverUrl = Util.Str(dictionary2, "coverUrl") ?? track.CoverUrl;
				long published = Util.Long(dictionary2, "publishTime", 0L);
				if (published <= 0L) published = Util.Long(dictionary2, "createTime", 0L);
				track.PublishTime = published;
				Dictionary<string, object> dictionary4 = Util.Obj(dictionary2.ContainsKey("dj") ? dictionary2["dj"] : null);
				if (dictionary4 != null)
				{
					track.Artist = Util.Clean(Util.Str(dictionary4, "nickname")) ?? track.Artist;
				}
				double num = Util.Double(dictionary2, "duration") / 1000.0;
				if (num > 0.0)
				{
					track.Duration = num;
				}
				page.Rows.Add(track);
			}
		}
		page.Offset = offset + raw.Count;
		page.More = raw.Count > 0 && Util.Bool(dictionary, "more", raw.Count == 20);
		return page;
	}

	public string Stream(string song, string level = "standard", Session session = null)
	{
		long result;
		object item = (long.TryParse(song, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) ? ((object)result) : song);
		Dictionary<string, object> dictionary = ApiCallOn(session ?? Session, "/api/song/enhance/player/url/v1", new Dictionary<string, object>
		{
			{
				"ids",
				Util.Serialize(new List<object> { item })
			},
			{ "level", level },
			{
				"encodeType",
				(level == "lossless" || level == "hires") ? "flac" : "mp3"
			}
		}, "POST");
		List<object> list = Util.List(dictionary.ContainsKey("data") ? dictionary["data"] : null);
		Dictionary<string, object> dictionary2 = ((list.Count > 0) ? Util.Obj(list[0]) : null);
		if (dictionary2 == null)
		{
			return null;
		}
		if ((int)Util.Long(dictionary2, "code", 0L) != 200)
		{
			return null;
		}
		string text = Util.Str(dictionary2, "url");
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		if (dictionary2.ContainsKey("freeTrialInfo") && dictionary2["freeTrialInfo"] != null)
		{
			return null;
		}
		if (!Uri.TryCreate(text, UriKind.Absolute, out var result2))
		{
			return null;
		}
		if (result2.Scheme != "http" && result2.Scheme != "https")
		{
			return null;
		}
		if (!string.IsNullOrEmpty(result2.UserInfo))
		{
			return null;
		}
		string host = result2.Host;
		if (!(host == "music.163.com") && !host.EndsWith(".music.163.com", StringComparison.OrdinalIgnoreCase) && !(host == "music.126.net") && !host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		return text;
	}

	public string PreferredStream(string song, string level, Dictionary<string, string> cookies = null)
	{
		Session session = null;
		if (cookies != null)
		{
			session = SideSession("ncm_prefetch_session.json", cookies);
		}
		string text = Stream(song, level, session);
		if (text == null && level != "standard")
		{
			text = Stream(song, "standard", session);
		}
		return text;
	}

	public List<LyricLine> LyricsFor(string song)
	{
		return LyricsFor(song, null);
	}

	/// <summary>Lyric provider of the last LyricsFor call on this thread: "netease",
	/// the fallback provider ("qq"/"lrclib") or "". 1.5.7 reads it as lyric_source.</summary>
	[ThreadStatic]
	internal static string LastLyricsSource;

	internal static string LyricsSource(bool hasNeteaseRows, int fallbackRows, string fallbackProvider)
	{
		if (hasNeteaseRows)
		{
			return "netease";
		}
		return fallbackRows > 0 && !string.IsNullOrEmpty(fallbackProvider) ? fallbackProvider : "";
	}

	/// <summary>When <paramref name="stillCurrent"/> is supplied it is re-checked before every
	/// network step, so a newer play request or Stop can cut a slow opt-in lookup short instead
	/// of holding the single command worker through all six sequential HTTP calls.</summary>
	public List<LyricLine> LyricsFor(string song, Func<bool> stillCurrent)
	{
		LastLyricsSource = "";
		Func<bool> current = () => stillCurrent == null || stillCurrent();
		var emptyRows = new List<LyricLine>();
		if (!current())
		{
			return emptyRows;
		}
		Session session = SideSession("ncm_public_lyrics.json");
		Dictionary<string, object> dictionary;
		try
		{
			if (!current())
			{
				return emptyRows;
			}
			dictionary = ApiCallOn(session, "/api/song/lyric/v1", new Dictionary<string, object>
			{
				{ "id", song },
				{ "lv", 0 },
				{ "yv", 0 },
				{ "tv", 0 },
				{ "ytv", 0 },
				{ "rv", 0 },
				{ "yrv", 0 }
			});
		}
		catch
		{
			dictionary = new Dictionary<string, object>();
		}
		Dictionary<string, object> dictionary2 = Util.Obj(dictionary.ContainsKey("yrc") ? dictionary["yrc"] : null);
		Dictionary<string, object> dictionary3 = Util.Obj(dictionary.ContainsKey("lrc") ? dictionary["lrc"] : null);
		string obj2 = ((dictionary2 != null) ? Util.Str(dictionary2, "lyric") : null);
		string text = ((dictionary3 != null) ? Util.Str(dictionary3, "lyric") : null);
		List<LyricLine> list = Lyrics.WordLyrics(obj2);
		if (string.IsNullOrEmpty(text) && list.Count == 0 && current())
		{
			Dictionary<string, object> dictionary4 = ApiCallOn(session, "/api/song/lyric", new Dictionary<string, object>
			{
				{ "id", song },
				{ "lv", -1 },
				{ "tv", -1 }
			});
			Dictionary<string, object> dictionary5 = Util.Obj(dictionary4.ContainsKey("lrc") ? dictionary4["lrc"] : null);
			text = ((dictionary5 != null) ? Util.Str(dictionary5, "lyric") : null);
		}
		Dictionary<string, object> dictionary6 = Util.Obj(dictionary.ContainsKey("ytlrc") ? dictionary["ytlrc"] : null);
		Dictionary<string, object> dictionary7 = Util.Obj(dictionary.ContainsKey("tlyric") ? dictionary["tlyric"] : null);
		string text2 = ((dictionary6 != null) ? Util.Str(dictionary6, "lyric") : null);
		if (string.IsNullOrEmpty(text2) && dictionary7 != null)
		{
			text2 = Util.Str(dictionary7, "lyric");
		}
		Dictionary<string, object> dictionary8 = Util.Obj(dictionary.ContainsKey("romalrc") ? dictionary["romalrc"] : null);
		Dictionary<string, object> dictionary9 = Util.Obj(dictionary.ContainsKey("yromalrc") ? dictionary["yromalrc"] : null);
		string roma = (dictionary8 != null) ? Util.Str(dictionary8, "lyric") : null;
		if (string.IsNullOrEmpty(roma) && dictionary9 != null)
		{
			roma = Util.Str(dictionary9, "lyric");
		}
		List<LyricLine> rows = Lyrics.Build(obj2, text, text2, roma);
		LastLyricsSource = LyricsSource(rows.Count > 0, 0, "");
		// Opt-in fallback for the plugin's own playback only. Never runs for SMTC follow.
		// TrackNames is the existing song-detail lookup built on SongDetailPayload.
		if (UiState.OnlineLyricMatch && rows.Count == 0 && current())
		{
			Track metadata = null;
			try
			{
				Dictionary<string, Track> tracks = TrackNames(new[] { song });
				if (tracks != null && tracks.TryGetValue(song, out Track found))
				{
					metadata = found;
				}
			}
			catch
			{
			}
			if (metadata != null)
			{
				rows = OnlineLyricFallback.ResolveGated(metadata.Title, metadata.Artist, metadata.Album,
					(int)Math.Round(metadata.Duration), OnlineLyricFallback.HttpGet, current);
				LastLyricsSource = LyricsSource(false, rows.Count, OnlineLyricFallback.LastProvider);
			}
		}
		return current() ? rows : emptyRows;
	}

	/// <summary>/api/v3/song/detail takes <c>c=[{"id":…}]</c>; bare numbers answer HTTP 400,
	/// which is why every online recent row failed with "没有这首歌".</summary>
	internal static List<object> SongDetailPayload(IEnumerable<string> ids)
	{
		List<object> list = new List<object>();
		foreach (string id in ids)
		{
			object value = long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)
				? (object)number : id;
			list.Add(new Dictionary<string, object> { { "id", value } });
		}
		return list;
	}

	public Dictionary<string, Track> TrackNames(IEnumerable<string> ids)
	{
		Session session = SideSession("ncm_public_lyrics.json");
		Dictionary<string, object> dictionary = ApiCallOn(session, "/api/v3/song/detail", new Dictionary<string, object> { 
		{
			"c",
			Util.Serialize(SongDetailPayload(ids))
		} });
		Dictionary<string, Track> dictionary2 = new Dictionary<string, Track>(StringComparer.Ordinal);
		foreach (object item in Util.List(dictionary.ContainsKey("songs") ? dictionary["songs"] : null))
		{
			Dictionary<string, object> dictionary3 = Util.Obj(item);
			if (dictionary3 != null)
			{
				Track track = SongRow(dictionary3);
				if (!string.IsNullOrEmpty(track.Id))
				{
					dictionary2[track.Id] = track;
				}
			}
		}
		return dictionary2;
	}

	private Dictionary<string, object> ApiCallOn(Session session, string path, Dictionary<string, object> payload, string method = "GET")
	{
		return ApiCallWith(session, path, payload, method);
	}

	public static Track SongRow(Dictionary<string, object> song)
	{
		if (song == null)
		{
			return new Track();
		}
		Dictionary<string, object> dictionary = Util.Obj(song.ContainsKey("al") ? song["al"] : (song.ContainsKey("album") ? song["album"] : null));
		List<object> list = Util.List(song.ContainsKey("ar") ? song["ar"] : (song.ContainsKey("artists") ? song["artists"] : null));
		List<string> list2 = new List<string>();
		foreach (object item in list)
		{
			Dictionary<string, object> dictionary2 = Util.Obj(item);
			if (dictionary2 != null)
			{
				string text = Util.Str(dictionary2, "name");
				if (!string.IsNullOrEmpty(text))
				{
					list2.Add(text);
				}
			}
		}
		double num = Util.Double(song, "dt") / 1000.0;
		if (num <= 0.0)
		{
			num = Util.Double(song, "duration") / 1000.0;
		}
		string text2 = ((dictionary != null) ? Util.Str(dictionary, "picUrl") : null);
		return new Track
		{
			Id = Util.IdOf(song.ContainsKey("id") ? song["id"] : null),
			Title = (Util.Str(song, "name") ?? ""),
			Artist = string.Join(" / ", list2),
			Album = ((dictionary != null) ? (Util.Str(dictionary, "name") ?? "") : ""),
			Duration = num,
			CoverUrl = (text2 ?? "")
		};
	}

	internal static Dictionary<string, object> PasswordPayload(string account, string password)
	{
		return new Dictionary<string, object>
		{
			{ "username", (account ?? "").Trim() },
			{ "password", KugouCrypto.Md5Hex(password ?? "") },
			{ "rememberLogin", "true" }
		};
	}

	public void PasswordLogin(Session candidate, string account, string password)
	{
		if (string.IsNullOrEmpty((account ?? "").Trim()) || string.IsNullOrEmpty(password))
		{
			throw new SmsLoginError("请先输入账号和密码");
		}
		const string failure = "网易云登录失败：请检查账号或密码";
		try
		{
			HttpJson.Send("https://music.163.com/", candidate, null, "GET");
		}
		catch
		{
		}
		Dictionary<string, string> form = Weapi.Params(PasswordPayload(account, password), candidate.Csrf);
		string text;
		try
		{
			text = HttpJson.Send("https://music.163.com" + Weapi.Path("/api/login"), candidate, form, "POST");
		}
		catch (ApiException ex)
		{
			int? code = ex.Code ?? HttpJson.ExtractCode(ex.Body);
			if (code.HasValue && (code.Value == -462 || code.Value == -460 || QrVerification.ContainsKey(code.Value)))
			{
				throw new SmsLoginError("网易云要求安全验证（" + code.Value + "），请在官网登录");
			}
			throw new SmsLoginError(failure + (code.HasValue ? ("（" + code.Value + "）") : ""));
		}
		Dictionary<string, object> result;
		try
		{
			result = Util.Obj(Util.Parse(text));
		}
		catch (ArgumentException)
		{
			throw new SmsLoginError(failure);
		}
		if (result == null)
		{
			throw new SmsLoginError(failure);
		}
		int num = (int)Util.Long(result, "code", 0L);
		if (num == -462 || num == -460 || QrVerification.ContainsKey(num))
		{
			throw new SmsLoginError("网易云要求安全验证（" + num + "），请在官网登录");
		}
		if (num != 200)
		{
			throw new SmsLoginError(failure + (num != 0 ? ("（" + num + "）") : ""));
		}
		if (!candidate.LoggedIn)
		{
			throw new SmsLoginError("网易云未返回登录凭证，请尝试官网登录");
		}
	}

	public void SendSms(Session candidate, string country, string phone)
	{
		SmsRequest(candidate, "/api/sms/captcha/sent", new Dictionary<string, object>
		{
			{ "ctcode", country },
			{ "cellphone", phone },
			{ "secrete", "music_middleuser_pclogin" }
		}, "发送验证码失败，请检查号码或稍后重试");
	}

	public AccountInfo ValidateSms(Session candidate, string country, string phone, string code)
	{
		SmsRequest(candidate, "/api/w/login/cellphone", new Dictionary<string, object>
		{
			{ "type", "1" },
			{ "https", "true" },
			{ "phone", phone },
			{ "countrycode", country },
			{ "captcha", code },
			{ "remember", "true" },
			{ "secureCaptcha", "" }
		}, "短信登录失败，请检查验证码是否正确或过期");
		if (!candidate.LoggedIn)
		{
			throw new SmsLoginError("网易云未返回登录凭证，请尝试官网登录");
		}
		return new AccountInfo();
	}

	private void SmsRequest(Session candidate, string path, Dictionary<string, object> data, string failure)
	{
		string text;
		try
		{
			Dictionary<string, string> form = Weapi.Params(data, candidate.Csrf);
			text = HttpJson.Send("https://music.163.com" + Weapi.Path(path), candidate, form, "POST");
		}
		catch (ApiException ex)
		{
			int? code = ex.Code;
			if (code == -460 || (code.HasValue && QrVerification.ContainsKey(code.Value)))
			{
				throw new SmsLoginError("网易云要求安全验证（" + code.Value + "），请在官网登录");
			}
			throw new SmsLoginError(failure + (code.HasValue ? ("（" + code.Value + "）") : ""));
		}
		Dictionary<string, object> result;
		try
		{
			result = Util.Obj(Util.Parse(text));
		}
		catch (ArgumentException)
		{
			// A maintenance page is not JSON; JavaScriptSerializer would otherwise leak
			// "Invalid JSON primitive" up to the status bar instead of a login error.
			throw new SmsLoginError(failure);
		}
		if (result == null)
		{
			throw new SmsLoginError(failure);
		}
		int num = (int)Util.Long(result, "code", 0L);
		switch (num)
		{
		case 200:
			break;
		default:
			if (!QrVerification.ContainsKey(num))
			{
				throw new SmsLoginError(failure + ((num != 0) ? ("（" + num + "）") : ""));
			}
			goto case -460;
		case -460:
			throw new SmsLoginError("网易云要求安全验证（" + num + "），请在官网登录");
		}
	}

	public void SaveSession()
	{
		Session.Save();
	}
}

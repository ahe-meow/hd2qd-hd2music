using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace Hd2Qd.HD2Music;

public sealed class KugouRequest
{
	public string Url = "";
	public string Method = "GET";
	public string Body;
	public byte[] BodyBytes;
	public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class KugouResponse
{
	public int HttpStatus;
	public string RawText = "";
	public byte[] RawBytes = new byte[0];
	public Dictionary<string, object> Body;
	public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
	public string SsaCode = "";
	public string Edt = "";
	public string Sid = "";
	public bool Ok;
}

public sealed class KugouApiException : ApiException
{
	public KugouResponse Response;

	public KugouApiException(string message, int? code, string body, KugouResponse response)
		: base(message, code, body)
	{
		Response = response;
	}
}

/// <summary>Minimal Kugou gateway client ported from KuGouMusicApi v1.6.3 (MIT)
/// util/request.js + the risk/verify/auth modules. Transport is injectable so Verify runs offline.</summary>
public sealed class KugouClient
{
	const string GatewayHttps = "https://gateway.kugou.com";
	const string GatewayHttp = "http://gateway.kugou.com";
	const string DefaultUserAgent = "Android15-1070-11083-46-0-DiscoveryDRADProtocol-wifi";
	const int MaxBodyBytes = 16 * 1024 * 1024;

	static KugouClient()
	{
		try
		{
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
		}
		catch
		{
		}
	}

	public KugouDevice Device { get; private set; }

	public bool Lite { get; private set; }

	public string DevicePath { get; private set; }

	readonly Func<KugouRequest, KugouResponse> _sender;

	public KugouClient(KugouDevice device = null, bool lite = false, string devicePath = null, Func<KugouRequest, KugouResponse> sender = null)
	{
		Lite = lite;
		DevicePath = devicePath ?? Path.Combine(Util.Root, "kg_device.json");
		Device = device ?? KugouDevice.LoadOrCreate(DevicePath);
		_sender = sender ?? DefaultSender;
	}

	string AppId => Lite ? KugouCrypto.AppIdLite : KugouCrypto.AppIdStandard;

	string ClientVer => Lite ? KugouCrypto.ClientVerLite : KugouCrypto.ClientVerStandard;

	internal KugouRequest BuildRequest(string baseUrl, string path, string method, Dictionary<string, object> query, object data, string encryptType, string xRouter, Dictionary<string, string> extraHeaders, bool encryptKey, bool notSign, bool clearDefaultParams, out Dictionary<string, object> signedParams)
	{
		var parameters = new Dictionary<string, object>(StringComparer.Ordinal);
		string clientTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
		KugouCredentialSlot slot = Device.Slot(Lite);
		if (!clearDefaultParams)
		{
			parameters["dfid"] = string.IsNullOrEmpty(slot.Dfid) ? "-" : slot.Dfid;
			parameters["mid"] = Device.Mid;
			// upstream request.js:96 sends the literal "-" as uuid; Uuid only derives Mid.
			parameters["uuid"] = "-";
			parameters["appid"] = AppId;
			parameters["clientver"] = ClientVer;
			parameters["clienttime"] = clientTime;
			if (!string.IsNullOrEmpty(slot.UserId))
			{
				parameters["userid"] = slot.UserId;
			}
			if (!string.IsNullOrEmpty(slot.Token))
			{
				parameters["token"] = slot.Token;
			}
		}
		if (query != null)
		{
			foreach (KeyValuePair<string, object> item in query)
			{
				parameters[item.Key] = item.Value;
			}
		}
		if (encryptKey)
		{
			object hash = parameters.ContainsKey("hash") ? parameters["hash"] : "";
			object mid = parameters.ContainsKey("mid") ? parameters["mid"] : Device.Mid;
			object userId = parameters.ContainsKey("userid") ? parameters["userid"] : "0";
			object appId = parameters.ContainsKey("appid") ? parameters["appid"] : AppId;
			parameters["key"] = KugouCrypto.SignKey(KugouCrypto.Format(hash), KugouCrypto.Format(mid), userId, appId, Lite);
		}
		bool isGet = string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
		string body = null;
		if (!isGet && data != null)
		{
			body = data is string text ? text : Util.Serialize(data);
		}
		if (!notSign && !parameters.ContainsKey("signature"))
		{
			string type = (encryptType ?? "android").ToLowerInvariant();
			string signature;
			if (type == "web")
			{
				signature = KugouCrypto.SignatureWeb(parameters, body ?? "");
			}
			else if (type == "register")
			{
				signature = KugouCrypto.SignatureRegister(parameters);
			}
			else
			{
				signature = KugouCrypto.SignatureAndroid(parameters, body ?? "", Lite);
			}
			parameters["signature"] = signature;
		}
		var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			{ "dfid", string.IsNullOrEmpty(slot.Dfid) ? "-" : slot.Dfid },
			{ "clienttime", clientTime },
			{ "mid", Device.Mid },
			{ "kg-rc", "1" },
			{ "kg-thash", "5d816a0" },
			{ "kg-rec", "1" },
			{ "kg-rf", "B9EDA08A64250DEFFBCADDEE00F8F25F" },
			{ "User-Agent", DefaultUserAgent }
		};
		if (!string.IsNullOrEmpty(xRouter))
		{
			headers["x-router"] = xRouter;
		}
		if (extraHeaders != null)
		{
			foreach (KeyValuePair<string, string> item in extraHeaders)
			{
				headers[item.Key] = item.Value;
			}
		}
		var queryValues = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (KeyValuePair<string, object> item in parameters)
		{
			queryValues[item.Key] = HttpJson.FormValue(item.Value);
		}
		string url = (string.IsNullOrEmpty(baseUrl) ? GatewayHttps : baseUrl).TrimEnd('/') + path + HttpJson.Query(queryValues);
		signedParams = parameters;
		return new KugouRequest
		{
			Url = url,
			Method = string.IsNullOrEmpty(method) ? "GET" : method.ToUpperInvariant(),
			Body = body,
			Headers = headers
		};
	}

	public KugouResponse Send(KugouRequest request, string pathForError = "")
	{
		KugouResponse response = _sender(request);
		if (response == null)
		{
			throw new ApiException("kugou " + pathForError + " returned no response");
		}
		if (response.Headers == null)
		{
			response.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		}
		if (response.Body == null && !string.IsNullOrEmpty(response.RawText))
		{
			string trimmed = response.RawText.Trim();
			if (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
			{
				try
				{
					response.Body = Util.Obj(Util.Parse(trimmed));
				}
				catch
				{
					response.Body = null;
				}
			}
		}
		string ssaCode = "";
		foreach (KeyValuePair<string, string> item in response.Headers)
		{
			if (string.Equals(item.Key, "ssa-code", StringComparison.OrdinalIgnoreCase))
			{
				ssaCode = item.Value ?? "";
				break;
			}
		}
		if (string.IsNullOrEmpty(ssaCode))
		{
			ssaCode = response.SsaCode ?? "";
		}
		if (!string.IsNullOrEmpty(ssaCode))
		{
			response.SsaCode = ssaCode;
			if (string.IsNullOrEmpty(response.Edt) || string.IsNullOrEmpty(response.Sid))
			{
				KugouCredentialSlot slot = Device.Slot(Lite);
				KugouSimulation simulation = KugouRisk.GenerateSimulate(Device.Mid, slot.UserId, slot.Dfid, Device.Webgl);
				response.Edt = simulation.Edt;
				response.Sid = simulation.Sid;
			}
			if (response.Body != null)
			{
				response.Body["edt"] = response.Edt;
				response.Body["sid"] = response.Sid;
				response.Body["ssaCode"] = response.SsaCode;
			}
		}
		bool ok = response.HttpStatus >= 200 && response.HttpStatus < 300 && response.Body != null;
		if (ok)
		{
			long status = Util.Long(response.Body, "status", 1L);
			long errorCode = Util.Long(response.Body, "error_code", 0L);
			if (status == 0 || errorCode != 0)
			{
				ok = false;
			}
		}
		response.Ok = ok;
		if (!ok)
		{
			int? code = null;
			if (response.Body != null)
			{
				long errorCode = Util.Long(response.Body, "error_code", 0L);
				if (errorCode != 0)
				{
					code = (int)errorCode;
				}
				else if (response.Body.ContainsKey("status"))
				{
					code = (int)Util.Long(response.Body, "status", 0L);
				}
			}
			throw new KugouApiException("kugou " + pathForError + " failed" + (code.HasValue ? " (" + code.Value + ")" : ""), code, response.RawText, response);
		}
		return response;
	}

	static byte[] ReadCapped(Stream stream)
	{
		using (var memory = new MemoryStream())
		{
			byte[] buffer = new byte[16384];
			int read;
			while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
			{
				if (memory.Length + read > MaxBodyBytes)
				{
					throw new ApiException("kugou response body over 16 MB");
				}
				memory.Write(buffer, 0, read);
			}
			return memory.ToArray();
		}
	}

	static KugouResponse ReadResponse(HttpWebResponse response)
	{
		var result = new KugouResponse { HttpStatus = (int)response.StatusCode };
		foreach (string key in response.Headers.AllKeys)
		{
			if (!string.IsNullOrEmpty(key))
			{
				result.Headers[key] = response.Headers[key];
			}
		}
		using (Stream stream = response.GetResponseStream())
		{
			byte[] bytes = ReadCapped(stream);
			result.RawBytes = bytes;
			result.RawText = Encoding.UTF8.GetString(bytes);
		}
		return result;
	}

	/// <summary>Drops the query string (token/userid live there) before a URL reaches an error message.</summary>
	public static string RedactUrl(string url)
	{
		if (string.IsNullOrEmpty(url))
		{
			return "";
		}
		int at = url.IndexOf('?');
		return at < 0 ? url : url.Substring(0, at);
	}

	internal static KugouResponse DefaultSender(KugouRequest request)
	{
		Uri uri = new Uri(request.Url);
		HttpWebRequest http = (HttpWebRequest)WebRequest.Create(uri);
		if (HttpProxyHelper.TryGet(uri, out WebProxy proxy))
		{
			http.Proxy = proxy;
		}
		http.Method = string.IsNullOrEmpty(request.Method) ? "GET" : request.Method;
		http.Timeout = 8000;
		http.ReadWriteTimeout = 8000;
		http.AllowAutoRedirect = true;
		http.Accept = "application/json, text/plain, */*";
		http.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
		string contentType = "application/json;charset=utf-8";
		foreach (KeyValuePair<string, string> item in request.Headers)
		{
			string key = item.Key.ToLowerInvariant();
			if (key == "user-agent")
			{
				http.UserAgent = item.Value;
			}
			else if (key == "accept")
			{
				http.Accept = item.Value;
			}
			else if (key == "content-type")
			{
				contentType = item.Value;
			}
			else
			{
				http.Headers[item.Key] = item.Value;
			}
		}
		byte[] payload = request.BodyBytes ?? (request.Body == null ? null : Encoding.UTF8.GetBytes(request.Body));
		if (payload != null)
		{
			http.ContentType = contentType;
			http.ContentLength = payload.Length;
			using (Stream stream = http.GetRequestStream())
			{
				stream.Write(payload, 0, payload.Length);
			}
		}
		try
		{
			using (HttpWebResponse response = (HttpWebResponse)http.GetResponse())
			{
				return ReadResponse(response);
			}
		}
		catch (WebException ex)
		{
			if (ex.Response is HttpWebResponse response)
			{
				return ReadResponse(response);
			}
			throw new ApiException("network error for " + RedactUrl(request.Url) + ": " + ex.Message);
		}
	}

	// --- risk verification / auth endpoints (kugoumusicapi module/*.js) ---

	static object UserIdNumber(KugouCredentialSlot slot)
	{
		long parsed;
		return long.TryParse(slot.UserId ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? (object)parsed : 0;
	}

	public Dictionary<string, object> RegisterDev(string userId = null, string token = null, string key6 = null)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		string uid = userId ?? slot.UserId ?? "";
		string tok = token ?? slot.Token ?? "";
		string effectiveKey6 = string.IsNullOrEmpty(key6) ? KugouCrypto.RandomString(6).ToLowerInvariant() : key6;
		var dataMap = new Dictionary<string, object>
		{
			{ "availableRamSize", 4983533568L }, { "availableRomSize", 48114719L }, { "availableSDSize", 48114717L },
			{ "basebandVer", "" }, { "batteryLevel", 100 }, { "batteryStatus", 3 },
			{ "brand", "Redmi" }, { "buildSerial", "unknown" }, { "device", "marble" },
			{ "imei", Device.Uuid }, { "imsi", "" }, { "manufacturer", "Xiaomi" }, { "uuid", Device.Uuid },
			{ "accelerometer", false }, { "accelerometerValue", "" },
			{ "gravity", false }, { "gravityValue", "" },
			{ "gyroscope", false }, { "gyroscopeValue", "" },
			{ "light", false }, { "lightValue", "" },
			{ "magnetic", false }, { "magneticValue", "" },
			{ "orientation", false }, { "orientationValue", "" },
			{ "pressure", false }, { "pressureValue", "" },
			{ "step_counter", false }, { "step_counterValue", "" },
			{ "temperature", false }, { "temperatureValue", "" }
		};
		string body = KugouCrypto.PlaylistAesEncryptB64(dataMap, effectiveKey6);
		string p = KugouCrypto.RsaEncrypt2(new Dictionary<string, object> { { "aes", effectiveKey6 }, { "uid", uid }, { "token", tok } }, Lite);
		var query = new Dictionary<string, object> { { "part", 1 }, { "platid", 1 }, { "p", p } };
		KugouRequest request = BuildRequest("https://userservice.kugou.com", "/risk/v3/r_register_dev", "POST", query, body, "android", null, null, false, false, false, out _);
		KugouResponse response = _sender(request);
		if (response == null)
		{
			throw new ApiException("kugou register_dev returned no response");
		}
		Dictionary<string, object> parsed = null;
		string raw = (response.RawText ?? "").Trim();
		if (raw.StartsWith("{", StringComparison.Ordinal))
		{
			try { parsed = Util.Obj(Util.Parse(raw)); } catch { parsed = null; }
		}
		if (parsed == null)
		{
			try { parsed = Util.Obj(Util.Parse(KugouCrypto.PlaylistAesDecryptB64(Convert.ToBase64String(response.RawBytes), effectiveKey6))); }
			catch { parsed = null; }
		}
		if (parsed == null && raw.Length > 0)
		{
			try { parsed = Util.Obj(Util.Parse(KugouCrypto.PlaylistAesDecryptB64(raw, effectiveKey6))); }
			catch { parsed = null; }
		}
		if (parsed == null)
		{
			throw new ApiException("kugou register_dev returned invalid body");
		}
		if (Util.Long(parsed, "status", 0L) == 1L)
		{
			Dictionary<string, object> data = Util.Obj(parsed.ContainsKey("data") ? parsed["data"] : null);
			string dfid = data == null ? "" : Util.Str(data, "dfid", "");
			if (!string.IsNullOrEmpty(dfid))
			{
				slot.Dfid = dfid;
				Device.Save(DevicePath);
			}
		}
		return parsed;
	}

	public Dictionary<string, object> GetVerifyInfo(string eventId)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		var data = new Dictionary<string, object>
		{
			{ "eventid", eventId }, { "userid", UserIdNumber(slot) }, { "platid", 2 },
			{ "rtype", 1 }, { "wasm", 1 }, { "i", "" }, { "sid", "" }, { "edt", "" }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/verifyservice/v3/get_verify_info", "POST", null, data, "android", null, null, false, false, false, out _);
		return Send(request, "/verifyservice/v3/get_verify_info").Body;
	}

	public Dictionary<string, object> VerifyUserInfo(string eventId, int vType, string verifyCode, string sid, string edt)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		var data = new Dictionary<string, object>
		{
			{ "eventid", eventId }, { "userid", UserIdNumber(slot) }, { "platid", 2 },
			{ "v_type", vType }, { "wasm", 1 }, { "i", "" },
			{ "sid", Uri.UnescapeDataString(sid ?? "") }, { "edt", Uri.UnescapeDataString(edt ?? "") }
		};
		if (vType == 23)
		{
			KeyValuePair<string, string> enc = KugouCrypto.CryptoAesEncryptWithKey(new Dictionary<string, object>());
			data["verifycode"] = Uri.UnescapeDataString(verifyCode ?? "");
			data["pk"] = KugouCrypto.CryptoRsaEncrypt(new Dictionary<string, object> { { "key", enc.Value } }, Lite);
			data["params"] = enc.Key;
		}
		else if (vType == 32)
		{
			KeyValuePair<string, string> enc = KugouCrypto.CryptoAesEncryptWithKey(new Dictionary<string, object> { { "code", verifyCode ?? "" } });
			data["code"] = Uri.UnescapeDataString(verifyCode ?? "");
			data["pk"] = KugouCrypto.CryptoRsaEncrypt(new Dictionary<string, object> { { "key", enc.Value } }, Lite);
			data["params"] = enc.Key;
		}
		var query = new Dictionary<string, object> { { "clientver", 11510 } };
		KugouRequest request = BuildRequest("https://verifyservice.kugou.com", "/v4/verify_user_info", "POST", query, data, "android", null, null, false, false, false, out _);
		return Send(request, "/v4/verify_user_info").Body;
	}

	public Dictionary<string, object> SideDt(string eventId, int vType, string verifyCode, string sid = null, string edt = null)
	{
		if (string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(edt))
		{
			KugouCredentialSlot slot = Device.Slot(Lite);
			KugouSimulation simulation = KugouRisk.GenerateSimulate(Device.Mid, slot.UserId, slot.Dfid, Device.Webgl);
			if (string.IsNullOrEmpty(sid)) sid = simulation.Sid;
			if (string.IsNullOrEmpty(edt)) edt = simulation.Edt;
		}
		return VerifyUserInfo(eventId, vType, verifyCode, sid, edt);
	}

	public Dictionary<string, object> CaptchaSent(string mobile)
	{
		var data = new Dictionary<string, object> { { "businessid", 5 }, { "mobile", mobile ?? "" }, { "plat", 3 } };
		KugouRequest request = BuildRequest("http://login.user.kugou.com", "/v7/send_mobile_code", "POST", null, data, "android", null, null, false, false, false, out _);
		return Send(request, "/v7/send_mobile_code").Body;
	}

	public Dictionary<string, object> UserVerify()
	{
		var query = new Dictionary<string, object> { { "module_id", 51 } };
		KugouRequest request = BuildRequest(GatewayHttp, "/v1/user_verify", "GET", query, null, "android", "trackercdngz.kugou.com", null, false, false, false, out _);
		Dictionary<string, object> body = Send(request, "/v1/user_verify").Body;
		if (Util.Long(body, "status", 0L) == 1L)
		{
			Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
			string auth = data == null ? "" : Util.Str(data, "auth", "");
			if (!string.IsNullOrEmpty(auth))
			{
				Device.Slot(Lite).Auth = auth;
				Device.Save(DevicePath);
			}
		}
		return body;
	}

	public Dictionary<string, object> SongAuth(string hash, long albumAudioId, string auth)
	{
		var query = new Dictionary<string, object>
		{
			{ "authorization", auth ?? "" }, { "module_id", 51 }, { "album_audio_id", albumAudioId },
			{ "clientver", 11561 }, { "hash", (hash ?? "").ToLowerInvariant() }
		};
		KugouRequest request = BuildRequest(GatewayHttp, "/v1/authorization", "GET", query, null, "android", "trackercdngz.kugou.com", null, false, false, false, out _);
		return Send(request, "/v1/authorization").Body;
	}

	public Dictionary<string, object> SongUrlAuth(string hash, long albumAudioId, string auth, long openTime, string quality = "128")
	{
		var query = new Dictionary<string, object>
		{
			{ "album_id", 0 }, { "area_code", 1 }, { "module", "" },
			{ "hash", (hash ?? "").ToLowerInvariant() }, { "need_m", 0 }, { "ssa_flag", "is_fromtrack" },
			{ "version", 11430 }, { "open_time", openTime }, { "ptype", 0 }, { "need_ogg", 1 },
			{ "page_id", Lite ? 967177915 : 151369488 }, { "auth", auth ?? "" }, { "mtype", 0 },
			{ "quality", string.IsNullOrEmpty(quality) ? "128" : quality },
			{ "album_audio_id", albumAudioId }, { "behavior", "play" }, { "pid", Lite ? 411 : 2 },
			{ "module_id", 51 }, { "cmd", 26 },
			{ "ppage_id", Lite ? "356753938,823673182,967485191" : "463467626,350369493,788954147" },
			{ "clientver", 11561 }, { "pidversion", 3001 }, { "cdnBackup", 1 }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/tracker/v5/url", "GET", query, null, "android", null, null, true, false, false, out _);
		return Send(request, "/tracker/v5/url").Body;
	}

	public Dictionary<string, object> SongUrlAuthMerge(string hash, long albumAudioId, string auth, string quality = "128")
	{
		Dictionary<string, object> authBody = SongAuth(hash, albumAudioId, auth);
		Dictionary<string, object> data = Util.Obj(authBody.ContainsKey("data") ? authBody["data"] : null);
		string authValue = data == null ? "" : Util.Str(data, "auth", "");
		long openTime = data == null ? 0L : Util.Long(data, "open_time", 0L);
		if (string.IsNullOrEmpty(authValue) && openTime == 0L)
		{
			throw new ApiException("kugou song_auth returned no auth/open_time");
		}
		return SongUrlAuth(hash, albumAudioId, authValue, openTime, quality);
	}

	public Dictionary<string, object> SongUrlNew(string hash, long albumAudioId, bool freePart = false, string vipToken = "", int vipType = 0, string token = "")
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		long clientTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		string effectiveToken = string.IsNullOrEmpty(token) ? slot.Token : token;
		object userId = UserIdNumber(slot);
		string effectiveHash = hash ?? "";
		var data = new Dictionary<string, object>
		{
			{ "area_code", "1" }, { "behavior", "play" },
			{ "qualities", new List<object> { "128", "320", "flac", "high", "multitrack", "viper_atmos", "viper_tape", "viper_clear", "super" } },
			{ "resource", new Dictionary<string, object>
				{
					{ "album_audio_id", albumAudioId }, { "collect_list_id", "3" }, { "collect_time", clientTimeMs },
					{ "hash", effectiveHash }, { "id", 0 }, { "page_id", 1 }, { "type", "audio" }
				}
			},
			{ "token", effectiveToken },
			{ "tracker_param", new Dictionary<string, object>
				{
					{ "all_m", 1 }, { "auth", "" }, { "is_free_part", freePart ? 1 : 0 },
					// upstream song_url_new.js hardcodes the lite salt regardless of platform
					{ "key", KugouCrypto.Md5Hex(effectiveHash + "185672dd44712f60bb1736df5a377e82" + AppId + Device.Mid + KugouCrypto.Format(userId)) },
					{ "module_id", 0 }, { "need_climax", 1 }, { "need_xcdn", 1 }, { "open_time", "" },
					{ "pid", "411" }, { "pidversion", "3001" }, { "priv_vip_type", "6" }, { "viptoken", vipToken ?? "" }
				}
			},
			{ "userid", KugouCrypto.Format(userId) }, { "vip", vipType }
		};
		KugouRequest request = BuildRequest(GatewayHttp, "/v6/priv_url", "POST", null, data, "android", "tracker.kugou.com", null, false, false, false, out _);
		return Send(request, "/v6/priv_url").Body;
	}

	// --- catalog / stream / lyrics (module/search.js, song_url.js, search_lyric.js, lyric.js) ---

	public Dictionary<string, object> SearchSongs(string keyword, int page = 1, int pageSize = 30)
	{
		var query = new Dictionary<string, object>
		{
			{ "keyword", keyword ?? "" },
			{ "page", page < 1 ? 1 : page },
			{ "pagesize", pageSize < 1 ? 30 : pageSize },
			{ "platform", "AndroidFilter" },
			{ "iscorrection", 1 },
			{ "privilegefilter", 0 },
			{ "area_code", 1 },
			{ "dopicfull", 1 }
		};
		if (Lite)
		{
			query["clientver"] = 201;
		}
		KugouRequest request = BuildRequest(GatewayHttps, "/v2/search/song", "GET", query, null, "android", "complexsearch.kugou.com", null, false, false, false, out _);
		return Send(request, "/v2/search/song").Body;
	}

	public Dictionary<string, object> SongUrl(string hash, long albumId = 0, long albumAudioId = 0, string quality = "128", bool freePart = true)
	{
		var query = new Dictionary<string, object>
		{
			{ "album_id", albumId },
			{ "area_code", 1 },
			{ "hash", (hash ?? "").ToLowerInvariant() },
			{ "ssa_flag", "is_fromtrack" },
			{ "version", 11430 },
			{ "page_id", Lite ? 967177915 : 151369488 },
			{ "quality", string.IsNullOrEmpty(quality) ? "128" : quality },
			{ "album_audio_id", albumAudioId },
			{ "behavior", "play" },
			{ "pid", Lite ? 411 : 2 },
			{ "cmd", 26 },
			{ "pidversion", 3001 },
			{ "IsFreePart", freePart ? 1 : 0 },
			{ "ppage_id", Lite ? "356753938,823673182,967485191" : "463467626,350369493,788954147" },
			{ "cdnBackup", 1 },
			{ "module", "" },
			{ "clientver", 11430 }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/v5/url", "GET", query, null, "android", "trackercdn.kugou.com", null, true, false, false, out _);
		return Send(request, "/v5/url").Body;
	}

	public Dictionary<string, object> SearchLyric(string hash, int durationSec, string keyword, long albumAudioId = 0)
	{
		var query = new Dictionary<string, object>
		{
			{ "album_audio_id", albumAudioId },
			{ "appid", AppId },
			{ "clientver", ClientVer },
			{ "duration", durationSec },
			{ "hash", hash ?? "" },
			{ "keyword", keyword ?? "" },
			{ "lrctxt", 1 },
			{ "man", "no" }
		};
		KugouRequest request = BuildRequest("https://lyrics.kugou.com", "/v1/search", "GET", query, null, "android", null, null, false, false, true, out _);
		return Send(request, "/v1/search").Body;
	}

	public Dictionary<string, object> LyricDownload(string id, string accessKey, string fmt = "krc", string client = "android")
	{
		var query = new Dictionary<string, object>
		{
			{ "ver", 1 },
			{ "client", string.IsNullOrEmpty(client) ? "android" : client },
			{ "id", id ?? "" },
			{ "accesskey", accessKey ?? "" },
			{ "fmt", string.IsNullOrEmpty(fmt) ? "krc" : fmt },
			{ "charset", "utf8" }
		};
		KugouRequest request = BuildRequest("https://lyrics.kugou.com", "/download", "GET", query, null, "android", null, null, false, false, false, out _);
		return Send(request, "/download").Body;
	}

	/// <summary>Lyric search by hash, then download the first candidate as KRC and parse it.
	/// Returns an empty list on any miss so the caller can fall back to OnlineLyricFallback.</summary>
	public List<LyricLine> LyricsFor(string hash, int durationSec, string keyword, long albumAudioId = 0)
	{
		try
		{
			Dictionary<string, object> search = SearchLyric(hash, durationSec, keyword, albumAudioId);
			List<object> candidates = Util.List(search.ContainsKey("candidates") ? search["candidates"] : null);
			if (candidates.Count == 0)
			{
				return new List<LyricLine>();
			}
			Dictionary<string, object> first = Util.Obj(candidates[0]);
			string id = first == null ? "" : Util.Str(first, "id", "");
			string accessKey = first == null ? "" : Util.Str(first, "accesskey", "");
			if (string.IsNullOrEmpty(id))
			{
				return new List<LyricLine>();
			}
			Dictionary<string, object> lyric = LyricDownload(id, accessKey, "krc");
			string content = Util.Str(lyric, "content", "");
			if (string.IsNullOrEmpty(content))
			{
				return new List<LyricLine>();
			}
			string text;
			if (Util.Long(lyric, "contenttype", 0L) == 0L)
			{
				text = KugouCrypto.DecodeKrc(content);
			}
			else
			{
				try { text = Encoding.UTF8.GetString(Convert.FromBase64String(content)); }
				catch { text = ""; }
			}
			if (string.IsNullOrEmpty(text))
			{
				return new List<LyricLine>();
			}
			return Lyrics.Krc(text);
		}
		catch
		{
			return new List<LyricLine>();
		}
	}

	/// <summary>Per-quality candidate hashes for a track (module/privilege_lite.js): the
	/// relate_goods records carry the hash to request at each quality.</summary>
	public Dictionary<string, object> PrivilegeLite(string hash, long albumId = 0)
	{
		var resource = new List<object>
		{
			new Dictionary<string, object>
			{
				{ "type", "audio" }, { "page_id", 0 }, { "hash", (hash ?? "").ToLowerInvariant() }, { "album_id", albumId }
			}
		};
		var qualities = new List<object> { "128", "320", "flac", "high", "viper_atmos", "viper_tape", "viper_clear", "super", "multitrack" };
		var data = new Dictionary<string, object>
		{
			{ "appid", AppId },
			{ "area_code", 1 },
			{ "behavior", "play" },
			{ "clientver", ClientVer },
			{ "need_hash_offset", 1 },
			{ "relate", 1 },
			{ "support_verify", 1 },
			{ "resource", resource },
			{ "qualities", qualities }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/v2/get_res_privilege/lite", "POST", null, data, "android", "media.store.kugou.com",
			new Dictionary<string, string> { { "Content-Type", "application/json" } }, false, false, false, out _);
		return Send(request, "/v2/get_res_privilege/lite").Body;
	}

	// --- playlists / recommendations / login (module/top_playlist.js, playlist_*.js, user_playlist.js, everyday_recommend.js, login_qr_*.js) ---

	public Dictionary<string, object> TopPlaylists(int page = 1, int pageSize = 30)
	{
		string clientTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
		KugouCredentialSlot slot = Device.Slot(Lite);
		object userId = UserIdNumber(slot);
		var data = new Dictionary<string, object>
		{
			{ "appid", AppId },
			{ "mid", Device.Mid },
			{ "clientver", ClientVer },
			{ "platform", "android" },
			{ "clienttime", clientTime },
			{ "userid", userId },
			{ "module_id", 1 },
			{ "page", page < 1 ? 1 : page },
			{ "pagesize", pageSize < 1 ? 30 : pageSize },
			{ "key", KugouCrypto.SignParamsKey(clientTime, AppId, ClientVer, Lite) },
			{ "special_recommend", new Dictionary<string, object>
				{
					{ "withtag", 1 }, { "withsong", 1 }, { "sort", 1 }, { "ugc", 1 },
					{ "is_selected", 0 }, { "withrecommend", 1 }, { "area_code", 1 }, { "categoryid", 0 }
				}
			},
			{ "req_multi", 1 },
			{ "retrun_min", 5 },
			{ "return_special_falg", 1 }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/v2/special_recommend", "POST", null, data, "android", "specialrec.service.kugou.com", null, false, false, false, out _);
		return Send(request, "/v2/special_recommend").Body;
	}

	public Dictionary<string, object> PlaylistTracks(string id, int page = 1, int pageSize = 300)
	{
		int size = pageSize < 1 ? 300 : pageSize;
		var query = new Dictionary<string, object>
		{
			{ "area_code", 1 },
			{ "begin_idx", (Math.Max(1, page) - 1) * size },
			{ "plat", 1 },
			{ "type", 1 },
			{ "mode", 1 },
			{ "personal_switch", 1 },
			{ "extend_fields", "abtags,hot_cmt,popularization" },
			{ "pagesize", size },
			{ "global_collection_id", id ?? "" }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/pubsongs/v2/get_other_list_file_nofilt", "GET", query, null, "android", null, null, false, false, false, out _);
		return Send(request, "/pubsongs/v2/get_other_list_file_nofilt").Body;
	}

	public Dictionary<string, object> UserPlaylists(int page = 1, int pageSize = 50)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		object userId = UserIdNumber(slot);
		var data = new Dictionary<string, object>
		{
			{ "userid", userId },
			{ "token", slot.Token ?? "" },
			{ "total_ver", 979 },
			{ "type", 2 },
			{ "page", page < 1 ? 1 : page },
			{ "pagesize", pageSize < 1 ? 50 : pageSize }
		};
		var query = new Dictionary<string, object> { { "plat", 1 }, { "userid", userId }, { "token", slot.Token ?? "" } };
		KugouRequest request = BuildRequest(GatewayHttps, "/v7/get_all_list", "POST", query, data, "android", "cloudlist.service.kugou.com", null, false, false, false, out _);
		return Send(request, "/v7/get_all_list").Body;
	}

	public Dictionary<string, object> EverydayRecommend()
	{
		var query = new Dictionary<string, object> { { "platform", "ios" } };
		KugouRequest request = BuildRequest(GatewayHttps, "/everyday_song_recommend", "POST", query, null, "android", "everydayrec.service.kugou.com", null, false, false, false, out _);
		return Send(request, "/everyday_song_recommend").Body;
	}

	/// <summary>module/audio.js: hash -> audio row (audio_name, timelength, every hash variant).</summary>
	public Dictionary<string, object> AudioInfo(IEnumerable<string> hashes)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		string dateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
		var rows = new List<object>();
		if (hashes != null)
		{
			foreach (string hash in hashes)
			{
				if (!string.IsNullOrEmpty(hash))
				{
					rows.Add(new Dictionary<string, object> { { "hash", hash.ToLowerInvariant() }, { "audio_id", 0 } });
				}
			}
		}
		var data = new Dictionary<string, object>
		{
			{ "appid", AppId },
			{ "clienttime", dateTime },
			{ "clientver", ClientVer },
			{ "data", rows },
			{ "dfid", string.IsNullOrEmpty(slot.Dfid) ? "-" : slot.Dfid },
			{ "key", KugouCrypto.SignParamsKey(dateTime, AppId, ClientVer, Lite) },
			{ "mid", Device.Mid }
		};
		if (!string.IsNullOrEmpty(slot.Token))
		{
			data["token"] = slot.Token;
		}
		if (!string.IsNullOrEmpty(slot.UserId))
		{
			data["userid"] = slot.UserId;
		}
		KugouRequest request = BuildRequest("http://kmr.service.kugou.com", "/v1/audio/audio", "POST", null, data, "android",
			"kmr.service.kugou.com", new Dictionary<string, string> { { "Content-Type", "application/json" } }, false, false, false, out _);
		return Send(request, "/v1/audio/audio").Body;
	}

	/// <summary>module/krm_audio.js: audio_id -> base/album/author detail (name, album, cover).</summary>
	public Dictionary<string, object> AudioDetail(IEnumerable<string> audioIds)
	{
		var rows = new List<object>();
		if (audioIds != null)
		{
			foreach (string id in audioIds)
			{
				long parsed;
				if (!string.IsNullOrEmpty(id) && long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
				{
					rows.Add(new Dictionary<string, object> { { "entity_id", parsed } });
				}
			}
		}
		var data = new Dictionary<string, object>
		{
			{ "data", rows },
			{ "fields", "base,album_info,authors.base" }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/kmr/v2/audio", "POST", null, data, "android",
			"openapi.kugou.com", new Dictionary<string, string> { { "KG-TID", "238" }, { "Content-Type", "application/json" } }, false, false, false, out _);
		return Send(request, "/kmr/v2/audio").Body;
	}

	/// <summary>module/personal_fm.js: /v2/personal_recommend; mode normal is 发现(红心 Radio).</summary>
	public Dictionary<string, object> PersonalFm(string action = "play", string mode = "normal", string hash = "", long songId = 0, long playTimeSec = 0, long curMark = 0)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		string dateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
		var data = new Dictionary<string, object>
		{
			{ "appid", AppId },
			{ "clienttime", dateTime },
			{ "mid", Device.Mid },
			{ "action", string.IsNullOrEmpty(action) ? "play" : action },
			{ "recommend_source_locked", 0 },
			{ "song_pool_id", 0 },
			{ "callerid", 0 },
			{ "m_type", 1 },
			{ "platform", "ios" },
			{ "area_code", 1 },
			{ "remain_songcnt", 0 },
			{ "clientver", ClientVer },
			{ "is_overplay", 0 },
			{ "mode", string.IsNullOrEmpty(mode) ? "normal" : mode },
			{ "fakem", "ca981cfc583a4c37f28d2d49000013c16a0a" },
			{ "key", KugouCrypto.SignParamsKey(dateTime, AppId, ClientVer, Lite) }
		};
		if (!string.IsNullOrEmpty(slot.UserId))
		{
			data["userid"] = slot.UserId;
			data["kguid"] = slot.UserId;
		}
		if (!string.IsNullOrEmpty(slot.Token))
		{
			data["token"] = slot.Token;
		}
		if (!string.IsNullOrEmpty(hash))
		{
			data["hash"] = hash;
		}
		if (songId > 0L)
		{
			data["songid"] = songId;
		}
		if (playTimeSec > 0L)
		{
			data["playtime"] = playTimeSec;
		}
		if (curMark > 0L)
		{
			data["cur_mark"] = curMark;
		}
		KugouRequest request = BuildRequest(GatewayHttps, "/v2/personal_recommend", "POST", null, data, "android",
			"persnfm.service.kugou.com", null, false, false, false, out _);
		return Send(request, "/v2/personal_recommend").Body;
	}

	/// <summary>QR login step 1: the login key; the QR content is
	/// https://h5.kugou.com/apps/loginQRCode/html/index.html?qrcode=&lt;key&gt;.</summary>
	public Dictionary<string, object> QrKey()
	{
		var query = new Dictionary<string, object>
		{
			{ "appid", 1001 },
			{ "type", 1 },
			{ "plat", 4 },
			{ "qrcode_txt", "https://h5.kugou.com/apps/loginQRCode/html/index.html?appid=" + AppId + "&" },
			{ "srcappid", KugouCrypto.SrcAppId }
		};
		KugouRequest request = BuildRequest("https://login-user.kugou.com", "/v2/qrcode", "GET", query, null, "web", null, null, false, false, false, out _);
		return Send(request, "/v2/qrcode").Body;
	}

	/// <summary>QR login poll: data.status 0 expired, 1 waiting, 2 scanned, 4 authorised
	/// (data.token + data.userid are stored into the active platform slot).</summary>
	public Dictionary<string, object> QrCheck(string key)
	{
		var query = new Dictionary<string, object>
		{
			{ "plat", 4 },
			{ "appid", AppId },
			{ "srcappid", KugouCrypto.SrcAppId },
			{ "qrcode", key ?? "" },
			{ "dev", Device.Dev }
		};
		KugouRequest request = BuildRequest("https://login-user.kugou.com", "/v2/get_userinfo_qrcode", "GET", query, null, "web", null, null, false, false, false, out _);
		Dictionary<string, object> body = Send(request, "/v2/get_userinfo_qrcode").Body;
		Dictionary<string, object> data = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		if (data != null && Util.Long(data, "status", -1L) == 4L)
		{
			string token = Util.Str(data, "token", "");
			string userId = Util.Str(data, "userid", "");
			if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(userId))
			{
				KugouCredentialSlot slot = Device.Slot(Lite);
				slot.Token = token;
				slot.UserId = userId;
				string nickname = Util.Clean(Util.Str(data, "nickname", ""));
				if (!string.IsNullOrEmpty(nickname))
				{
					slot.Nickname = nickname;
				}
				Device.Save(DevicePath);
			}
		}
		return body;
	}

	/// <summary>Logged-in profile (module/user_detail.js): nickname and account metadata.</summary>
	public Dictionary<string, object> UserDetail()
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		long clienttime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		string pk = KugouCrypto.CryptoRsaEncrypt(new Dictionary<string, object> { { "token", slot.Token ?? "" }, { "clienttime", clienttime } }, Lite).ToUpperInvariant();
		var data = new Dictionary<string, object>
		{
			{ "visit_time", clienttime },
			{ "usertype", 1 },
			{ "p", pk },
			{ "userid", UserIdNumber(slot) }
		};
		var query = new Dictionary<string, object> { { "plat", 1 } };
		KugouRequest request = BuildRequest(GatewayHttps, "/v3/get_my_info", "POST", query, data, "android", "usercenter.kugou.com", null, false, false, false, out _);
		return Send(request, "/v3/get_my_info").Body;
	}

	// --- SMS / password sign-in (module/login_cellphone.js, module/login.js) ---

	const string LiteT2Key = "fd14b35e3f81af3817a20ae7adae7020";
	const string LiteT2Iv = "17a20ae7adae7020";
	const string LiteT1Key = "5e4ef500e9597fe004bd09a46d8add98";
	const string LiteT1Iv = "04bd09a46d8add98";
	const string TokenKeyStd = "90b8382a1bb4ccdcf063102053fd75b8";
	const string TokenIvStd = "f063102053fd75b8";
	const string TokenKeyLite = "c24f74ca2820225badc01946dba4fdf7";
	const string TokenIvLite = "adc01946dba4fdf7";

	/// <summary>Store the decrypted secu_params token/userid/t1 into the active slot.</summary>
	bool AdoptLoginData(Dictionary<string, object> data, string aesKey, KugouCredentialSlot slot)
	{
		if (data == null)
		{
			return false;
		}
		string secu = Util.Str(data, "secu_params", "");
		if (!string.IsNullOrEmpty(secu))
		{
			string plain = "";
			try { plain = KugouCrypto.CryptoAesDecryptHex(secu, aesKey); } catch { plain = ""; }
			if (plain.TrimStart().StartsWith("{", StringComparison.Ordinal))
			{
				try
				{
					Dictionary<string, object> inner = Util.Obj(Util.Parse(plain));
					if (inner != null)
					{
						foreach (KeyValuePair<string, object> item in inner)
						{
							data[item.Key] = item.Value;
						}
					}
				}
				catch
				{
				}
			}
			else if (!string.IsNullOrEmpty(plain))
			{
				data["token"] = plain;
			}
		}
		string token = Util.Str(data, "token", "");
		string userId = Util.Str(data, "userid", "");
		if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(userId))
		{
			return false;
		}
		slot.Token = token;
		slot.UserId = userId;
		string t1 = Util.Str(data, "t1", "");
		if (!string.IsNullOrEmpty(t1))
		{
			slot.T1 = t1;
		}
		string nickname = Util.Clean(Util.Str(data, "nickname", ""));
		if (!string.IsNullOrEmpty(nickname))
		{
			slot.Nickname = nickname;
		}
		Device.Save(DevicePath);
		return true;
	}

	public Dictionary<string, object> LoginByToken(string userId, string token)
	{
		LastLoginAdopted = false;
		KugouCredentialSlot slot = Device.Slot(Lite);
		long dateNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		string effectiveToken = string.IsNullOrEmpty(token) ? (slot.Token ?? "") : token;
		string effectiveUser = string.IsNullOrEmpty(userId) ? (string.IsNullOrEmpty(slot.UserId) ? "0" : slot.UserId) : userId;
		string p3 = KugouCrypto.CryptoAesEncryptHexWithIv(
			Util.Serialize(new Dictionary<string, object> { { "clienttime", dateNow / 1000L }, { "token", effectiveToken } }),
			Lite ? TokenKeyLite : TokenKeyStd, Lite ? TokenIvLite : TokenIvStd);
		KeyValuePair<string, string> encryptParams = KugouCrypto.CryptoAesEncryptWithKey(new Dictionary<string, object>());
		string pk = KugouCrypto.CryptoRsaEncrypt(new Dictionary<string, object> { { "clienttime_ms", dateNow }, { "key", encryptParams.Value } }, Lite);
		string t2 = KugouCrypto.CryptoAesEncryptHexWithIv(Device.Uuid + "|0f607264fc6318a92b9e13c65db7cd3c|" + Device.Mac + "|" + Device.Dev + "|" + dateNow, LiteT2Key, LiteT2Iv);
		string t1 = KugouCrypto.CryptoAesEncryptHexWithIv((string.IsNullOrEmpty(slot.T1) ? "" : slot.T1) + "|" + dateNow, LiteT1Key, LiteT1Iv);
		var data = new Dictionary<string, object>
		{
			{ "dfid", string.IsNullOrEmpty(slot.Dfid) ? "-" : slot.Dfid },
			{ "p3", p3 },
			{ "plat", 1 },
			{ "t1", Lite ? (object)t1 : 0 },
			{ "t2", Lite ? (object)t2 : 0 },
			{ "t3", "MCwwLDAsMCwwLDAsMCwwLDA=" },
			{ "pk", pk },
			{ "params", encryptParams.Key },
			{ "userid", effectiveUser },
			{ "clienttime_ms", dateNow }
		};
		if (Lite)
		{
			data["dev"] = Device.Dev;
		}
		KugouRequest request = BuildRequest("http://login.user.kugou.com", "/v5/login_by_token", "POST", null, data, "android", null, null, false, false, false, out _);
		Dictionary<string, object> body = Send(request, "/v5/login_by_token").Body;
		Dictionary<string, object> result = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		if (Util.Long(body, "status", 0L) == 1L && result != null)
		{
			LastLoginAdopted = AdoptLoginData(result, encryptParams.Value, slot);
		}
		return body;
	}

	/// <summary>True when the most recent LoginByToken call adopted a token/userid into the slot.</summary>
	public bool LastLoginAdopted;

	public Dictionary<string, object> LoginByPassword(string username, string password, string aesKey = null)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		long dateNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		KeyValuePair<string, string> encrypt = KugouCrypto.CryptoAesEncryptWithKey(
			new Dictionary<string, object> { { "pwd", password ?? "" }, { "code", "" }, { "clienttime_ms", dateNow } }, aesKey);
		var data = new Dictionary<string, object>
		{
			{ "plat", 1 },
			{ "support_multi", 1 },
			{ "clienttime_ms", dateNow },
			{ "t1", "562a6f12a6e803453647d16a08f5f0c2ff7eee692cba2ab74cc4c8ab47fc467561a7c6b586ce7dc46a63613b246737c03a1dc8f8d162d8ce1d2c71893d19f1d4b797685a4c6d3d81341cbde65e488c4829a9b4d42ef2df470eb102979fa5adcdd9b4eecfea8b909ff7599abeb49867640f10c3c70fc444effca9d15db44a9a6c907731e2bb0f22cd9b3536380169995693e5f0e2424e3378097d3813186e3fe96bbe7023808a0981b4e2b6135a76faac" },
			{ "t2", "31c4daf4cf480169ccea1cb7d4a209295865a9d2b788510301694db229b87807469ea0d41b4d4b9173c2151da7294aeebfc9738df154bbdf11a4e117bb5dff6a3af8ce5ce333e681c1f29a44038f27567d58992eb81283e080778ac77db1400fdf49b7cf7e26be2e5af4da7830cc3be4" },
			{ "t3", "MCwwLDAsMCwwLDAsMCwwLDA=" },
			{ "dev", Device.Dev },
			{ "username", username ?? "" },
			{ "params", encrypt.Key },
			{ "pk", KugouCrypto.CryptoRsaEncrypt(new Dictionary<string, object> { { "clienttime_ms", dateNow }, { "key", encrypt.Value } }, Lite).ToUpperInvariant() }
		};
		KugouRequest request = BuildRequest(GatewayHttps, "/v9/login_by_pwd", "POST", null, data, "android", "login.user.kugou.com", null, false, false, false, out _);
		Dictionary<string, object> body = Send(request, "/v9/login_by_pwd").Body;
		Dictionary<string, object> result = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		if (Util.Long(body, "status", 0L) == 1L && result != null)
		{
			AdoptLoginData(result, encrypt.Value, slot);
		}
		return body;
	}

	public Dictionary<string, object> LoginByVerifyCode(string mobile, string code, string userId = null, string aesKey = null)
	{
		KugouCredentialSlot slot = Device.Slot(Lite);
		long dateNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		KeyValuePair<string, string> encrypt = KugouCrypto.CryptoAesEncryptWithKey(
			new Dictionary<string, object> { { "mobile", mobile ?? "" }, { "code", code ?? "" } }, aesKey);
		string masked = mobile ?? "";
		if (masked.Length >= 11)
		{
			masked = masked.Substring(0, 2) + "*****" + masked.Substring(10, 1);
		}
		string dfid = string.IsNullOrEmpty(slot.Dfid) ? KugouCrypto.RandomString(24) : slot.Dfid;
		var data = new Dictionary<string, object>
		{
			{ "plat", 1 },
			{ "support_multi", 1 },
			{ "clienttime_ms", dateNow },
			{ "mobile", masked },
			{ "key", KugouCrypto.SignParamsKey(dateNow, AppId, ClientVer, Lite) },
			{ "pk", KugouCrypto.CryptoRsaEncrypt(new Dictionary<string, object> { { "clienttime_ms", dateNow }, { "key", encrypt.Value } }, Lite).ToUpperInvariant() },
			{ "params", encrypt.Key }
		};
		if (!string.IsNullOrEmpty(userId))
		{
			data["userid"] = userId;
		}
		if (Lite)
		{
			data["t2"] = KugouCrypto.CryptoAesEncryptHexWithIv(
				Device.Uuid + "|0f607264fc6318a92b9e13c65db7cd3c|" + Device.Mac + "|" + Device.Dev + "|" + dateNow, LiteT2Key, LiteT2Iv);
			data["t1"] = KugouCrypto.CryptoAesEncryptHexWithIv("|" + dateNow, LiteT1Key, LiteT1Iv);
			data["dfid"] = dfid;
			data["dev"] = Device.Dev;
			data["gitversion"] = "5f0b7c4";
		}
		else
		{
			data["t1"] = 0;
			data["t2"] = 0;
			data["t3"] = "MCwwLDAsMCwwLDAsMCwwLDA=";
		}
		KugouRequest request = BuildRequest("https://loginserviceretry.kugou.com", "/v7/login_by_verifycode", "POST", null, data, "android", null,
			new Dictionary<string, string> { { "support-calm", "1" }, { "User-Agent", "Android16-1070-11440-130-0-LOGIN-wifi" } }, false, false, false, out _);
		Dictionary<string, object> body = Send(request, "/v7/login_by_verifycode").Body;
		Dictionary<string, object> result = Util.Obj(body.ContainsKey("data") ? body["data"] : null);
		if (Util.Long(body, "status", 0L) == 1L && result != null)
		{
			AdoptLoginData(result, encrypt.Value, slot);
		}
		return body;
	}
}

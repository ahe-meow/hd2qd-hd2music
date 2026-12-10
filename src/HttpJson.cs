using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>Environment-variable proxy selection for the plugin's own HTTP calls. .NET Framework
/// only reads the system proxy, while the upstream helper also honours HTTP_PROXY/NO_PROXY.</summary>
internal static class HttpProxyHelper
{
	static string Env(params string[] names)
	{
		foreach (string name in names)
		{
			string value = Environment.GetEnvironmentVariable(name);
			if (!string.IsNullOrWhiteSpace(value))
			{
				return value;
			}
		}
		return null;
	}

	/// <summary>False leaves the request's proxy untouched. True with a null proxy means an
	/// explicit NO_PROXY bypass; true with a WebProxy supplies the env-configured endpoint.</summary>
	public static bool TryGet(Uri uri, out WebProxy proxy)
	{
		proxy = null;
		if (uri == null)
		{
			return false;
		}
		bool secure = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
		string text = secure
			? Env("HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy", "HTTP_PROXY", "http_proxy")
			: Env("HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy");
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		if (Bypass(uri, Env("NO_PROXY", "no_proxy")))
		{
			return true;
		}
		if (!Uri.TryCreate(text, UriKind.Absolute, out Uri endpoint))
		{
			return false;
		}
		var result = new WebProxy(endpoint.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped), true);
		string[] login = endpoint.UserInfo.Split(':');
		if (login.Length == 2)
		{
			result.Credentials = new NetworkCredential(Uri.UnescapeDataString(login[0]), Uri.UnescapeDataString(login[1]));
		}
		else
		{
			result.UseDefaultCredentials = true;
		}
		proxy = result;
		return true;
	}

	internal static bool Bypass(Uri uri, string rules)
	{
		if (string.IsNullOrWhiteSpace(rules))
		{
			return false;
		}
		string host = uri.Host.ToLowerInvariant();
		foreach (string raw in rules.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
		{
			string rule = raw.Trim().ToLowerInvariant();
			if (rule == "*")
			{
				return true;
			}
			int port = -1;
			int colon = rule.LastIndexOf(':');
			if (colon > 0 && int.TryParse(rule.Substring(colon + 1), out int parsed))
			{
				port = parsed;
				rule = rule.Substring(0, colon);
			}
			if (rule.StartsWith(".", StringComparison.Ordinal))
			{
				rule = rule.Substring(1);
			}
			if (port >= 0 && port != uri.Port)
			{
				continue;
			}
			if (host == rule || host.EndsWith("." + rule, StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}
}

internal static class HttpJson
{
	public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";

	static HttpJson()
	{
		try
		{
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
		}
		catch
		{
		}
	}

	public static string Send(string url, Session session, Dictionary<string, string> form = null, string method = null, int timeoutSeconds = 8)
	{
		Uri uri = new Uri(url);
		HttpWebRequest httpWebRequest = (HttpWebRequest)WebRequest.Create(uri);
		if (HttpProxyHelper.TryGet(uri, out WebProxy proxy))
		{
			httpWebRequest.Proxy = proxy;
		}
		httpWebRequest.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
		httpWebRequest.Referer = "https://music.163.com/";
		httpWebRequest.Accept = "application/json, text/plain, */*";
		httpWebRequest.Timeout = timeoutSeconds * 1000;
		httpWebRequest.ReadWriteTimeout = timeoutSeconds * 1000;
		httpWebRequest.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
		httpWebRequest.AllowAutoRedirect = true;
		httpWebRequest.Method = ((form != null) ? (method ?? "POST") : (method ?? "GET"));
		CookieContainer container = (httpWebRequest.CookieContainer = ((session != null) ? session.Container(uri) : new CookieContainer()));
		if (form != null)
		{
			string s = EncodeForm(form);
			byte[] bytes = Encoding.UTF8.GetBytes(s);
			httpWebRequest.ContentType = "application/x-www-form-urlencoded";
			httpWebRequest.ContentLength = bytes.Length;
			using Stream stream = httpWebRequest.GetRequestStream();
			stream.Write(bytes, 0, bytes.Length);
		}
		try
		{
			using HttpWebResponse httpWebResponse = (HttpWebResponse)httpWebRequest.GetResponse();
			if (session != null)
			{
				session.Merge(container);
				try
				{
					session.Absorb(httpWebResponse.Headers.GetValues("Set-Cookie"));
				}
				catch
				{
				}
			}
			using Stream stream2 = httpWebResponse.GetResponseStream();
			return ReadBody(stream2);
		}
		catch (WebException ex)
		{
			string text = null;
			int? num = null;
			if (ex.Response is HttpWebResponse httpWebResponse2)
			{
				try
				{
					using Stream stream3 = httpWebResponse2.GetResponseStream();
					text = ReadBody(stream3);
				}
				catch
				{
				}
				num = ExtractCode(text);
				throw new ApiException("HTTP " + (int)httpWebResponse2.StatusCode + " " + httpWebResponse2.StatusDescription + " -- " + Trim(text), num, text);
			}
			throw new ApiException("network error for " + url + ": " + ex.Message);
		}
	}

	/// <summary>Upper bound on one response body. The 8 s window alone lets a broken endpoint or
	/// an env-configured proxy stream hundreds of megabytes into the command worker; past this the
	/// request fails like any other instead of buffering the rest.</summary>
	const int MaxBodyBytes = 16 * 1024 * 1024;

	/// <summary>Read the body with that cap instead of ReadToEnd(). The text is decoded exactly as
	/// StreamReader did (UTF-8, BOM stripped) and an over-cap body throws <see cref="ApiException"/>,
	/// the type every caller already maps. The caller keeps ownership of the stream.</summary>
	internal static string ReadBody(Stream stream)
	{
		using (var buffer = new MemoryStream())
		{
			byte[] chunk = new byte[16384];
			while (true)
			{
				int read = stream.Read(chunk, 0, chunk.Length);
				if (read <= 0)
				{
					break;
				}
				if (buffer.Length + read > MaxBodyBytes)
				{
					throw new ApiException("response body exceeds " + (MaxBodyBytes / (1024 * 1024)) + " MB");
				}
				buffer.Write(chunk, 0, read);
			}
			buffer.Position = 0L;
			using (var reader = new StreamReader(buffer, Encoding.UTF8))
			{
				return reader.ReadToEnd();
			}
		}
	}

	public static int? ExtractCode(string body)
	{
		if (string.IsNullOrEmpty(body))
		{
			return null;
		}
		try
		{
			Dictionary<string, object> dictionary = Util.Obj(Util.Parse(body));
			if (dictionary != null && dictionary.ContainsKey("code"))
			{
				long num = Util.Long(dictionary, "code", long.MinValue);
				if (num != long.MinValue)
				{
					return (int)num;
				}
			}
		}
		catch
		{
		}
		int num2 = body.IndexOf("\"code\"", StringComparison.Ordinal);
		if (num2 >= 0)
		{
			int num3 = body.IndexOf(':', num2);
			if (num3 > 0)
			{
				int i;
				for (i = num3 + 1; i < body.Length && char.IsWhiteSpace(body[i]); i++)
				{
				}
				int j = i;
				if (j < body.Length && (body[j] == '-' || char.IsDigit(body[j])))
				{
					j++;
				}
				for (; j < body.Length && char.IsDigit(body[j]); j++)
				{
				}
				if (int.TryParse(body.Substring(i, j - i), out var result))
				{
					return result;
				}
			}
		}
		return null;
	}

	public static string EncodeForm(Dictionary<string, string> form)
	{
		StringBuilder stringBuilder = new StringBuilder();
		foreach (KeyValuePair<string, string> item in form)
		{
			if (stringBuilder.Length > 0)
			{
				stringBuilder.Append('&');
			}
			stringBuilder.Append(Uri.EscapeDataString(item.Key)).Append('=').Append(Uri.EscapeDataString(item.Value ?? ""));
		}
		return stringBuilder.ToString().Replace("%20", "+");
	}

	public static string Query(Dictionary<string, string> values)
	{
		if (values == null || values.Count == 0)
		{
			return "";
		}
		return "?" + EncodeForm(values);
	}

	public static string Trim(string text)
	{
		if (text == null)
		{
			return "";
		}
		text = text.Replace('\r', ' ').Replace('\n', ' ');
		if (text.Length <= 240)
		{
			return text;
		}
		return text.Substring(0, 240);
	}

	public static string FormValue(object value)
	{
		if (value == null)
		{
			return "";
		}
		if (value is string)
		{
			return (string)value;
		}
		if (value is bool)
		{
			if (!(bool)value)
			{
				return "false";
			}
			return "true";
		}
		if (value is double num)
		{
			return num.ToString(CultureInfo.InvariantCulture);
		}
		if (value is float num2)
		{
			return num2.ToString(CultureInfo.InvariantCulture);
		}
		if (value is int || value is long || value is short || value is byte)
		{
			return Convert.ToString(value, CultureInfo.InvariantCulture);
		}
		return Util.Serialize(value);
	}
}

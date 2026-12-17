using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>Opt-in lyric fallback for songs whose own source has no lyrics: the plugin's own
/// NetEase playback and SMTC follow (when the external player publishes no lyric text). QQ
/// 音乐 is tried first; a miss falls back to LRCLIB. Every request goes through an injected
/// <c>Func&lt;string,string&gt;</c> so Verify can drive the whole chain with fixtures and no
/// network, while production supplies <see cref="HttpGet"/>.</summary>
internal static class OnlineLyricFallback
{
    // Pinned from the 1.5.3 helper binary; keep these literals intact.
    internal const string QqSearchUrl = "https://u.y.qq.com/cgi-bin/musicu.fcg";
    internal const string QqReferer = "https://y.qq.com/portal/player.html";
    internal const string QqLyricUrl = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg";
    internal const string LrclibUrl = "https://lrclib.net/api/get";
    internal const string SearchModule = "music.search.SearchCgiService";
    internal const string SearchMethod = "DoSearchForQQMusicDesktop";

    // Both QQ requests carry g_tk=5381&format=json; the lyric request also sends nobase64=1
    // so lyric/translyric come back as plain LRC text instead of base64.

    /// <summary>Search -&gt; songmid from <c>req.data.body.songlist</c> -&gt; lyric/translyric, then
    /// LRCLIB <c>syncedLyrics</c>. A hit is <c>Lyrics.Build("", lyric, translation)</c>; two misses
    /// (or a throwing transport) return an empty list so the player simply shows no lyric.</summary>
    internal static List<LyricLine> Resolve(string title, string artist, string album, int durationSec, Func<string, string> send)
    {
        return ResolveGated(title, artist, album, durationSec, send, null);
    }

    /// <summary>Same chain as <see cref="Resolve"/>, but re-checks <paramref name="stillCurrent"/>
    /// before every network step. The opt-in can issue up to three sequential HTTP calls here;
    /// on the command worker a newer play request or Stop must be able to cut the chain short
    /// instead of waiting for every response. A superseded chain returns an empty list.</summary>
    /// <summary>Provider of the rows the last ResolveGated call returned on this thread:
    /// "qq", "lrclib" or "" (miss). 1.5.7 publishes it as lyric_source; a thread-static keeps
    /// the public ResolveGated signature (and its Verify fixtures) unchanged.</summary>
    [ThreadStatic]
    internal static string LastProvider;

    internal static List<LyricLine> ResolveGated(string title, string artist, string album, int durationSec,
        Func<string, string> send, Func<bool> stillCurrent)
    {
        LastProvider = "";
        var empty = new List<LyricLine>();
        if (send == null)
        {
            return empty;
        }
        Func<bool> current = () => stillCurrent == null || stillCurrent();
        List<string> titles = TitleCandidates(title);
        if (titles.Count == 0 || !current())
        {
            return empty;
        }

        // QQ 音乐 search: the desktop client envelope (ct=19, cv=1859, uin=0) and the req_1
        // node are required or the service answers an empty songlist; the song list arrives as
        // {"songlist":{"list":[...]}} (or {"song":{"list":[...]}}), not a bare array.
        foreach (string candidate in titles)
        {
            string query = Join(candidate, artist, album);
            if (string.IsNullOrEmpty(query))
            {
                continue;
            }
            if (!current())
            {
                return empty;
            }
            string songmid = "";
            try
            {
                var entry = new Dictionary<string, object>
                {
                    { "module", SearchModule },
                    { "method", SearchMethod },
                    { "param", new Dictionary<string, object>
                        {
                            { "query", query }, { "page_num", 1 }, { "num_per_page", 10 }, { "search_type", 0 }
                        }
                    }
                };
                var payload = new Dictionary<string, object>
                {
                    { "comm", new Dictionary<string, object> { { "ct", 19 }, { "cv", 1859 }, { "uin", "0" } } },
                    { "req_1", entry }
                };
                string searchUrl = QqSearchUrl + HttpJson.Query(new Dictionary<string, string>
                {
                    { "g_tk", "5381" }, { "format", "json" }, { "data", Util.Serialize(payload) }
                });
                if (!current())
                {
                    return empty;
                }
                Dictionary<string, object> root = Util.Obj(Util.Parse(send(searchUrl)));
                Dictionary<string, object> node = ResponseNode(root);
                Dictionary<string, object> body = node == null ? null : Walk(Walk(node, "data"), "body");
                songmid = ExtractSongMid(body);
            }
            catch
            {
                // A malformed or unreachable search is a miss, not a reason to fail playback.
            }

            if (!string.IsNullOrEmpty(songmid) && current())
            {
                try
                {
                    string lyricUrl = QqLyricUrl + HttpJson.Query(new Dictionary<string, string>
                    {
                        { "songmid", songmid }, { "g_tk", "5381" }, { "format", "json" }, { "nobase64", "1" }
                    });
                    if (!current())
                    {
                        return empty;
                    }
                    Dictionary<string, object> lyricRoot = Util.Obj(Util.Parse(send(lyricUrl)));
                    string lyric = Plain(Util.Str(lyricRoot, "lyric"));
                    string translation = Plain(Util.Str(lyricRoot, "translyric"));
                    if (!string.IsNullOrEmpty(lyric) && current())
                    {
                        List<LyricLine> rows = Lyrics.Build("", lyric, translation);
                        if (rows.Count > 0)
                        {
                            LastProvider = "qq";
                            return rows;
                        }
                    }
                }
                catch
                {
                    // Fall through to the next candidate / LRCLIB with the same metadata.
                }
            }
        }

        // LRCLIB exact lookup: decorated SMTC titles ("… (单曲)") 404 on the raw title, so the
        // bracket-stripped candidate is tried after the raw one.
        foreach (string candidate in titles)
        {
            if (!current())
            {
                return empty;
            }
            try
            {
                string lrclibUrl = LrclibUrl + HttpJson.Query(new Dictionary<string, string>
                {
                    { "track_name", candidate },
                    { "artist_name", artist ?? "" },
                    { "duration", durationSec.ToString(CultureInfo.InvariantCulture) }
                });
                if (!current())
                {
                    return empty;
                }
                Dictionary<string, object> lrclibRoot = Util.Obj(Util.Parse(send(lrclibUrl)));
                string synced = Util.Str(lrclibRoot, "syncedLyrics");
                if (!string.IsNullOrEmpty(synced) && current())
                {
                    List<LyricLine> rows = Lyrics.Build("", synced, "");
                    if (rows.Count > 0)
                    {
                        LastProvider = "lrclib";
                        return rows;
                    }
                }
            }
            catch
            {
            }
        }
        return empty;
    }

    /// <summary>Title variants for the online lookup: the raw SMTC title first, then the same
    /// title with trailing bracket qualifiers ("(单曲)", "(Live)", "【…】", …) stripped. NetEase
    /// desktop publishes such suffixes in SMTC and neither QQ search nor LRCLIB accepts them.</summary>
    internal static List<string> TitleCandidates(string title)
    {
        var list = new List<string>();
        string raw = (title ?? "").Trim();
        if (raw.Length == 0)
        {
            return list;
        }
        list.Add(raw);
        string cleaned = StripBracketSuffixes(raw);
        if (cleaned.Length > 0 && !string.Equals(cleaned, raw, StringComparison.Ordinal))
        {
            list.Add(cleaned);
        }
        return list;
    }

    static string StripBracketSuffixes(string title)
    {
        string text = title;
        while (true)
        {
            string trimmed = text.TrimEnd();
            if (trimmed.Length < 3)
            {
                break;
            }
            char close = trimmed[trimmed.Length - 1];
            char open = close == ')' ? '(' : close == '）' ? '（' : close == ']' ? '[' : close == '】' ? '【' : '\0';
            if (open == '\0')
            {
                break;
            }
            int depth = 0;
            int start = -1;
            for (int i = trimmed.Length - 1; i >= 0; i--)
            {
                char c = trimmed[i];
                if (c == close)
                {
                    depth++;
                }
                else if (c == open)
                {
                    depth--;
                    if (depth == 0)
                    {
                        start = i;
                        break;
                    }
                }
            }
            if (start <= 0)
            {
                break;
            }
            string inner = trimmed.Substring(start + 1, trimmed.Length - start - 2).Trim();
            if (inner.Length == 0 || inner.Length > 60 || inner.IndexOf('\n') >= 0)
            {
                break;
            }
            text = trimmed.Substring(0, start).TrimEnd();
        }
        return text;
    }

    static Dictionary<string, object> ResponseNode(Dictionary<string, object> root)
    {
        if (root == null)
        {
            return null;
        }
        Dictionary<string, object> node = Walk(root, "req_1");
        if (node == null)
        {
            node = Walk(root, SearchModule);
        }
        if (node == null)
        {
            node = Walk(root, "req");
        }
        return node;
    }

    static string ExtractSongMid(Dictionary<string, object> body)
    {
        if (body == null)
        {
            return "";
        }
        object value;
        foreach (string key in new[] { "songlist", "song" })
        {
            if (!body.TryGetValue(key, out value))
            {
                continue;
            }
            Dictionary<string, object> holder = Util.Obj(value);
            IEnumerable<object> items = holder != null
                ? Util.List(holder.TryGetValue("list", out object inner) ? inner : null)
                : Util.List(value);
            foreach (object item in items)
            {
                Dictionary<string, object> row = Util.Obj(item);
                string songmid = Util.Str(row, "songmid");
                if (string.IsNullOrEmpty(songmid))
                {
                    songmid = Util.Str(row, "mid");
                }
                if (!string.IsNullOrEmpty(songmid))
                {
                    return songmid;
                }
            }
        }
        return "";
    }

    static Dictionary<string, object> Walk(Dictionary<string, object> obj, string key)
    {
        return obj != null && obj.TryGetValue(key, out object value) ? Util.Obj(value) : null;
    }

    /// <summary>QQ returns base64 unless nobase64=1 is honoured; decode only when the payload is
    /// not already an LRC sheet, leaving plain text untouched.</summary>
    static string Plain(string value)
    {
        if (string.IsNullOrEmpty(value) || value.IndexOf('[') >= 0)
        {
            return value;
        }
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }
        catch
        {
            return value;
        }
    }

    static string Join(params string[] parts)
    {
        var text = new StringBuilder();
        foreach (string part in parts)
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                if (text.Length > 0)
                {
                    text.Append(' ');
                }
                text.Append(part.Trim());
            }
        }
        return text.ToString();
    }

    /// <summary>Production send. QQ needs the player referer, which HttpJson.Send hard-codes to
    /// music.163.com, so only those two endpoints use a direct request; LRCLIB reuses the
    /// plugin's normal JSON transport. Both share the env proxy and body cap.</summary>
    internal static string HttpGet(string url)
    {
        if (string.IsNullOrEmpty(url)
            || (!url.StartsWith(QqSearchUrl, StringComparison.Ordinal) && !url.StartsWith(QqLyricUrl, StringComparison.Ordinal)))
        {
            return HttpJson.Send(url, null);
        }
        Uri uri = new Uri(url);
        var request = (HttpWebRequest)WebRequest.Create(uri);
        if (HttpProxyHelper.TryGet(uri, out WebProxy proxy))
        {
            request.Proxy = proxy;
        }
        request.UserAgent = HttpJson.UserAgent;
        request.Referer = QqReferer;
        request.Accept = "application/json, text/plain, */*";
        request.Timeout = 8000;
        request.ReadWriteTimeout = 8000;
        request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        using (var response = (HttpWebResponse)request.GetResponse())
        {
            return HttpJson.ReadBody(response.GetResponseStream());
        }
    }
}

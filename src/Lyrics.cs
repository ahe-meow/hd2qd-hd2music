using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Hd2Qd.HD2Music;

internal static class Lyrics
{
	private static readonly Regex Mark = new Regex("\\[(\\d{1,3}):(\\d{2})(?:[.:](\\d{1,3}))?\\]", RegexOptions.Compiled);

	private static readonly Regex Offset = new Regex("^\\[offset:([+-]?\\d+)\\]", RegexOptions.Multiline | RegexOptions.Compiled);

	private static readonly Regex Header = new Regex("^\\[(\\d+),(\\d+)\\]", RegexOptions.Compiled);

	private static readonly Regex Word = new Regex("\\((\\d+),\\d+,\\d+\\)(.*?)(?=\\(\\d+,\\d+,\\d+\\)|$)", RegexOptions.Compiled);

	public static List<KeyValuePair<double, string>> Timed(string text)
	{
		SortedDictionary<double, string> sortedDictionary = new SortedDictionary<double, string>();
		if (string.IsNullOrEmpty(text))
		{
			return new List<KeyValuePair<double, string>>();
		}
		double result = 0.0;
		Match match = Offset.Match(text);
		if (match.Success)
		{
			double.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
		}
		result /= 1000.0;
		string[] array = text.Replace("\r\n", "\n").Split('\n');
		foreach (string text2 in array)
		{
			MatchCollection matchCollection = Mark.Matches(text2);
			if (matchCollection.Count == 0)
			{
				continue;
			}
			string value = Util.Clean(text2.Substring(matchCollection[matchCollection.Count - 1].Index + matchCollection[matchCollection.Count - 1].Length)).Trim();
			foreach (Match item in matchCollection)
			{
				int num = int.Parse(item.Groups[1].Value, CultureInfo.InvariantCulture);
				int num2 = int.Parse(item.Groups[2].Value, CultureInfo.InvariantCulture);
				string value2 = item.Groups[3].Value;
				double num3 = ((!string.IsNullOrEmpty(value2)) ? int.Parse(value2.PadRight(3, '0').Substring(0, 3), CultureInfo.InvariantCulture) : 0);
				double key = Math.Max(0.0, (double)(num * 60 + num2) + num3 / 1000.0 + result);
				sortedDictionary[key] = value;
			}
		}
		return new List<KeyValuePair<double, string>>(sortedDictionary);
	}

	public static List<LyricLine> WordLyrics(string text)
	{
		List<LyricLine> list = new List<LyricLine>();
		if (string.IsNullOrEmpty(text))
		{
			return list;
		}
		string[] array = text.Replace("\r\n", "\n").Split('\n');
		double wordOffset = 0.0;
		Match offsetMatch = Offset.Match(text);
		if (offsetMatch.Success && long.TryParse(offsetMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long offsetMs))
		{
			wordOffset = offsetMs / 1000.0;
		}
		foreach (string text2 in array)
		{
			Match match = Header.Match(text2);
			if (!match.Success)
			{
				continue;
			}
			// An over-large yrc header is one bad line, not a reason to drop the whole song.
			if (!long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long headerMs))
			{
				continue;
			}
			List<LyricWord> list2 = new List<LyricWord>();
			foreach (Match item in Word.Matches(text2.Substring(match.Index + match.Length)))
			{
				if (double.TryParse(item.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					list2.Add(new LyricWord
					{
						At = Math.Max(0.0, result / 1000.0 + wordOffset),
						Text = Util.Clean(item.Groups[2].Value)
					});
				}
			}
			if (list2.Count <= 0)
			{
				continue;
			}
			StringBuilder stringBuilder = new StringBuilder();
			foreach (LyricWord item2 in list2)
			{
				stringBuilder.Append(item2.Text);
			}
			list.Add(new LyricLine
			{
				At = Math.Max(0.0, (double)headerMs / 1000.0 + wordOffset),
				Text = Util.Clean(stringBuilder.ToString()),
				Words = list2
			});
		}
		list.Sort((LyricLine a, LyricLine b) => a.At.CompareTo(b.At));
		return list;
	}

	public static List<LyricLine> Build(string wordText, string text, string translationText, string romanizationText = null)
	{
		List<LyricLine> list = WordLyrics(wordText);
		List<KeyValuePair<double, string>> rows = Timed(translationText);
		List<KeyValuePair<double, string>> romaRows = Timed(romanizationText);
		List<LyricLine> list2 = new List<LyricLine>();
		if (list.Count > 0)
		{
			foreach (LyricLine item in list)
			{
				item.Translation = Nearest(rows, item.At);
				item.Romanization = Nearest(romaRows, item.At);
				list2.Add(item);
			}
			return list2;
		}
		foreach (KeyValuePair<double, string> item2 in Timed(text))
		{
			list2.Add(new LyricLine
			{
				At = item2.Key,
				Text = item2.Value,
				Translation = Nearest(rows, item2.Key),
				Romanization = Nearest(romaRows, item2.Key)
			});
		}
		return list2;
	}

	private static string Nearest(List<KeyValuePair<double, string>> rows, double at)
	{
		if (rows == null || rows.Count == 0)
		{
			return "";
		}
		double num = double.MaxValue;
		string result = "";
		foreach (KeyValuePair<double, string> row in rows)
		{
			double num2 = Math.Abs(row.Key - at);
			if (num2 < num)
			{
				num = num2;
				result = row.Value;
			}
		}
		if (!(num <= 0.32))
		{
			return "";
		}
		return result;
	}

	private static readonly Regex KrcLine = new Regex("^\\[(\\d+),(\\d+)\\](.*)$", RegexOptions.Compiled);

	private static readonly Regex KrcWord = new Regex("<(\\d+),(\\d+),\\d+>([^<]*)", RegexOptions.Compiled);

	private static readonly Regex KrcTags = new Regex("<[^>]*>", RegexOptions.Compiled);

	/// <summary>KRC lyrics (Kugou): line [start,dur]&lt;wordOffset,wordDur,0&gt;text..., plus a
	/// [language:base64] header whose JSON content type 1 is the line-by-line translation.</summary>
	public static List<LyricLine> Krc(string text)
	{
		var lines = new List<LyricLine>();
		if (string.IsNullOrEmpty(text))
		{
			return lines;
		}
		string[] rows = text.Replace("\r\n", "\n").Split('\n');
		List<string> translation = null;
		List<string> romanization = null;
		foreach (string row in rows)
		{
			if (row.StartsWith("[language:", StringComparison.Ordinal))
			{
				int end = row.IndexOf(']');
				if (end > 10)
				{
					string language = row.Substring(10, end - 10);
					translation = KrcLanguage(language, 1L, false);
					romanization = KrcLanguage(language, 0L, true);
				}
				break;
			}
		}
		foreach (string row in rows)
		{
			Match match = KrcLine.Match(row);
			if (!match.Success)
			{
				continue;
			}
			long startMs;
			if (!long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out startMs))
			{
				continue;
			}
			string content = match.Groups[3].Value;
			var words = new List<LyricWord>();
			var builder = new StringBuilder();
			foreach (Match word in KrcWord.Matches(content))
			{
				long offsetMs;
				if (!long.TryParse(word.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out offsetMs))
				{
					continue;
				}
				string piece = Util.Clean(word.Groups[3].Value);
				if (piece.Length == 0)
				{
					continue;
				}
				words.Add(new LyricWord { At = Math.Max(0.0, (double)(startMs + offsetMs) / 1000.0), Text = piece });
				builder.Append(piece);
			}
			if (words.Count == 0)
			{
				string plain = Util.Clean(KrcTags.Replace(content, ""));
				if (plain.Trim().Length == 0)
				{
					continue;
				}
				words.Add(new LyricWord { At = Math.Max(0.0, (double)startMs / 1000.0), Text = plain });
				builder.Append(plain);
			}
			lines.Add(new LyricLine
			{
				At = Math.Max(0.0, (double)startMs / 1000.0),
				Text = Util.Clean(builder.ToString()),
				Words = words
			});
		}
		if (translation != null)
		{
			for (int i = 0; i < lines.Count && i < translation.Count; i++)
			{
				lines[i].Translation = Util.Clean(translation[i]);
			}
		}
		if (romanization != null)
		{
			for (int i = 0; i < lines.Count && i < romanization.Count; i++)
			{
				lines[i].Romanization = Util.Clean(romanization[i]);
			}
		}
		lines.Sort((LyricLine a, LyricLine b) => a.At.CompareTo(b.At));
		return lines;
	}

	static List<string> KrcLanguage(string base64, long type, bool joinParts)
	{
		try
		{
			byte[] bytes = Convert.FromBase64String(base64);
			Dictionary<string, object> root = Util.Obj(Util.Parse(Encoding.UTF8.GetString(bytes)));
			if (root == null)
			{
				return null;
			}
			foreach (object entry in Util.List(root.ContainsKey("content") ? root["content"] : null))
			{
				Dictionary<string, object> section = Util.Obj(entry);
				if (section == null || Util.Long(section, "type", -1L) != type)
				{
					continue;
				}
				var result = new List<string>();
				foreach (object line in Util.List(section.ContainsKey("lyricContent") ? section["lyricContent"] : null))
				{
					if (line is string single)
					{
						result.Add(single);
						continue;
					}
					List<object> parts = Util.List(line);
					if (joinParts)
					{
						StringBuilder joined = new StringBuilder();
						foreach (object part in parts)
						{
							joined.Append(Convert.ToString(part, CultureInfo.InvariantCulture) ?? "");
						}
						result.Add(joined.ToString());
					}
					else
					{
						result.Add(parts.Count > 0 ? Convert.ToString(parts[0], CultureInfo.InvariantCulture) ?? "" : "");
					}
				}
				return result;
			}
		}
		catch
		{
		}
		return null;
	}

	public static int IndexAt(List<LyricLine> rows, double position)
	{
		int result = -1;
		for (int i = 0; i < rows.Count && rows[i].At <= position; i++)
		{
			result = i;
		}
		return result;
	}
}

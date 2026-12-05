using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Hd2Qd.HD2Music;

/// <summary>A small, dependency-free reader for the tags the local library actually shows.
/// ID3v2 (mp3) and MP4 ILST/mvhd (m4a) are parsed directly; everything else falls back to the
/// filename the caller supplies. ReadBytes is the test seam; Read feeds it bounded windows so a
/// large file never lands in memory in one piece.</summary>
internal sealed class LocalMetadata
{
    public string Title = "";

    public string Artist = "";

    public string Album = "";

    /// <summary>Seconds. Zero when the file carries no usable duration.</summary>
    public double Duration;

    /// <summary>Raw image bytes (JPEG/PNG/WebP), capped before they can reach the index.</summary>
    public byte[] Cover = new byte[0];

    /// <summary>Size + UTC mtime of the chosen sidecar image, empty when the picture came from
    /// the audio file itself. Upstream calls the same tuple art_stamp and keys its cover cache on
    /// it, so replacing a cover.jpg invalidates the already decoded texture.</summary>
    public string CoverStamp = "";

    /// <summary>One cap for the persisted index and the loader that reads it back.</summary>
    internal const int MaxCoverBytes = 262144;
    private const int HeadScanBytes = 512 * 1024;
    private const int TailScanBytes = 256 * 1024;
    /// <summary>A moov with a large ILST is read directly; its header can sit between the head and
    /// tail windows in files whose mdat is followed by a long free/moov tail.</summary>
    private const int MaxMoovBytes = 4 * 1024 * 1024;

    private static readonly byte[] MvhdId = Encoding.ASCII.GetBytes("mvhd");
    private static readonly byte[] MoovId = Encoding.ASCII.GetBytes("moov");
    private static readonly byte[] IlstId = Encoding.ASCII.GetBytes("ilst");
    private static readonly byte[] DataId = Encoding.ASCII.GetBytes("data");
    private static readonly byte[] CovrId = Encoding.ASCII.GetBytes("covr");
    private static readonly byte[] NamId = { 0xA9, 0x6E, 0x61, 0x6D }; // ©nam
    private static readonly byte[] ArtId = { 0xA9, 0x41, 0x52, 0x54 }; // ©ART
    private static readonly byte[] AlbId = { 0xA9, 0x61, 0x6C, 0x62 }; // ©alb
    private static readonly byte[] JpegMagic = { 0xFF, 0xD8, 0xFF };
    private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] RiffMagic = Encoding.ASCII.GetBytes("RIFF");
    private static readonly byte[] WebpMagic = Encoding.ASCII.GetBytes("WEBP");
    private static readonly byte[] FlacMagic = Encoding.ASCII.GetBytes("fLaC");

    /// <summary>Same-name .jpg/.jpeg/.png first, then the directory's cover.jpg/cover.png: the
    /// exact order of upstream's cover_paths(). No audio extension can appear here, so the track
    /// itself is never mistaken for a sidecar.</summary>
    internal static string[] CoverPaths(string path)
    {
        string directory = Path.GetDirectoryName(path) ?? "";
        string stem = Path.GetFileNameWithoutExtension(path);
        return new[]
        {
            Path.Combine(directory, stem + ".jpg"),
            Path.Combine(directory, stem + ".jpeg"),
            Path.Combine(directory, stem + ".png"),
            Path.Combine(directory, "cover.jpg"),
            Path.Combine(directory, "cover.png")
        };
    }

    /// <summary>Sidecar first, matching upstream: a replaced image wins without a re-tag and the
    /// embedded APIC/PICTURE/covr read below stays the fallback when no sidecar is usable.</summary>
    private static void ReadSidecar(string path, LocalMetadata result)
    {
        foreach (string image in CoverPaths(path))
        {
            try
            {
                var info = new FileInfo(image);
                if (!info.Exists || info.Length <= 0 || info.Length > MaxCoverBytes)
                {
                    continue;
                }
                byte[] bytes = File.ReadAllBytes(image);
                if (!IsImage(bytes))
                {
                    continue;
                }
                result.Cover = bytes;
                result.CoverStamp = info.Length.ToString(CultureInfo.InvariantCulture) + ":"
                    + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
                return;
            }
            catch
            {
                // A locked or vanishing sidecar must not hide the embedded cover.
            }
        }
    }

    private static bool IsImage(byte[] bytes)
    {
        return Matches(bytes, 0, JpegMagic) || Matches(bytes, 0, PngMagic)
            || (Matches(bytes, 0, RiffMagic) && Matches(bytes, 8, WebpMagic));
    }

    /// <summary>Read bounded windows plus the moov atom itself, so a long mdat cannot hide tags.</summary>
    public static LocalMetadata Read(string path)
    {
        var result = new LocalMetadata();
        try
        {
            ReadSidecar(path, result);
            using (FileStream stream = File.OpenRead(path))
            {
                long length = stream.Length;
                if (length <= 0)
                {
                    return result;
                }
                int headLength = (int)Math.Min(length, HeadScanBytes);
                byte[] head = new byte[headLength];
                ReadSome(stream, head, headLength);
                Merge(result, ReadBytes(head));
                if (length > HeadScanBytes)
                {
                    long tailStart = Math.Max(HeadScanBytes, length - TailScanBytes);
                    int tailLength = (int)(length - tailStart);
                    stream.Seek(tailStart, SeekOrigin.Begin);
                    byte[] tail = new byte[tailLength];
                    ReadSome(stream, tail, tailLength);
                    Merge(result, ReadBytes(tail));
                }
                if (!Matches(head, 0, FlacMagic) && LooksLikeMp4(head))
                {
                    byte[] moov = ReadMp4Moov(stream, length);
                    if (moov != null)
                    {
                        Merge(result, ReadBytes(moov));
                    }
                }
            }
        }
        catch
        {
        }
        return result;
    }

    private static bool LooksLikeMp4(byte[] head)
    {
        if (head == null || head.Length < 12) return false;
        return Matches(head, 4, Encoding.ASCII.GetBytes("ftyp"))
            || Matches(head, 4, MoovId)
            || Matches(head, 0, MoovId);
    }

    private static byte[] ReadMp4Moov(FileStream stream, long length)
    {
        long position = 0;
        while (position + 8 <= length)
        {
            stream.Seek(position, SeekOrigin.Begin);
            byte[] header = new byte[8];
            if (ReadSome(stream, header, header.Length) < header.Length) return null;
            long size = Be32(header, 0);
            int headerLength = 8;
            if (size == 1)
            {
                byte[] extended = new byte[8];
                if (ReadSome(stream, extended, extended.Length) < extended.Length) return null;
                size = (long)Be64(extended, 0);
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = length - position;
            }
            if (size < headerLength || position + size > length) return null;
            if (Matches(header, 4, MoovId))
            {
                int take = (int)Math.Min(size, MaxMoovBytes);
                byte[] moov = new byte[take];
                stream.Seek(position, SeekOrigin.Begin);
                return ReadSome(stream, moov, take) == take ? moov : null;
            }
            position += size;
        }
        return null;
    }

    public static LocalMetadata ReadBytes(byte[] file)
    {
        var result = new LocalMetadata();
        if (file == null || file.Length < 4)
        {
            return result;
        }
        if (file[0] == (byte)'I' && file[1] == (byte)'D' && file[2] == (byte)'3')
        {
            ParseId3(result, file);
        }
        else if (Matches(file, 0, FlacMagic))
        {
            ParseFlac(result, file);
        }
        else
        {
            ParseMp4(result, file);
        }
        return result;
    }

    private static int ReadSome(Stream stream, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buffer, read, count - read);
            if (n <= 0)
            {
                break;
            }
            read += n;
        }
        return read;
    }

    private static void Merge(LocalMetadata target, LocalMetadata source)
    {
        if (source == null)
        {
            return;
        }
        if (string.IsNullOrEmpty(target.Title)) target.Title = source.Title;
        if (string.IsNullOrEmpty(target.Artist)) target.Artist = source.Artist;
        if (string.IsNullOrEmpty(target.Album)) target.Album = source.Album;
        if (target.Duration <= 0) target.Duration = source.Duration;
        if (target.Cover.Length == 0) target.Cover = source.Cover;
    }

    // --- ID3v2 (mp3) ---------------------------------------------------------------------

    private static void ParseId3(LocalMetadata meta, byte[] file)
    {
        if (file.Length < 10)
        {
            return;
        }
        int major = file[3];
        if (major < 2 || major > 4)
        {
            return;
        }
        int tagSize = SynchSafe(file, 6);
        if (tagSize <= 0)
        {
            return;
        }
        int end = Math.Min(file.Length, 10 + tagSize);
        int headerLength = (major == 2 ? 6 : 10);
        int position = 10;
        while (position + headerLength <= end)
        {
            string id;
            int frameLength;
            if (major == 2)
            {
                id = Ascii(file, position, 3);
                frameLength = (file[position + 3] << 16) | (file[position + 4] << 8) | file[position + 5];
            }
            else
            {
                id = Ascii(file, position, 4);
                frameLength = (major == 4 ? SynchSafe(file, position + 4) : (int)Be32(file, position + 4));
            }
            int dataAt = position + headerLength;
            if (frameLength <= 0 || dataAt + frameLength > end)
            {
                break;
            }
            ApplyId3Frame(meta, file, major, id, dataAt, frameLength);
            position = dataAt + frameLength;
        }
    }

    private static void ApplyId3Frame(LocalMetadata meta, byte[] file, int major, string id, int at, int length)
    {
        if (major == 2)
        {
            switch (id)
            {
                case "TT2": meta.Title = Text(file, at, length); break;
                case "TP1": meta.Artist = Text(file, at, length); break;
                case "TAL": meta.Album = Text(file, at, length); break;
                case "TLE": meta.Duration = Milliseconds(file, at, length); break;
                case "PIC": meta.Cover = Picture(file, at, length); break;
            }
            return;
        }
        switch (id)
        {
            case "TIT2": meta.Title = Text(file, at, length); break;
            case "TPE1": meta.Artist = Text(file, at, length); break;
            case "TALB": meta.Album = Text(file, at, length); break;
            case "TLEN": meta.Duration = Milliseconds(file, at, length); break;
            case "APIC": meta.Cover = Picture(file, at, length); break;
        }
    }

    private static string Text(byte[] file, int at, int length)
    {
        if (length <= 0)
        {
            return "";
        }
        byte encoding = file[at];
        byte[] raw = Slice(file, at + 1, length - 1);
        string value;
        switch (encoding)
        {
            case 1:
                value = Utf16(raw, 0);
                break;
            case 2:
                value = Utf16(raw, 1);
                break;
            case 3:
                value = Utf8OrGbk(raw);
                break;
            default:
                // Encoding 0 claims Latin-1, but Chinese taggers routinely write GBK bytes with
                // that byte left at 0. Decoding as Latin-1 would produce unreadable mojibake.
                value = LatinOrGbk(raw);
                break;
        }
        return value.Trim('\0', ' ', '\r', '\n');
    }

    private static double Milliseconds(byte[] file, int at, int length)
    {
        string value = Text(file, at, length);
        double ms;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out ms) && ms > 0
            ? ms / 1000.0 : 0.0;
    }

    private static byte[] Picture(byte[] file, int at, int length)
    {
        byte[] frame = Slice(file, at, length);
        // Locating the image magic is robust to ID3v2.2 PIC's three-byte format, to APIC
        // descriptions in any encoding, and to taggers that put an odd value in the MIME field.
        int start = IndexOf(frame, JpegMagic, 0, frame.Length);
        if (start < 0) start = IndexOf(frame, PngMagic, 0, frame.Length);
        if (start < 0) start = IndexOf(frame, RiffMagic, 0, frame.Length);
        if (start < 0 || (Matches(frame, start, RiffMagic) && !Matches(frame, start + 8, WebpMagic)))
        {
            return new byte[0];
        }
        return Capped(frame, start, frame.Length - start);
    }

    // --- MP4 (m4a) -----------------------------------------------------------------------

    // --- FLAC -----------------------------------------------------------------------------

    private static void ParseFlac(LocalMetadata meta, byte[] file)
    {
        if (file.Length < 8 || !Matches(file, 0, FlacMagic)) return;
        int position = 4;
        while (position + 4 <= file.Length)
        {
            int type = file[position] & 0x7F;
            bool last = (file[position] & 0x80) != 0;
            int length = (file[position + 1] << 16) | (file[position + 2] << 8) | file[position + 3];
            int data = position + 4;
            if (length < 0 || data + length > file.Length) return;
            if (type == 0 && length >= 18)
            {
                ulong packed = Be64(file, data + 10);
                int sampleRate = (int)((packed >> 44) & 0xFFFFF);
                ulong samples = packed & 0xFFFFFFFFF;
                if (sampleRate > 0 && samples > 0) meta.Duration = (double)samples / sampleRate;
            }
            else if (type == 4)
            {
                ParseVorbisComment(meta, file, data, length);
            }
            else if (type == 6 && meta.Cover.Length == 0)
            {
                meta.Cover = ParseFlacPicture(file, data, length);
            }
            position = data + length;
            if (last) return;
        }
    }

    private static void ParseVorbisComment(LocalMetadata meta, byte[] file, int at, int length)
    {
        int end = at + length;
        if (at + 4 > end) return;
        uint vendorLength = Le32(file, at);
        at += 4 + (int)vendorLength;
        if (at + 4 > end) return;
        uint count = Le32(file, at);
        at += 4;
        for (uint i = 0; i < count && at + 4 <= end; i++)
        {
            uint itemLength = Le32(file, at);
            at += 4;
            if (itemLength > end - at) return;
            string text = Decode(new UTF8Encoding(false, false), file, at, (int)itemLength);
            at += (int)itemLength;
            int eq = text.IndexOf('=');
            if (eq < 0) continue;
            string key = text.Substring(0, eq).ToUpperInvariant();
            string value = text.Substring(eq + 1);
            if (key == "TITLE") meta.Title = value;
            else if (key == "ARTIST") meta.Artist = value;
            else if (key == "ALBUM") meta.Album = value;
        }
    }

    private static byte[] ParseFlacPicture(byte[] file, int at, int length)
    {
        int end = at + length;
        if (at + 8 > end) return new byte[0];
        uint mimeLength = Le32(file, at + 4);
        at += 8 + (int)mimeLength;
        if (at + 4 > end) return new byte[0];
        uint descriptionLength = Le32(file, at);
        at += 4 + (int)descriptionLength;
        if (at + 16 > end) return new byte[0];
        at += 16; // width, height, depth, indexed colors
        if (at + 4 > end) return new byte[0];
        uint imageLength = Le32(file, at);
        at += 4;
        if (imageLength <= 0 || at > end) return new byte[0];
        int take = (int)Math.Min(imageLength, end - at);
        return Capped(file, at, take);
    }

    private static void ParseMp4(LocalMetadata meta, byte[] file)
    {
        int mvhd = IndexOf(file, MvhdId, 0, file.Length);
        if (mvhd >= 4 && mvhd + 24 <= file.Length)
        {
            int box = mvhd + 4; // full-box version + flags
            byte version = file[box];
            if (version == 0 && box + 20 <= file.Length)
            {
                uint timescale = Be32(file, box + 12);
                uint duration = Be32(file, box + 16);
                if (timescale > 0 && duration > 0)
                {
                    meta.Duration = (double)duration / timescale;
                }
            }
            else if (version == 1 && box + 32 <= file.Length)
            {
                uint timescale = Be32(file, box + 20);
                ulong duration = Be64(file, box + 24);
                if (timescale > 0 && duration > 0)
                {
                    meta.Duration = (double)duration / timescale;
                }
            }
        }

        int ilst = IndexOf(file, IlstId, 0, file.Length);
        if (ilst < 4)
        {
            return;
        }
        long end = file.Length;
        uint boxSize = Be32(file, ilst - 4);
        if (boxSize >= 8 && (long)(ilst - 4) + boxSize <= file.Length)
        {
            end = (long)(ilst - 4) + boxSize;
        }
        int position = ilst + 4;
        while (position + 8 <= end)
        {
            uint childSize = Be32(file, position);
            if (childSize < 8 || position + (long)childSize > end)
            {
                break;
            }
            int childEnd = (int)(position + childSize);
            int id = position + 4;
            int data = IndexOf(file, DataId, position + 8, childEnd);
            if (data >= 4 && data + 16 <= childEnd)
            {
                int payload = data + 12; // size(4) + 'data'(4) + type(4) + locale(4)
                int payloadEnd = childEnd;
                uint dataSize = Be32(file, data - 4);
                if (dataSize >= 16 && (long)(data - 4) + dataSize <= childEnd)
                {
                    payloadEnd = (int)(data - 4 + dataSize);
                }
                int payloadLength = payloadEnd - payload;
                if (payloadLength > 0)
                {
                    int dataType = (int)Be32(file, data + 4); // 1 = UTF-8, 2 = UTF-16BE
                    string text = dataType == 2 && payloadLength >= 2
                        ? Decode(new UnicodeEncoding(true, false, false), file, payload, payloadLength)
                        : Decode(new UTF8Encoding(false, false), file, payload, payloadLength);
                    text = text.Trim('\0', ' ', '\r', '\n');
                    if (Matches(file, id, NamId)) meta.Title = text;
                    else if (Matches(file, id, ArtId)) meta.Artist = text;
                    else if (Matches(file, id, AlbId)) meta.Album = text;
                    else if (Matches(file, id, CovrId)) meta.Cover = Mp4Cover(file, payload, payloadLength);
                }
            }
            position = childEnd;
        }
    }

    private static byte[] Mp4Cover(byte[] file, int offset, int length)
    {
        int start = IndexOf(file, PngMagic, offset, offset + length);
        if (start < 0) start = IndexOf(file, JpegMagic, offset, offset + length);
        if (start < 0) start = IndexOf(file, RiffMagic, offset, offset + length);
        if (start < 0 || (Matches(file, start, RiffMagic) && !Matches(file, start + 8, WebpMagic)))
        {
            return new byte[0];
        }
        return Capped(file, start, offset + length - start);
    }

    // --- text / byte helpers -------------------------------------------------------------

    private static string Utf8OrGbk(byte[] raw)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return Decode(Encoding.GetEncoding(936), raw, 0, raw.Length);
        }
    }

    private static string LatinOrGbk(byte[] raw)
    {
        bool high = false;
        foreach (byte b in raw)
        {
            if (b >= 0x80) { high = true; break; }
        }
        if (high)
        {
            string gbk = Decode(Encoding.GetEncoding(936), raw, 0, raw.Length);
            if (ContainsCjk(gbk))
            {
                return gbk;
            }
        }
        return Decode(Encoding.GetEncoding(28591), raw, 0, raw.Length);
    }

    private static bool ContainsCjk(string value)
    {
        foreach (char c in value)
        {
            if (c >= '\u2E80')
            {
                return true;
            }
        }
        return false;
    }

    private static string Utf16(byte[] raw, int bigEndian)
    {
        if (raw.Length < 2)
        {
            return "";
        }
        int skip = 0;
        bool big = bigEndian != 0;
        if (raw[0] == 0xFF && raw[1] == 0xFE) { big = false; skip = 2; }
        else if (raw[0] == 0xFE && raw[1] == 0xFF) { big = true; skip = 2; }
        return Decode(new UnicodeEncoding(big, false, false), raw, skip, raw.Length - skip);
    }

    private static string Decode(Encoding codec, byte[] bytes, int offset, int length)
    {
        if (offset < 0 || length <= 0 || offset + length > bytes.Length)
        {
            return "";
        }
        try
        {
            return codec.GetString(bytes, offset, length);
        }
        catch
        {
            return "";
        }
    }

    private static byte[] Capped(byte[] bytes, int offset, int length)
    {
        int take = Math.Min(Math.Min(length, bytes.Length - offset), MaxCoverBytes);
        if (take <= 0)
        {
            return new byte[0];
        }
        byte[] cover = new byte[take];
        Buffer.BlockCopy(bytes, offset, cover, 0, take);
        return cover;
    }

    private static byte[] Slice(byte[] bytes, int offset, int length)
    {
        if (offset < 0 || length <= 0 || offset + length > bytes.Length)
        {
            return new byte[0];
        }
        byte[] slice = new byte[length];
        Buffer.BlockCopy(bytes, offset, slice, 0, length);
        return slice;
    }

    private static string Ascii(byte[] bytes, int offset, int length) =>
        Decode(Encoding.ASCII, bytes, offset, length);

    private static bool Matches(byte[] bytes, int offset, byte[] signature)
    {
        if (offset < 0 || offset + signature.Length > bytes.Length)
        {
            return false;
        }
        for (int i = 0; i < signature.Length; i++)
        {
            if (bytes[offset + i] != signature[i])
            {
                return false;
            }
        }
        return true;
    }

    private static int IndexOf(byte[] bytes, byte[] signature, int from, int to)
    {
        if (from < 0 || to > bytes.Length || signature.Length > to - from)
        {
            return -1;
        }
        for (int i = from; i + signature.Length <= to; i++)
        {
            if (Matches(bytes, i, signature))
            {
                return i;
            }
        }
        return -1;
    }

    private static int SynchSafe(byte[] bytes, int at) =>
        ((bytes[at] & 0x7F) << 21) | ((bytes[at + 1] & 0x7F) << 14)
        | ((bytes[at + 2] & 0x7F) << 7) | (bytes[at + 3] & 0x7F);

    private static uint Le32(byte[] bytes, int at)
    {
        if (at < 0 || at + 4 > bytes.Length)
        {
            return 0;
        }
        return (uint)(bytes[at] | (bytes[at + 1] << 8) | (bytes[at + 2] << 16) | (bytes[at + 3] << 24));
    }

    private static uint Be32(byte[] bytes, int at)
    {
        if (at < 0 || at + 4 > bytes.Length)
        {
            return 0;
        }
        return (uint)((bytes[at] << 24) | (bytes[at + 1] << 16) | (bytes[at + 2] << 8) | bytes[at + 3]);
    }

    private static ulong Be64(byte[] bytes, int at)
    {
        if (at < 0 || at + 8 > bytes.Length)
        {
            return 0;
        }
        return ((ulong)Be32(bytes, at) << 32) | Be32(bytes, at + 4);
    }
}

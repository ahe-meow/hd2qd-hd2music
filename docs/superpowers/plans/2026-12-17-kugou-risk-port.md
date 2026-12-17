# Kugou Risk-Bypass Port Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Port the complete risk-control bypass surface of `kugoumusicapi@43136d7` (MIT) into the C# plugin as a minimal Kugou gateway client (`KugouCrypto`, `KugouRisk`, `KugouDevice`, `KugouClient`) with offline fixed-vector tests in `tests/Verify.cs`.

**Architecture:** Pure crypto/signature helpers in `KugouCrypto`; deterministic behavior-fingerprint generator in `KugouRisk`; device identity + per-platform credential slots in `KugouDevice`; a thin `KugouClient` that speaks the gateway protocol (default params/headers/signature/SSA hook) and exposes the 10 risk/verify/auth endpoints. Transport is a `Func<KugouRequest, KugouResponse>` so Verify runs fully offline. No Engine/UI wiring in this change.

**Tech Stack:** C# / .NET Framework 4.8 (`net48`), `System.Security.Cryptography`, `System.Numerics`, `System.Net.HttpWebRequest`, `System.Web.Script.Serialization` via existing `Util`.

**Spec:** `docs/superpowers/specs/2026-12-17-kugou-risk-port-design.md`

## Global Constraints

- Target `net48`, `<LangVersion>latest</LangVersion>`, framework assemblies only (`Verify.CheckReferences` allowlist; no NuGet packages).
- No Engine/PlayerView/settings/`Lang/*.json` changes; no visible text added.
- No live network calls in Verify; default `HttpWebRequest` sender is only constructed, never invoked by tests.
- Constants copied verbatim from upstream commit `43136d7` (see spec §Crypto design).
- No `X-Real-IP`/`X-Forwarded-For` headers; no `console.log` of simulate plaintext; never log credentials or `sid/edt` plaintext.
- Working tree has unrelated uncommitted changes (`docs/release-notes/v2.8.5.md`, `docs/research/`) — do not stage or touch them.
- Short comments only where an upstream quirk is non-obvious.

## Review Focus

1. JSON numeric type drift: `Util.Parse` yields `int`/`long`/`double`; a params value of `1` vs `1.0` changes the signature string. Signature must format numbers invariantly (ints as `1`, doubles as JS does).
2. Missing/empty device fields: a fresh `KugouDevice` has empty `Dfid`; request default must be `-` while `KugouRisk` plaintext uses `0`. Empty `userid`/`token` must be omitted from default params (not sent as empty).
3. `ssa-code` header case: HTTP headers arrive as `Ssa-Code`/`ssa-code`; lookup must be case-insensitive and attach `edt/sid/ssaCode` on both success and failure bodies.
4. `RegisterDev` response is AES-encrypted base64, not JSON: JSON-first parsing would throw before decryption. Sender must keep raw bytes.
5. Large-integer RSA padding: OAEP/PKCS#1 blocks need a leading zero byte when the high bit is set; `BigInteger` must be built big-endian (`isUnsigned` + prepended 0x00).

---

### Task 1: `KugouCrypto` — signatures + device helpers

**Files:**
- Create: `src/KugouCrypto.cs`
- Modify: `src/HD2QD.HD2Music.csproj` (add `<Compile Include="KugouCrypto.cs" />` alphabetically between `I18n.cs` and `LoginWindow.cs`)
- Test: `tests/Verify.cs` (add `CheckKugouCrypto(asm)`; register `CheckKugouCrypto(asm);` after `CheckWeapiFallback(asm);` in `Main` and `gate("kugou crypto", () => CheckKugouCrypto(asm));` after `gate("weapi", ...)` in `RunCiSubset`)

**Interfaces:**
- Produces:
  - `internal static class KugouCrypto` constants: `AppIdStd=1005`, `ClientVerStd=20489`, `AppIdLite=3116`, `ClientVerLite=11440`, `SrcAppId=2919`.
  - `public static string Md5Hex(string text)`, `public static string Md5Hex(object value)` (JSON via `Util.Serialize`).
  - `public static string SignatureAndroid(Dictionary<string, object> parameters, string body, bool lite)`
  - `public static string SignatureWeb(Dictionary<string, object> parameters, string body)`
  - `public static string SignatureRegister(Dictionary<string, object> parameters)`
  - `public static string SignKey(string hash, string mid, object userId, object appId, bool lite)`
  - `public static string SignParamsKey(object data, object appId, object clientVer, bool lite)`
  - `public static string RandomString(int length)`, `public static string GenerateGuid()`, `public static string CalculateMid(string guid)`, `public static string GenerateWebGlHash()`

- [ ] **Step 1: Write failing Verify assertions**

Add to `tests/Verify.cs` (inside `Program` class, near `CheckWeapiFallback`):

```csharp
static void CheckKugouCrypto(Assembly asm)
{
    Type c = asm.GetType("Hd2Qd.HD2Music.KugouCrypto", false);
    if (c == null) { Fail("KugouCrypto is missing"); return; }
    Func<string, MethodInfo> m = n => c.GetMethod(n, BindingFlags.Public | BindingFlags.Static);
    var p = new Dictionary<string, object> { { "appid", "1005" }, { "clientver", "20489" }, { "keyword", "hello world" }, { "mid", "123" }, { "page", 1 } };
    string a = (string)m("SignatureAndroid").Invoke(null, new object[] { p, "{\"q\":\"a\"}", false });
    if (a != "02d68ef6b839f608dd3fab75eaa3bcab") { Fail("kugou android signature std vector: " + a); return; }
    var pl = new Dictionary<string, object> { { "appid", "3116" }, { "clientver", "11440" }, { "keyword", "hello world" }, { "mid", "123" }, { "page", 1 } };
    if ((string)m("SignatureAndroid").Invoke(null, new object[] { pl, "{\"q\":\"a\"}", true }) != "0f5639416493b10c462f83575a4e4e01") { Fail("kugou android signature lite vector"); return; }
    var po = new Dictionary<string, object> { { "appid", "1005" }, { "extra", new Dictionary<string, object> { { "x", 1 }, { "y", "a" } } }, { "mid", "123" } };
    if ((string)m("SignatureAndroid").Invoke(null, new object[] { po, "", false }) != "4b19827af9f88c45a544ab166d7831ef") { Fail("kugou android signature object-param vector"); return; }
    var pw = new Dictionary<string, object> { { "appid", 1001 }, { "plat", 4 }, { "qrcode", "abc" }, { "type", 1 } };
    if ((string)m("SignatureWeb").Invoke(null, new object[] { pw, "" }) != "843ae7f6828f1fca0cbb0522e9fa471f") { Fail("kugou web signature vector"); return; }
    var pr = new Dictionary<string, object> { { "a", "2" }, { "b", "1" }, { "c", "10" } };
    if ((string)m("SignatureRegister").Invoke(null, new object[] { pr }) != "9ef8ac651f7374a94a1b095c4494fcdf") { Fail("kugou register signature vector"); return; }
    if ((string)m("SignKey").Invoke(null, new object[] { "abcdef0123456789abcdef0123456789", "123", "0", "1005", false }) != "29af157a7946f64fcfd83b8ddd590546") { Fail("kugou signKey std vector"); return; }
    if ((string)m("SignKey").Invoke(null, new object[] { "abcdef0123456789abcdef0123456789", "123", "0", "3116", true }) != "02b036d1fcf8c816662dd89fab46acba") { Fail("kugou signKey lite vector"); return; }
    if ((string)m("SignParamsKey").Invoke(null, new object[] { "1700000000", "1005", "20489", false }) != "a1f65b6a8fe7e191521406ce8661ae02") { Fail("kugou signParamsKey std vector"); return; }
    if ((string)m("SignParamsKey").Invoke(null, new object[] { "1700000000", "3116", "11440", true }) != "bad0ee207bf429bd91402b77fc8f7a5b") { Fail("kugou signParamsKey lite vector"); return; }
    // device helpers
    string guid = (string)m("GenerateGuid").Invoke(null, null);
    if (!Regex.IsMatch(guid, "^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$")) { Fail("kugou guid not uuid v4: " + guid); return; }
    string mid = (string)m("CalculateMid").Invoke(null, new object[] { "550e8400-e29b-41d4-a716-446655440000" });
    string expectedMid = System.Numerics.BigInteger.Parse(
        string.Concat(System.Security.Cryptography.MD5.Create().ComputeHash(Encoding.UTF8.GetBytes("550e8400-e29b-41d4-a716-446655440000")).Select(b => b.ToString("x2"))),
        System.Globalization.NumberStyles.HexNumber).ToString();
    if (mid != expectedMid) { Fail("kugou CalculateMid mismatch: " + mid); return; }
    string rs = (string)m("RandomString").Invoke(null, new object[] { 10 });
    if (rs.Length != 10 || rs.Any(ch => !"1234567890ABCDEFGHIJKLMNOPQRSTUVWXYZ".Contains(ch))) { Fail("kugou RandomString alphabet/length"); return; }
    Pass("kugou crypto signatures and device helpers match pinned vectors");
}
```

- [ ] **Step 2: Run Verify to confirm failure**

Run: `cmd /c build.bat`
Expected: build passes (old DLL) then Verify fails with `kugou crypto` / `KugouCrypto is missing`.

- [ ] **Step 3: Implement `KugouCrypto` signatures + helpers**

In `src/KugouCrypto.cs`:

- `Md5Hex(string)`: `MD5.Create()` over UTF-8, lowercase hex (`b.ToString("x2")`). `Md5Hex(object)`: if string → `Md5Hex((string)value)`; else `Md5Hex(Util.Serialize(value))`.
- Value formatting helper `Format(object v)`: `null` → `""`; `string` → as-is; `bool` → `"true"/"false"`; `IFormattable` → `ToString(null, CultureInfo.InvariantCulture)`; dictionary/array/enumerable → `Util.Serialize(v)`.
- `SignatureAndroid`: salt = lite ? `LnT6xpN3khm36zse0QzvmgTZ3waWdRSA` : `OIlwieks28dk2k092lksi2UIkp`; keys sorted ordinal; `k + "=" + Format(v)`; `Md5Hex(salt + joined + (body ?? "") + salt)`.
- `SignatureWeb`: salt `NVPh5oo715z5DIWAeQlhMDsWXXQV4hwt`, same join (no object stringify needed beyond `Format`); `Md5Hex(salt + joined + (body ?? "") + salt)`.
- `SignatureRegister`: values sorted ordinal as strings (`Format`), `Md5Hex("1014" + joined + "1014")`.
- `SignKey`: salt = lite ? `185672dd44712f60bb1736df5a377e82` : `57ae12eb6890223e355ccfcb74edf70d`; `Md5Hex(Format(hash) + salt + Format(appId) + Format(mid) + Format(userId ?? 0))`.
- `SignParamsKey`: salt = lite ? `LnT6xpN3khm36zse0QzvmgTZ3waWdRSA` : `OIlwieks28dk2k092lksi2UIkp`; `Md5Hex(Format(appId) + salt + Format(clientVer) + Format(data))`.
- `RandomString(len)`: `RNGCryptoServiceProvider`, alphabet `1234567890ABCDEFGHIJKLMNOPQRSTUVWXYZ`, `alphabet[byte % alphabet.Length]` (upstream uses `ceil(35 * Math.random())`; any uniform pick over the alphabet matches the observed alphabet; use `b % 36`).
- `GenerateGuid()`: `Guid.NewGuid().ToString()`.
- `CalculateMid(guid)`: `BigInteger.Parse(Md5Hex(guid), NumberStyles.HexNumber).ToString()`.
- `GenerateWebGlHash()`: two random uint32s via `RNGCryptoServiceProvider`, decimal string of `(ulong)hi << 32 | lo`.

- [ ] **Step 4: Run Verify to confirm pass**

Run: `cmd /c build.bat`
Expected: all green, `kugou crypto signatures and device helpers match pinned vectors`.

- [ ] **Step 5: Commit**

```bash
git add src/KugouCrypto.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: add Kugou request signing and device helpers"
```

---

### Task 2: `KugouCrypto` — AES + RSA helpers

**Files:**
- Modify: `src/KugouCrypto.cs`
- Test: `tests/Verify.cs` (extend `CheckKugouCrypto`)

**Interfaces:**
- Produces:
  - `public static string CryptoAesEncryptHex(object data, string key)` (key required; 16-char ASCII key string; derived AES-256 key `md5(key)[0..32]` ASCII, IV `md5(key)[16..32]` ASCII)
  - `public static KeyValuePair<string, string> CryptoAesEncryptWithKey(object data, string key = null)` → `{ hex, key }` (`key` generated via `RandomString(16).ToLowerInvariant()` when null)
  - `public static string CryptoAesDecryptHex(string hex, string key)`
  - `public static string PlaylistAesEncryptB64(object data, string key6)` (AES-128, key `md5(key6)[0..16]`, IV `md5(key6)[16..32]`)
  - `public static string PlaylistAesDecryptB64(string base64, string key6)`
  - `public static string CryptoRsaEncrypt(object data, bool lite)` (1024-bit raw RSA of zero-right-padded bytes, 256 hex)
  - `public static string RsaEncrypt2(object data, bool lite, byte[] paddingString = null)` (PKCS#1 v1.5 type 2, hex 256; `paddingString` seam for tests; default random non-zero bytes)
  - `public static string RsaOaepSha256Base64(byte[] message, byte[] seed = null)` (2048-bit OAEP SHA-256 / MGF1-SHA-256, base64)
  - `public static string RsaEncrypt2HexFromBlock(byte[] block, bool lite)` internal raw helper not needed publicly.

- [ ] **Step 1: Write failing Verify assertions (append inside `CheckKugouCrypto`)**

```csharp
string aesEmpty = (string)m("CryptoAesEncryptHex").Invoke(null, new object[] { new Dictionary<string, object>(), "abcdefghijklmnop" });
if (aesEmpty != "71d7972d8b00ba9a8c0228465243f08b") { Fail("kugou cryptoAesEncrypt {} vector: " + aesEmpty); return; }
string aesCode = (string)m("CryptoAesEncryptHex").Invoke(null, new object[] { new Dictionary<string, object> { { "code", "123456" } }, "abcdefghijklmnop" });
if (aesCode != "38da4e10c685da54141d959cb7552b6721537bb4d8fae703b2172366924d6712") { Fail("kugou cryptoAesEncrypt code vector"); return; }
if ((string)m("CryptoAesDecryptHex").Invoke(null, new object[] { aesCode, "abcdefghijklmnop" }) != "{\"code\":\"123456\"}") { Fail("kugou cryptoAesDecrypt round trip"); return; }
string plAes = (string)m("PlaylistAesEncryptB64").Invoke(null, new object[] { new Dictionary<string, object> { { "a", 1 } }, "abc123" });
if (plAes != "yywIyMHjBI3COREyEfp/JQ==") { Fail("kugou playlistAesEncrypt vector: " + plAes); return; }
if ((string)m("PlaylistAesDecryptB64").Invoke(null, new object[] { plAes, "abc123" }) != "{\"a\":1}") { Fail("kugou playlistAesDecrypt round trip"); return; }
string rsaStd = (string)m("CryptoRsaEncrypt").Invoke(null, new object[] { new Dictionary<string, object> { { "key", "abcdefghijklmnop" } }, false });
if (rsaStd != "8327722bfd82fe79892de4e3419b1f68d90836367cb9639aa6fc6bac4064e8d3242e9c4e06aadb9688c98ff2c06aadad2352544e1a796f464bc9297f66b2ad42ab6cd27f061cb18453dda1f02108cffd26614299366209d069de999419d034611b598bfa57eb54a43c58c553049a830cd4c47c922268ee062508c0479988c4f4") { Fail("kugou cryptoRsaEncrypt std vector: " + rsaStd); return; }
string rsaLite = (string)m("CryptoRsaEncrypt").Invoke(null, new object[] { new Dictionary<string, object> { { "key", "abcdefghijklmnop" } }, true });
if (!rsaLite.StartsWith("ace67bdc7adb878dda7a606bb33715c8ab7d699099b8a8b215206e9e1cbb45799ae8702c59dd935b66f05c7afa03400a41c61efb619880274b5de90de41c6f4a", StringComparison.Ordinal)) { Fail("kugou cryptoRsaEncrypt lite vector: " + rsaLite); return; }
byte[] ps = Enumerable.Repeat((byte)0x11, 128 - 3 - Encoding.UTF8.GetByteCount("{\"aes\":\"abc123\",\"uid\":\"0\",\"token\":\"\"}")).ToArray();
string r2 = (string)m("RsaEncrypt2").Invoke(null, new object[] { new Dictionary<string, object> { { "aes", "abc123" }, { "uid", "0" }, { "token", "" } }, false, ps });
if (r2 != "2e6db4a49595435a72fa47a243c238002d0f9988c29d6ce4da9362cc8801b3455ddc611c84edd22bc6bc8af6f3bb7366e37bba55ecbe5c7326165150d0516219f02f43594210b6c3c1056bc01f05d7c7129aa7b7015be22c27372f566f97bd4afef17e625d08b7067180bbfd048c01c444ba4e3b73eb2c3e549aed65b8156be6") { Fail("kugou rsaEncrypt2 std vector: " + r2); return; }
string oaep = (string)m("RsaOaepSha256Base64").Invoke(null, new object[] { Encoding.UTF8.GetBytes("0123456789abcdef"), Enumerable.Repeat((byte)0x01, 32).ToArray() });
if (oaep != "dPc2BuP/6r8NBlODQ07Ic+Nb+3PCdLzcYihx4gCySLNDSKaQwaWTCVHeToBmzWJMbi+x5hO8ReXHJc1DUw46hlfF/hr1O6zUTvdazh9htOOHLK7nZlkzWBiNnGK2qFweDajkpqjgjX5XcdrDHvUa7cSvh4txG7iBT5uIgqAGJVDuZMJ4TkFBmA3SrN2us9eyV/6TQTkqV9GfWofe9xPUDCkETGwG7uhCmTGXkSRG6op1rgQT/rpCr18O1HtRcEv7CDRl0H10R9bN9DOI4XlxfoyOhXYuXQ0LqO2NqiZU+hjp3ycoyjnNIrA3nBCdTBnR4PuJoHNg0wRvIW3rYp3Bzw==") { Fail("kugou OAEP vector: " + oaep); return; }
```

- [ ] **Step 2: Run Verify to confirm failure** — `cmd /c build.bat` → `kugou OAEP vector`/missing method.

- [ ] **Step 3: Implement AES + RSA helpers in `src/KugouCrypto.cs`**

- `CryptoAesEncryptHex`: `plain = data is string s ? s : Util.Serialize(data)`; `k = Md5Hex(key)`; AES-CBC PKCS7, key = UTF8(`k.Substring(0, 32)`), IV = UTF8(`k.Substring(16, 16)`); hex lowercase.
- `CryptoAesDecryptHex`: inverse.
- `PlaylistAesEncryptB64` / `PlaylistAesDecryptB64`: `k = Md5Hex(key6)`; AES-CBC PKCS7, key = UTF8(`k.Substring(0, 16)`), IV = UTF8(`k.Substring(16, 16)`); base64.
- PEM parser: strip header/footer/newlines, base64-decode, read ASN.1 DER `SubjectPublicKeyInfo` → `RSAPublicKey` (`30 0d 06 09 2a 86 48 86 f7 0d 01 01 01 05 00 03 81 81 00` for 1024-bit; 2048-bit length differs) — simpler: use `RSACryptoServiceProvider` `ImportParameters` built from `RSAParameters` parsed by a tiny DER reader: SEQUENCE { SEQUENCE { OID, NULL }, BIT STRING { SEQUENCE { INTEGER n, INTEGER e } } }. Read n/e big-endian; strip leading 0x00. Constants `StdRsaPem`, `LiteRsaPem`, `OaepRsaPem` copied verbatim from spec/upstream (`crypto.js:4-5`, `generate_simulate.js:35`).
- Big-endian helpers: `BigIntegerFromBigEndian(byte[] b)` = `new BigInteger(b.Concat(new byte[] { 0 }).ToArray(), isUnsigned: true)`? net48 has no `isUnsigned` ctor; use `new BigInteger(b.Reverse().Concat(new byte[] { 0 }).ToArray())` (little-endian with trailing 0 sign byte). `ToBigEndian(BigInteger v, int length)` = `v.ToByteArray()` reversed, strip leading zero, left-pad to `length`.
- `CryptoRsaEncrypt`: plaintext bytes = `data is string s2 ? s2 : Util.Serialize(data)`; pad right to 128 bytes; `ModPow(65537, n)`; hex left-pad 256.
- `RsaEncrypt2`: block = `00 02 PS 00 M`; PS length `128 - 3 - m.Length`; if `paddingString != null` use it (must be that length; if shorter pad with 0x01? — plan: use supplied array exactly, require exact length); else random non-zero bytes via RNG (`while` fill, reject 0); `ModPow`; hex 256.
- `RsaOaepSha256Base64`: k=256, hLen=32; `lHash = SHA256(empty)`; `DB = lHash || 0x00*(k - m.Length - 2*hLen - 2) || 0x01 || m`; seed = `seed ?? random 32 bytes`; `dbMask = MGF1(seed, k - hLen - 1)`, `maskedDB = DB xor dbMask`, `seedMask = MGF1(maskedDB, hLen)`, `maskedSeed = seed xor seedMask`; `EM = 0x00 || maskedSeed || maskedDB`; `ModPow` with OAEP key; base64 of 256-byte big-endian result.
- `MGF1(seed, length)`: counter 0.. as 4-byte big-endian appended to seed, SHA256, concatenate, truncate.

- [ ] **Step 4: Run Verify to confirm pass** — `cmd /c build.bat` all green.

- [ ] **Step 5: Commit**

```bash
git add src/KugouCrypto.cs tests/Verify.cs
git commit -m "feat: add Kugou AES and RSA helpers with pinned vectors"
```

---

### Task 3: `KugouRisk` — behavior fingerprint generator

**Files:**
- Create: `src/KugouRisk.cs`
- Modify: `src/HD2QD.HD2Music.csproj` (add `<Compile Include="KugouRisk.cs" />` between `KugouDevice.cs` and `KugouCrypto.cs`? alphabetical: `KugouClient.cs`, `KugouCrypto.cs`, `KugouDevice.cs`, `KugouRisk.cs` — add all four now in Task 4/5 as they are created; for this task add `KugouRisk.cs` after `KugouCrypto.cs`)
- Test: `tests/Verify.cs` (extend `CheckKugouCrypto` or add `CheckKugouRisk`; register in `Main` + `RunCiSubset` gate `"kugou risk"`)

**Interfaces:**
- Produces:
  - `public sealed class KugouSimulation { public string Edt; public string Sid; public string Key; }`
  - `internal static class KugouRisk`
  - `public static KugouSimulation GenerateSimulate(string mid, string userId, string dfid, string webglHash, Func<double> random = null, long? timestampMs = null)` — `random` returns [0,1) like `Math.Random`; null → `Random.Shared` (net48 has no `Random.Shared`; use a static `Random` with lock); `timestampMs` null → `DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()`.
  - `public static string GenerateEdtData(int startX, int startY, int endX, int endY, int mousePoints, Func<double> random, long sentinel)`

- [ ] **Step 1: Write failing Verify assertions**

```csharp
static void CheckKugouRisk(Assembly asm)
{
    Type r = asm.GetType("Hd2Qd.HD2Music.KugouRisk", false);
    if (r == null) { Fail("KugouRisk is missing"); return; }
    var sim = r.GetMethod("GenerateSimulate", BindingFlags.Public | BindingFlags.Static);
    // constant random 0.5 and fixed timestamp 1700000000000 → pinned from upstream JS
    Func<double> half = () => 0.5;
    object result = sim.Invoke(null, new object[] { "123", "0", "abc", "999", half, (long?)1700000000000L });
    string key = (string)result.GetType().GetField("Key").GetValue(result);
    string edt = (string)result.GetType().GetField("Edt").GetValue(result);
    string sid = (string)result.GetType().GetField("Sid").GetValue(result);
    if (key != "daccf4319f2b849c") { Fail("kugou simulate key with constant random: " + key); return; }
    // decrypt edt with key + IV "kugousecurity123" and compare to the upstream golden plaintext
    string plain;
    using (var aes = new System.Security.Cryptography.AesCryptoServiceProvider())
    {
        aes.Key = Encoding.ASCII.GetBytes(key);
        aes.IV = Encoding.ASCII.GetBytes("kugousecurity123");
        aes.Mode = System.Security.Cryptography.CipherMode.CBC;
        aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
        byte[] ct = Convert.FromBase64String(edt);
        using (var dec = aes.CreateDecryptor())
            plain = Encoding.UTF8.GetString(dec.TransformFinalBlock(ct, 0, ct.Length));
    }
    if (plain.Length != 2171
        || System.Security.Cryptography.SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(plain)).Aggregate("", (s, b) => s + b.ToString("x2")) != "a66efa00f0c779663540aa89c01f83594d5264241a2193ed09b110eef2315e55"
        || !plain.StartsWith("mid=123;userid=0;dfid=abc;webgl=999;webdriver=0;ts=1700000000000;data=5,0,0:5,4294967285,0:5,0,0:5,4294967285,0:6,13,0,750,500:", StringComparison.Ordinal)
        || !plain.EndsWith(":3,2487,1,600,115:3,4294967285,1,600,115:3,2505,1,600,115:3,4294967285,1,600,115", StringComparison.Ordinal))
    { Fail("kugou simulate plaintext mismatch: len=" + plain.Length + " head=" + plain.Substring(0, Math.Min(120, plain.Length))); return; }
    if (sid != "ihS9NDsdE63XXUCGZ4ay5vIOF1TD240tdfEl4LQfCBDyjo2AM2JZSMDJh7NniZGrtAeN1r+l+3Y9tMw8a0s+tIoJXRTRc8woGLbRcKEDjL4KzakAW4p7/NbNyUHVNqDq4Ta3XuWmc4wEf2hXk0ZYxCUFyxbJCFYKcTXenpxYZHDkqRTjyqBwdcCKvQmtXXdBEEdpI7Yud3La+zXMUcOsuyDPDinAbxDuZSwyZWQvXJ7tvkBQYf8iTRA9B2Jre080WsySXNdNVw3yQsJGQUM59WfOPx5PTaAXEu8/JZfph3SmQ0Z1PWLDR4ZVh8Qp91DTtmMMTat2WRgiqjd2dXfNLg==") { Fail("kugou simulate sid mismatch"); return; }
    if (edt.Length != 2904 || System.Security.Cryptography.SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(edt)).Aggregate("", (s, b) => s + b.ToString("x2")) != "ed85ff2bfd56eed2f83e7742fe16ed3cd0be6fd33019c8d7444c2e29d2fd9a2c") { Fail("kugou simulate edt mismatch"); return; }
    // second run with the same constant random must be identical; default call must produce shaped output
    object result2 = sim.Invoke(null, new object[] { "123", "0", "abc", "999", half, (long?)1700000000000L });
    if ((string)result2.GetType().GetField("Edt").GetValue(result2) != edt) { Fail("kugou simulate not deterministic"); return; }
    object live = sim.Invoke(null, new object[] { "1", "", "", "", null, null });
    string liveEdt = (string)live.GetType().GetField("Edt").GetValue(live);
    string liveSid = (string)live.GetType().GetField("Sid").GetValue(live);
    if (Convert.FromBase64String(liveEdt).Length % 16 != 0 || Convert.FromBase64String(liveSid).Length != 256) { Fail("kugou simulate default output shape"); return; }
    Pass("kugou risk simulate matches pinned EDT/SID vectors and default shape");
}
```

- [ ] **Step 2: Run Verify to confirm failure** — `cmd /c build.bat` → `KugouRisk is missing`.

- [ ] **Step 3: Implement `src/KugouRisk.cs`**

- `GenerateEdtData(startX, startY, endX, endY, mousePoints, random, sentinel)`:
  - local `Ri(min,max) = (int)Math.Floor(random() * (max - min + 1)) + min` (matches JS `Math.floor(Math.random() * (max - min + 1)) + min`).
  - entries list; `ts = 0`, `ei = 0`; push `f5(0,0)`, `fs5(0)`, `f5(0,0)`, `fs5(0)`; `ts += Ri(5,20)`; push `f6(ts,ei,750,500)`, `fs6(ei,750,500)`; `ei++`.
  - 3 times: `ts += Ri(80,600)`; push `f5(ts,ei)`, `fs5(ei)`; `ei++`.
  - bezier control points: `c1x = sx + (ex - sx) * 0.3 + Ri(-80,80)`, `c1y = sy + (ey - sy) * 0.2 + Ri(-60,60)`, `c2x = sx + (ex - sx) * 0.7 + Ri(-60,60)`, `c2y = sy + (ey - sy) * 0.8 + Ri(-40,40)`.
  - for `i = 0..n`: `t = i / (double)n`, `u = 1 - t`; `x = u*u*u*sx + 3*u*u*t*c1x + 3*u*t*t*c2x + t*t*t*ex`; y analogous; `jitter = Math.Max(0.5, 3 - t * 2.5)`; `px = x + (random() - 0.5) * jitter`, `py = y + (random() - 0.5) * jitter`; `ts += Ri(8,50)`; `xi = (int)Math.Round(px)` (JS `Math.round` = floor(x+0.5); use `(int)Math.Floor(px + 0.5)`), `yi = (int)Math.Floor(py + 0.5)`; push `f3(ts,si,xi,yi)`, `fs3(si,xi,yi)`; if `i > 0 && i % 12 == 0` { `ts += Ri(20,60)`; push `f5(ts,ei)`, `fs5(ei)`; `ei++`; } `si = (si + 1) % 2`.
  - final: `ts += Ri(5,30)`; `ex2 = (int)Math.Floor(endX + Ri(-5,5) + 0.5)` (JS `Math.round(endX + ri(-5,5))`), same `ey2`; push `f3(ts,1,ex2,ey2)`, `fs3(1,(int)Math.Floor(endX+0.5),(int)Math.Floor(endY+0.5))`.
  - format helpers `f3="3,t,i,x,y"`, `f5="5,t,i"`, `f6="6,t,i,x,y"`, `fs3="3,SENTINEL,i,x,y"`, `fs5="5,SENTINEL,i"`, `fs6="6,SENTINEL,i,x,y"`; join with `":"`.
  - Note the final sentinel uses rounded `endX/endY` (not the jittered values) — matches upstream `fs3(1, Math.round(endX), Math.round(endY))`.
- `GenerateSimulate`: `SENTINEL = 0xffffffff - (int)Math.Floor(random() * 20)`; `key = KugouCrypto.Md5Hex(KugouCrypto.RandomString(16)).Substring(0, 16)`; `points = Ri(30,60)`, `startX = Ri(200,600)`, `startY = Ri(200,500)`, `endX = Ri(500,700)`, `endY = Ri(80,150)`; `data = GenerateEdtData(...)`; `plain = $"mid={mid ?? "0"};userid={userId ?? "0"};dfid={dfid ?? "0"};webgl={webgl ?? KugouCrypto.GenerateWebGlHash()};webdriver=0;ts={tsMs};data={data}"` (null/empty → `"0"`; note `KugouCrypto.RandomString` uses RNG not the injected `random`, so the constant-random test key is `MD5("IIIIIIIIIIIIIIII")[0..16]` only if RandomString honors the seam — **must** route `RandomString` through the injected `random` for the deterministic seam: add internal overload `KugouCrypto.RandomString(int len, Func<double> random)` using `alphabet[(int)Math.Floor(35 * random())]` when supplied, and `GenerateSimulate` uses it; `GenerateWebGlHash` default only when webgl empty); `Edt = base64(AES-128-CBC-PKCS7(UTF8(plain), UTF8(key), UTF8("kugousecurity123")))`; `Sid = KugouCrypto.RsaOaepSha256Base64(UTF8(key), null)`.

- [ ] **Step 4: Run Verify to confirm pass** — `cmd /c build.bat` all green.

- [ ] **Step 5: Commit**

```bash
git add src/KugouRisk.cs src/KugouCrypto.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: port Kugou behavior fingerprint (EDT/SID) generator"
```

---

### Task 4: `KugouDevice` — identity + per-platform slots

**Files:**
- Create: `src/KugouDevice.cs`
- Modify: `src/HD2QD.HD2Music.csproj` (add `<Compile Include="KugouDevice.cs" />`)
- Test: `tests/Verify.cs` (add `CheckKugouDevice(asm)`; register in `Main` + gate `"kugou device"`)

**Interfaces:**
- Produces:
  - `public sealed class KugouCredentialSlot { public string Token = ""; public string UserId = ""; public string T1 = ""; public string Dfid = ""; public string Auth = ""; }`
  - `public sealed class KugouDevice { public string Dev; public string Uuid; public string Mac; public string Mid; public string Webgl; public KugouCredentialSlot Official; public KugouCredentialSlot Lite; public KugouCredentialSlot Slot(bool lite); public static KugouDevice LoadOrCreate(string path); public void Save(string path); }`
  - Persisted JSON (via `Util.Serialize`/`Util.Parse`): `{"version":1,"dev":...,"uuid":...,"mac":...,"mid":...,"webgl":...,"dfid":...,"auth":...,"official":{"token":...,"userId":...,"t1":...,"dfid":...,"auth":...},"lite":{...}}`; top-level `dfid/auth` mirror the official slot for readability; `LoadOrCreate` reads legacy top-level `dfid/auth/token/userId/t1` into `Official` when `official` missing.

- [ ] **Step 1: Write failing Verify assertions**

```csharp
static void CheckKugouDevice(Assembly asm)
{
    Type dt = asm.GetType("Hd2Qd.HD2Music.KugouDevice", false);
    if (dt == null) { Fail("KugouDevice is missing"); return; }
    string tmp = Path.Combine(Path.GetTempPath(), "hd2music-kg-device-" + Guid.NewGuid().ToString("N") + ".json");
    try
    {
        object d1 = dt.GetMethod("LoadOrCreate", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { tmp });
        string uuid = (string)dt.GetField("Uuid").GetValue(d1);
        string mid = (string)dt.GetField("Mid").GetValue(d1);
        if (!File.Exists(tmp)) { Fail("KugouDevice did not write file"); return; }
        if (mid != (string)asm.GetType("Hd2Qd.HD2Music.KugouCrypto").GetMethod("CalculateMid", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { uuid })) { Fail("KugouDevice mid not derived from uuid"); return; }
        object d2 = dt.GetMethod("LoadOrCreate", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { tmp });
        if ((string)dt.GetField("Mid").GetValue(d2) != mid || (string)dt.GetField("Dev").GetValue(d2) != (string)dt.GetField("Dev").GetValue(d1)) { Fail("KugouDevice reload changed identity"); return; }
        // slots independent
        object slotStd = dt.GetMethod("Slot", BindingFlags.Public | BindingFlags.Instance).Invoke(d2, new object[] { false });
        object slotLite = dt.GetMethod("Slot", BindingFlags.Public | BindingFlags.Instance).Invoke(d2, new object[] { true });
        if (ReferenceEquals(slotStd, slotLite)) { Fail("KugouDevice platform slots must be distinct"); return; }
        Pass("kugou device identity persists and derives mid from uuid");
    }
    finally { try { File.Delete(tmp); } catch { } }
}
```

- [ ] **Step 2: Run Verify to confirm failure** — `cmd /c build.bat` → `KugouDevice is missing`.

- [ ] **Step 3: Implement `src/KugouDevice.cs`**

- `LoadOrCreate(path)`: if file exists try parse; missing/unparsable → new device: `Uuid = KugouCrypto.GenerateGuid()`, `Mid = KugouCrypto.CalculateMid(Uuid)`, `Dev = KugouCrypto.RandomString(10).ToUpperInvariant()`, `Mac = "02:00:00:00:00:00"`, `Webgl = KugouCrypto.GenerateWebGlHash()`, both slots empty; save; return. Partial file: keep valid fields, regenerate missing `Uuid`/`Mid`/`Dev`/`Mac`/`Webgl`; ensure both slots non-null; when `official` absent but top-level `dfid/auth/token/userId/t1` present copy them into `Official`.
- `Save(path)`: build dictionary `version=1`, identity fields, `dfid/auth` = official slot's, `official` and `lite` sub-dictionaries with `token/userId/t1/dfid/auth`; `Util.AtomicWrite(path, Util.Serialize(dict))`.
- `Slot(bool lite)` returns `Lite` or `Official`.

- [ ] **Step 4: Run Verify to confirm pass** — `cmd /c build.bat` all green.

- [ ] **Step 5: Commit**

```bash
git add src/KugouDevice.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: add Kugou device identity with per-platform credential slots"
```

---

### Task 5: `KugouClient` — transport + SSA hook

**Files:**
- Create: `src/KugouClient.cs`
- Modify: `src/HD2QD.HD2Music.csproj` (add `<Compile Include="KugouClient.cs" />`)
- Test: `tests/Verify.cs` (add `CheckKugouClient(asm)`; register in `Main` + gate `"kugou client"`)

**Interfaces:**
- Produces:
  - `public sealed class KugouRequest { public string Url; public string Method = "GET"; public string Body; public byte[] BodyBytes; public Dictionary<string,string> Headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase); }`
  - `public sealed class KugouResponse { public int HttpStatus; public string RawText = ""; public byte[] RawBytes = new byte[0]; public Dictionary<string,object> Body; public Dictionary<string,string> Headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase); public string SsaCode = ""; public string Edt = ""; public string Sid = ""; public bool Ok; }`
  - `public sealed class KugouApiException : ApiException { public KugouResponse Response; public KugouApiException(string message, int? code, string body, KugouResponse response) : base(message, code, body) { Response = response; } }`
  - `public sealed class KugouClient`:
    - `public KugouClient(KugouDevice device = null, bool lite = false, string devicePath = null, Func<KugouRequest, KugouResponse> sender = null)`
    - `public KugouDevice Device { get; }`, `public bool Lite { get; }`, `public string DevicePath { get; }`
    - `internal KugouRequest BuildRequest(string baseUrl, string path, string method, Dictionary<string, object> query, object data, string encryptType, string xRouter, Dictionary<string,string> extraHeaders, bool encryptKey, bool notSign, bool clearDefaultParams, out Dictionary<string,object> signedParams)`
    - `public KugouResponse Send(KugouRequest request, string pathForError = "")` (applies JSON parse/SSA/throw)
    - internal `static KugouResponse DefaultSender(KugouRequest request)` (HttpWebRequest)

- [ ] **Step 1: Write failing Verify assertions**

```csharp
static Delegate MakeKugouSender(Assembly asm, Func<object, object> handler)
{
    Type reqT = asm.GetType("Hd2Qd.HD2Music.KugouRequest");
    Type respT = asm.GetType("Hd2Qd.HD2Music.KugouResponse");
    var delType = typeof(Func<,>).MakeGenericType(reqT, respT);
    var param = System.Linq.Expressions.Expression.Parameter(reqT, "r");
    var call = System.Linq.Expressions.Expression.Call(
        System.Linq.Expressions.Expression.Constant(handler),
        typeof(Func<object, object>).GetMethod("Invoke"),
        System.Linq.Expressions.Expression.Convert(param, typeof(object)));
    return System.Linq.Expressions.Expression.Lambda(delType,
        System.Linq.Expressions.Expression.Convert(call, respT), param).Compile();
}

static void CheckKugouClient(Assembly asm)
{
    Type ct = asm.GetType("Hd2Qd.HD2Music.KugouClient", false);
    if (ct == null) { Fail("KugouClient is missing"); return; }
    string tmp = Path.Combine(Path.GetTempPath(), "hd2music-kg-client-" + Guid.NewGuid().ToString("N") + ".json");
    try
    {
        var sent = new List<object>();
        // recording sender: returns success JSON; first call returns ssa-code header
        Delegate sender = MakeKugouSender(asm, req =>
        {
            sent.Add(req);
            Type rt = asm.GetType("Hd2Qd.HD2Music.KugouResponse");
            object resp = Activator.CreateInstance(rt);
            rt.GetField("HttpStatus").SetValue(resp, 200);
            rt.GetField("Ok").SetValue(resp, true);
            rt.GetField("RawText").SetValue(resp, "{\"status\":1,\"data\":{\"auth\":\"A1\"}}");
            var body = new Dictionary<string, object> { { "status", 1 }, { "data", new Dictionary<string, object> { { "auth", "A1" } } } };
            rt.GetField("Body").SetValue(resp, body);
            var h = (Dictionary<string, string>)rt.GetField("Headers").GetValue(resp);
            if (sent.Count == 1) h["ssa-code"] = "gz_tx_event_x";
            return resp;
        });
        // Create client with fixed device
        Type dt = asm.GetType("Hd2Qd.HD2Music.KugouDevice");
        object dev = dt.GetMethod("LoadOrCreate", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { tmp });
        var ctor = ct.GetConstructors()[0];
        object client = ctor.Invoke(new object[] { dev, false, tmp, sender });
        // Build a request through the internal seam
        MethodInfo build = ct.GetMethod("BuildRequest", BindingFlags.NonPublic | BindingFlags.Instance);
        var query = new Dictionary<string, object> { { "module_id", 51 } };
        object[] args = new object[] { "https://gateway.kugou.com", "/v1/user_verify", "GET", query, null, "android", "trackercdngz.kugou.com", null, false, false, false, null };
        object req = build.Invoke(client, args);
        string url = (string)req.GetType().GetField("Url").GetValue(req);
        if (!url.StartsWith("https://gateway.kugou.com/v1/user_verify?", StringComparison.Ordinal)) { Fail("kugou url/base wrong: " + url); return; }
        var hh = (Dictionary<string, string>)req.GetType().GetField("Headers").GetValue(req);
        string router = hh.ContainsKey("x-router") ? hh["x-router"] : "";
        if (router != "trackercdngz.kugou.com") { Fail("kugou x-router header missing"); return; }
        if (!url.Contains("appid=1005") || !url.Contains("clientver=20489") || !url.Contains("uuid=-") || !url.Contains("dfid=-") || !url.Contains("signature=") || url.Contains("userid=") || url.Contains("token=")) { Fail("kugou default params wrong: " + url); return; }
        var signed = (Dictionary<string, object>)args[11];
        var unsigned = new Dictionary<string, object>(signed);
        unsigned.Remove("signature");
        string expectedSig = (string)asm.GetType("Hd2Qd.HD2Music.KugouCrypto").GetMethod("SignatureAndroid", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { unsigned, "", false });
        if (!url.Contains("signature=" + expectedSig)) { Fail("kugou signature does not match signed params"); return; }
        // Send via injected sender → SSA attach
        MethodInfo send = ct.GetMethod("Send", BindingFlags.Public | BindingFlags.Instance);
        object respObj = send.Invoke(client, new object[] { req, "/v1/user_verify" });
        // first call with ssa-code header must have generated edt/sid/ssaCode on response
        string ssa = (string)respObj.GetType().GetField("SsaCode").GetValue(respObj);
        string edt = (string)respObj.GetType().GetField("Edt").GetValue(respObj);
        string sid = (string)respObj.GetType().GetField("Sid").GetValue(respObj);
        if (ssa != "gz_tx_event_x" || string.IsNullOrEmpty(edt) || string.IsNullOrEmpty(sid)) { Fail("kugou SSA attach missing: ssa=" + ssa); return; }
        var respBody = (Dictionary<string, object>)respObj.GetType().GetField("Body").GetValue(respObj);
        if (!respBody.ContainsKey("edt") || !respBody.ContainsKey("sid") || !respBody.ContainsKey("ssaCode")) { Fail("kugou SSA attach not in body"); return; }
        // failure with status 0 + error_code 20028 must throw KugouApiException carrying Response
        Delegate failSender = MakeKugouSender(asm, rq =>
        {
            Type rt2 = asm.GetType("Hd2Qd.HD2Music.KugouResponse");
            object r2 = Activator.CreateInstance(rt2);
            rt2.GetField("HttpStatus").SetValue(r2, 200);
            rt2.GetField("Ok").SetValue(r2, false);
            rt2.GetField("RawText").SetValue(r2, "{\"status\":0,\"error_code\":20028,\"error\":\"need verify\"}");
            rt2.GetField("Body").SetValue(r2, new Dictionary<string, object> { { "status", 0 }, { "error_code", 20028 } });
            ((Dictionary<string, string>)rt2.GetField("Headers").GetValue(r2))["ssa-code"] = "evt1";
            return r2;
        });
        object client2 = ctor.Invoke(new object[] { dev, false, tmp, failSender });
        bool threw = false;
        try { send.Invoke(client2, new object[] { req, "/v1/user_verify" }); }
        catch (TargetInvocationException tie)
        {
            threw = tie.InnerException != null && tie.InnerException.GetType().Name == "KugouApiException";
            if (threw)
            {
                object fr = tie.InnerException.GetType().GetField("Response").GetValue(tie.InnerException);
                if (fr == null || (string)fr.GetType().GetField("SsaCode").GetValue(fr) != "evt1") { Fail("kugou failure exception lost Response/SsaCode"); return; }
            }
        }
        if (!threw) { Fail("kugou failure did not throw KugouApiException"); return; }
        Pass("kugou client builds signed requests, attaches SSA, and throws typed failure with Response");
    }
    finally { try { File.Delete(tmp); } catch { } }
}
```

- [ ] **Step 2: Run Verify to confirm failure** — `cmd /c build.bat` → `KugouClient is missing`.

- [ ] **Step 3: Implement `src/KugouClient.cs` (transport part)**

- `BuildRequest`:
  - defaults (unless `clearDefaultParams`): `dfid = Slot(lite).Dfid` or `"-"`; `mid = Device.Mid`; `uuid = "-"`; `appid = lite ? "3116" : "1005"`; `clientver = lite ? "11440" : "20489"`; `clienttime = epochSeconds.ToString(InvariantCulture)`; if `Slot.UserId` non-empty add `userid`; if `Slot.Token` non-empty add `token`. Merge caller `query` on top (caller wins).
  - headers: `dfid`, `clienttime`, `mid`, `kg-rc: 1`, `kg-thash: 5d816a0`, `kg-rec: 1`, `kg-rf: B9EDA08A64250DEFFBCADDEE00F8F25F`, `User-Agent: Android15-1070-11083-46-0-DiscoveryDRADProtocol-wifi`; add `x-router` if non-empty; merge `extraHeaders`; **do not** add `Referer` or `Cookie`.
  - if `encryptKey`: `params["key"] = KugouCrypto.SignKey(Format(params["hash"]), Format(params["mid"]), params.ContainsKey("userid") ? params["userid"] : "0", Format(params["appid"]), lite)` (params must contain hash/mid/appid; use `params["hash"]` etc.).
  - body string: `data == null ? null : data is string s ? s : Util.Serialize(data)`; for GET body = null.
  - if `!notSign && !params.ContainsKey("signature")`: `signature = encryptType switch { "web" => SignatureWeb(params, body ?? ""), "register" => SignatureRegister(params), _ => SignatureAndroid(params, body ?? "", lite) }`.
  - query string: convert params to `Dictionary<string,string>` with `HttpJson.FormValue(v)` then `HttpJson.Query(...)`; URL = `baseUrl.TrimEnd('/') + path + query`.
  - `signedParams = params` out for tests.
- `Send(request, pathForError)`:
  - `KugouResponse resp = _sender(request);`
  - Parse JSON from `resp.RawText` if non-empty (`try Util.Obj(Util.Parse(...)) catch`); set `resp.Body`.
  - SSA: header `ssa-code` (case-insensitive) → `resp.SsaCode`; if non-empty → `sim = KugouRisk.GenerateSimulate(Device.Mid, Slot.UserId or "0", Slot.Dfid or "0", Device.Webgl)`, set `resp.Edt/Sid`, attach `edt/sid/ssaCode` to `resp.Body` if `resp.Body != null` (and also to a fresh dictionary if body null? upstream attaches to answer.body; only when parsed dict exists).
  - `Ok = resp.HttpStatus >= 200 && resp.HttpStatus < 300 && resp.Body != null && !(status==0) && !(error_code exists && error_code != 0)`.
  - If `Ok` return resp. Else throw `KugouApiException("kugou " + pathForError + " failed", code, resp.RawText, resp)` where `code` = `error_code` if present/nonzero else `status` if numeric else null.
  - Parse `status` via `Util.Long(body, "status", 1)` (missing → 1) and `error_code` via `Util.Long(body, "error_code", 0)`.
- `DefaultSender`: `HttpWebRequest` like `HttpJson.Send` without Referer/cookies: proxy via `HttpProxyHelper.TryGet`, UA from `request.Headers["User-Agent"]`, `Accept: application/json, text/plain, */*`, timeout 8 s, gzip/deflate, method, body bytes (`BodyBytes` or UTF8 `Body`), headers copied (`request.Headers` excluding restricted? `x-router`, `dfid`, `clienttime`, `mid`, `kg-*` all custom), `AutomaticDecompression`, read response bytes with 16 MiB cap into `RawBytes`, `RawText = Encoding.UTF8.GetString(RawBytes)`, `HttpStatus`, `Headers` from response headers. On `WebException` with response, still read bytes/status/headers; else rethrow as `ApiException("network error for " + url + ": " + ex.Message)`. No automatic cookies.

- [ ] **Step 4: Run Verify to confirm pass** — `cmd /c build.bat` all green.

- [ ] **Step 5: Commit**

```bash
git add src/KugouClient.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: add Kugou gateway client with signing, SSA hook and typed failures"
```

---

### Task 6: `KugouClient` — risk/verify/auth endpoints

**Files:**
- Modify: `src/KugouClient.cs`
- Test: `tests/Verify.cs` (extend `CheckKugouClient`)

**Interfaces:**
- Produces on `KugouClient`:
  - `public Dictionary<string, object> RegisterDev(string userId = null, string token = null)`
  - `public Dictionary<string, object> GetVerifyInfo(string eventId)`
  - `public Dictionary<string, object> VerifyUserInfo(string eventId, int vType, string verifyCode, string sid, string edt)`
  - `public Dictionary<string, object> SideDt(string eventId, int vType, string verifyCode, string sid = null, string edt = null)`
  - `public Dictionary<string, object> CaptchaSent(string mobile)`
  - `public Dictionary<string, object> UserVerify()`
  - `public Dictionary<string, object> SongAuth(string hash, long albumAudioId, string auth)`
  - `public Dictionary<string, object> SongUrlAuth(string hash, long albumAudioId, string auth, long openTime, string quality = "128")`
  - `public Dictionary<string, object> SongUrlAuthMerge(string hash, long albumAudioId, string auth, string quality = "128")`
  - `public Dictionary<string, object> SongUrlNew(string hash, long albumAudioId, bool freePart = false, string vipToken = "", int vipType = 0, string token = "")`

- [ ] **Step 1: Write failing Verify assertions (append to `CheckKugouClient` before `Pass(...)`)**

```csharp
// endpoint request shapes via recording sender that always returns {"status":1,"data":{}}
var rec = new List<object>();
Delegate okSender = MakeKugouSender(asm, rq =>
{
    rec.Add(rq);
    Type rt = asm.GetType("Hd2Qd.HD2Music.KugouResponse");
    object rp = Activator.CreateInstance(rt);
    rt.GetField("HttpStatus").SetValue(rp, 200);
    rt.GetField("Ok").SetValue(rp, true);
    rt.GetField("RawText").SetValue(rp, "{\"status\":1,\"data\":{}}");
    rt.GetField("Body").SetValue(rp, new Dictionary<string, object> { { "status", 1 }, { "data", new Dictionary<string, object>() } });
    return rp;
});
object ec = ctor.Invoke(new object[] { dev, false, tmp, okSender });
Func<string, object> call = n => ct.GetMethod(n, BindingFlags.Public | BindingFlags.Instance).Invoke(ec, new object[] { "evt1" });
call("GetVerifyInfo");
string gvUrl = (string)rec[0].GetType().GetField("Url").GetValue(rec[0]);
string gvBody = (string)rec[0].GetType().GetField("Body").GetValue(rec[0]);
if (!gvUrl.Contains("/verifyservice/v3/get_verify_info") || !gvBody.Contains("\"eventid\":\"evt1\"") || !gvBody.Contains("\"platid\":2") || !gvBody.Contains("\"rtype\":1") || !gvBody.Contains("\"wasm\":1")) { Fail("kugou get_verify_info request wrong: " + gvUrl + " " + gvBody); return; }
rec.Clear();
ct.GetMethod("SideDt", BindingFlags.Public | BindingFlags.Instance).Invoke(ec, new object[] { "evt1", 23, "code1", null, null });
string vUrl = (string)rec[0].GetType().GetField("Url").GetValue(rec[0]);
string vBody = (string)rec[0].GetType().GetField("Body").GetValue(rec[0]);
if (!vUrl.Contains("https://verifyservice.kugou.com/v4/verify_user_info") || !vUrl.Contains("clientver=11510") || !vBody.Contains("\"v_type\":23") || !vBody.Contains("\"verifycode\":\"code1\"") || !vBody.Contains("\"pk\":") || !vBody.Contains("\"params\":") || !vBody.Contains("\"sid\":") || !vBody.Contains("\"edt\":")) { Fail("kugou verify_user_info v23 request wrong: " + vUrl + " " + vBody); return; }
rec.Clear();
ct.GetMethod("SideDt", BindingFlags.Public | BindingFlags.Instance).Invoke(ec, new object[] { "evt1", 32, "sms1", null, null });
string b32 = (string)rec[0].GetType().GetField("Body").GetValue(rec[0]);
if (!b32.Contains("\"v_type\":32") || !b32.Contains("\"code\":\"sms1\"") || !b32.Contains("\"pk\":")) { Fail("kugou verify_user_info v32 request wrong: " + b32); return; }
rec.Clear();
ct.GetMethod("CaptchaSent", BindingFlags.Public | BindingFlags.Instance).Invoke(ec, new object[] { "13800000000" });
string cUrl = (string)rec[0].GetType().GetField("Url").GetValue(rec[0]);
string cBody = (string)rec[0].GetType().GetField("Body").GetValue(rec[0]);
if (!cUrl.StartsWith("http://login.user.kugou.com/v7/send_mobile_code") || !cBody.Contains("\"businessid\":5") || !cBody.Contains("\"mobile\":\"13800000000\"") || !cBody.Contains("\"plat\":3")) { Fail("kugou captcha_sent request wrong: " + cUrl + " " + cBody); return; }
rec.Clear();
ct.GetMethod("UserVerify", BindingFlags.Public | BindingFlags.Instance).Invoke(ec, null);
string uvUrl = (string)rec[0].GetType().GetField("Url").GetValue(rec[0]);
string uvRouter = ((Dictionary<string,string>)rec[0].GetType().GetField("Headers").GetValue(rec[0]))["x-router"];
if (!uvUrl.Contains("/v1/user_verify?") || !uvUrl.Contains("module_id=51") || uvRouter != "trackercdngz.kugou.com") { Fail("kugou user_verify request wrong: " + uvUrl); return; }
rec.Clear();
ct.GetMethod("SongAuth", BindingFlags.Public | BindingFlags.Instance).Invoke(ec, new object[] { "HASH1", 42L, "AUTH1" });
string saUrl = (string)rec[0].GetType().GetField("Url").GetValue(rec[0]);
if (!saUrl.Contains("/v1/authorization?") || !saUrl.Contains("module_id=51") || !saUrl.Contains("clientver=11561") || !saUrl.Contains("hash=HASH1") || !saUrl.Contains("album_audio_id=42")) { Fail("kugou song_auth request wrong: " + saUrl); return; }
rec.Clear();
ct.GetMethod("SongUrlAuth", BindingFlags.Public | BindingFlags.Instance).Invoke(ec, new object[] { "HASH1", 42L, "AUTH1", 123L, "320" });
string suaUrl = (string)rec[0].GetType().GetField("Url").GetValue(rec[0]);
if (!suaUrl.Contains("/tracker/v5/url?") || !suaUrl.Contains("need_ogg=1") || !suaUrl.Contains("module_id=51") || !suaUrl.Contains("clientver=11561") || !suaUrl.Contains("ssa_flag=is_fromtrack") || !suaUrl.Contains("quality=320") || !suaUrl.Contains("auth=AUTH1") || !suaUrl.Contains("open_time=123") || !suaUrl.Contains("key=") || suaUrl.Contains("signature=")) { Fail("kugou song_url_auth request wrong: " + suaUrl); return; }
rec.Clear();
ct.GetMethod("SongUrlNew", BindingFlags.Public | BindingFlags.Instance).Invoke(ec, new object[] { "HASH1", 42L, false, "", 0, "TOK1" });
string sunUrl = (string)rec[0].GetType().GetField("Url").GetValue(rec[0]);
string sunBody = (string)rec[0].GetType().GetField("Body").GetValue(rec[0]);
if (!sunUrl.StartsWith("http://gateway.kugou.com/v6/priv_url") || !sunBody.Contains("\"resource\":") || !sunBody.Contains("\"qualities\":[") || !sunBody.Contains("\"viper_tape\"") || !sunBody.Contains("\"tracker_param\":") || !sunBody.Contains("\"token\":\"TOK1\"")) { Fail("kugou song_url_new request wrong: " + sunUrl + " " + sunBody); return; }
```

- [ ] **Step 2: Run Verify to confirm failure** — `cmd /c build.bat` → missing method `GetVerifyInfo`.

- [ ] **Step 3: Implement the 10 endpoints**

Each builds params/body per upstream (`module/*.js`), calls `BuildRequest(...)` + `Send(...)`, returns `resp.Body`. Specifics:
- `RegisterDev`: `key6 = KugouCrypto.RandomString(6).ToLowerInvariant()`; `dataMap` per `register_dev.js` defaults (`availableRamSize=4983533568`, `availableRomSize=48114719`, `availableSDSize=48114717`, `basebandVer=""`, `batteryLevel=100`, `batteryStatus=3`, `brand="Redmi"`, `buildSerial="unknown"`, `device="marble"`, `imei=device.Uuid`, `imsi=""`, `manufacturer="Xiaomi"`, `uuid=device.Uuid`, all sensors false/empty); `body = KugouCrypto.PlaylistAesEncryptB64(dataMap, key6)`; `p = KugouCrypto.RsaEncrypt2(new Dictionary<string,object>{{"aes",key6},{"uid",userId ?? Slot.UserId},{"token",token ?? Slot.Token}}, lite)`; query `{part=1, platid=1, p}`; base `https://userservice.kugou.com`, path `/risk/v3/r_register_dev`, POST, android; send raw via `Send`? Response is encrypted base64 text not JSON → `Send` would throw on parse/status. Use the injected sender directly: `KugouResponse r = _sender(BuildRequest(...));` then decrypt `r.RawText.Trim()` (base64) with `PlaylistAesDecryptB64(text, key6)` → parse JSON; if `status==1 && data.dfid` set `Slot.Dfid = dfid; Device.Save(DevicePath)`; return parsed dict. (Also tolerate response already plain JSON: if `RawText` starts `{` parse directly.)
- `GetVerifyInfo`: gateway `POST /verifyservice/v3/get_verify_info`, body `{eventid, userid: Slot.UserId or "0", platid: 2, rtype: 1, wasm: 1, i: "", sid: "", edt: ""}` (userid as number when parseable: use `long.TryParse ? (object)n : "0"`), android.
- `VerifyUserInfo`: base `https://verifyservice.kugou.com`, path `/v4/verify_user_info`, query `{clientver: 11510}`, POST body `{eventid, userid, platid: 2, v_type, wasm: 1, i: "", sid: Uri.UnescapeDataString(sid ?? ""), edt: Uri.UnescapeDataString(edt ?? "")}`; if `v_type == 23`: `enc = KugouCrypto.CryptoAesEncrypt(new Dictionary<string,object>())` returning `(hex, key)` — add `CryptoAesEncryptWithRandom(object data, string key = null)` returning both; `verifycode = Uri.UnescapeDataString(verifyCode ?? "")`, `pk = KugouCrypto.CryptoRsaEncrypt(new Dictionary<string,object>{{"key", enc.key}}, lite)`, `params = enc.hex`; if `v_type == 32`: `enc = CryptoAesEncrypt(new Dictionary<string,object>{{"code", verifyCode ?? ""}})`, `code = Uri.UnescapeDataString(verifyCode ?? "")`, `pk`, `params`; android.
- `SideDt`: `userId = Slot.UserId or "0"`, `dfid = Slot.Dfid or "0"`; if `sid` or `edt` null → `sim = KugouRisk.GenerateSimulate(Device.Mid, userId, dfid, Device.Webgl)`; `sid ??= sim.Sid`, `edt ??= sim.Edt`; return `VerifyUserInfo(...)`.
- `CaptchaSent`: base `http://login.user.kugou.com`, path `/v7/send_mobile_code`, POST `{businessid: 5, mobile, plat: 3}`, android, default params **only mid?** upstream passes `cookie: {mid: KUGOU_API_MID}` and request.js still adds default params/headers (`clearDefaultParams` not set) — so normal defaults apply; android.
- `UserVerify`: base `https://gateway.kugou.com` (upstream `http://gateway.kugou.com`; use https per other modules? upstream literal is `http://gateway.kugou.com` — keep upstream `http://` for `user_verify`/`song_auth`/`song_url_new`, https for others), path `/v1/user_verify`, query `{module_id: 51}`, x-router `trackercdngz.kugou.com`, GET, android; on success `data.auth` → `Slot.Auth = auth; Device.Save(DevicePath)`.
- `SongAuth`: base `http://gateway.kugou.com/`, path `/v1/authorization`, query `{authorization: auth ?? "", module_id: 51, album_audio_id: albumAudioId, clientver: 11561, hash: hash.ToLowerInvariant()}`, x-router `trackercdngz.kugou.com`, GET, android.
- `SongUrlAuth`: base `https://gateway.kugou.com`, path `/tracker/v5/url`, GET, query per `song_url_auth.js`: `album_id: 0`, `area_code: 1`, `module: ""`, `hash: lower`, `need_m: 0`, `ssa_flag: "is_fromtrack"`, `version: 11430`, `open_time`, `ptype: 0`, `need_ogg: 1`, `page_id: lite ? 967177915 : 151369488`, `auth`, `mtype: 0`, `quality`, `album_audio_id`, `behavior: "play"`, `pid: lite ? 411 : 2`, `module_id: 51`, `cmd: 26`, `ppage_id: lite ? "356753938,823673182,967485191" : "463467626,350369493,788954147"`, `clientver: 11561`, `pidversion: 3001`, `cdnBackup: 1`; `encryptKey: true`, `notSign: true`; cookie dfid = random 24-char uppercase (`KugouCrypto.RandomString(24)`) merged under device dfid → since we don't send Cookie header, the upstream `cookie: {dfid: random24, ...params.cookie}` affects default `dfid` param: `params.cookie` has device dfid (from default params) overriding random; default params already set `dfid`, so nothing extra.
- `SongUrlAuthMerge`: `authResp = SongAuth(hash, albumAudioId, auth)`; `data = Util.Obj(authResp["data"])`; `authVal = Util.Str(data, "auth")`, `openTime = Util.Long(data, "open_time")`; if both empty/0 → throw `ApiException("kugou song_auth returned no auth/open_time")`; return `SongUrlAuth(hash, albumAudioId, authVal, openTime, quality)`.
- `SongUrlNew`: base `http://gateway.kugou.com`, path `/v6/priv_url`, POST, x-router `tracker.kugou.com`, android; body `{area_code: "1", behavior: "play", qualities: ["128","320","flac","high","multitrack","viper_atmos","viper_tape","viper_clear","super"], resource: {album_audio_id, collect_list_id: "3", collect_time: ms, hash, id: 0, page_id: 1, type: "audio"}, token, tracker_param: {all_m: 1, auth: "", is_free_part: freePart ? 1 : 0, key: Md5Hex(hash + "185672dd44712f60bb1736df5a377e82" + AppIdStd? ...)}}` — upstream uses `appid` imported from util (platform-selected!) and `KUGOU_API_MID` and `userid`: `cryptoMd5(`${params.hash}185672dd44712f60bb1736df5a377e82${appid}${params?.cookie?.KUGOU_API_MID}${userid}`)` where `appid` is the platform-selected appid; `tracker_param` also `module_id: 0, need_climax: 1, need_xcdn: 1, open_time: "", pid: "411", pidversion: "3001", priv_vip_type: "6", viptoken: vipToken`; `userid: userId`, `vip: vipType`; `token: token or Slot.Token`.

- [ ] **Step 4: Run Verify to confirm pass** — `cmd /c build.bat` all green.

- [ ] **Step 5: Commit**

```bash
git add src/KugouClient.cs tests/Verify.cs
git commit -m "feat: port Kugou risk verification and auth endpoints"
```

---

### Task 7: Final verification + notices

**Files:**
- Modify: `THIRD-PARTY-NOTICES.md` (add MIT attribution for KuGouMusicApi@43136d7)
- Verify: full build

- [ ] **Step 1: Add attribution**

Append to `THIRD-PARTY-NOTICES.md`:

```markdown
`src/KugouCrypto.cs`, `src/KugouRisk.cs`, `src/KugouClient.cs` and `src/KugouDevice.cs`
port protocol constants and algorithms from KuGouMusicApi v1.6.3
(https://github.com/MakcRe/KuGouMusicApi, commit 43136d7), MIT License,
Copyright (c) 2023 MakcRe. No source files are copied verbatim; the MIT License text
above applies.
```

- [ ] **Step 2: Full build + Verify**

Run: `cmd /c build.bat`
Expected: Release build succeeds, `Verify.exe` prints all `ok` lines including `kugou crypto ...`, `kugou risk ...`, `kugou device ...`, `kugou client ...` and exits 0.

- [ ] **Step 3: Confirm working tree scope**

Run: `git status --short`
Expected: only `src/Kugou*.cs`, `src/HD2QD.HD2Music.csproj`, `tests/Verify.cs`, `THIRD-PARTY-NOTICES.md`, plus pre-existing unrelated (`docs/release-notes/v2.8.5.md`, `docs/research/`, `docs/superpowers/specs/2026-12-17-kugou-risk-port-design.md`, `docs/superpowers/plans/2026-12-17-kugou-risk-port.md`).

- [ ] **Step 4: Commit**

```bash
git add THIRD-PARTY-NOTICES.md
git commit -m "docs: attribute KuGouMusicApi MIT source in third-party notices"
```

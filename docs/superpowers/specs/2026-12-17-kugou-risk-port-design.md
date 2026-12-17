# Kugou Risk-Bypass Port Design Spec (Approach A)

Date: 2026-12-17
Branch: `feat/kugou-risk-port`

## Goal

Port the complete risk-control bypass functionality of `MakcRe/KuGouMusicApi@43136d7` (v1.6.3, MIT) into the C# WPF plugin as a minimal Kugou request layer plus all risk/verify/auth endpoints, with offline deterministic tests in `tests/Verify.cs`.

Source of truth for every algorithm and constant: `/tmp/moekoe-research/kugoumusicapi` at commit `43136d7` (the commit MoeKoeMusic pins at `package.json:58`). `MoeKoeMusic@51a00fd` (GPL-2.0-only) is used only to confirm call order (e.g. `RiskVerifyModal.vue` calling `/get/verify/info` then `/sidedt`); no MoeKoeMusic code is copied.

## Decisions made with the user

1. Approach A was picked on 2026-12-17: build the minimal Kugou request layer (public params, headers, signing, device identity, SSA hook, response parsing) together with the full risk-bypass endpoint set, so the port can issue real requests immediately and later search/play/lyrics work can add methods to the same class.
2. `verifycode` is a caller-supplied input. `v_type == 23` produces it from the Tencent captcha (`TCaptcha.js`) inside a browser in MoeKoeMusic; kugoumusicapi only accepts the parameter. No browser, WebView or captcha UI is included in this change.
3. Standard (`official`) and concept (`lite`) Kugou platforms are both carried in the client (`lite` selects appid/clientver/salts/public key). Default is standard; the future caller decides from settings.
4. No Engine/UI wiring in this change. No visible text is added, so no `Lang/*.json` keys are required.

## Scope

**In scope (all of `kugoumusicapi`'s risk-bypass surface):**

| Upstream file | C# target |
|---|---|
| `util/generate_simulate.js` | `KugouRisk.GenerateSimulate` + `GenerateEdtData` (bezier mouse path, scroll/window/sentinel events, EDT AES-128-CBC, SID RSA-OAEP-SHA256) |
| `util/request.js:219-258` (SSA attach) + default params/headers/signing (`:87-180`) | `KugouClient.Send` + `KugouCrypto` signatures |
| `util/helper.js` (`signatureAndroidParams`, `signatureWebParams`, `signatureRegisterParams`, `signKey`, `signParamsKey`) | `KugouCrypto` static functions |
| `util/crypto.js` (`cryptoAesEncrypt/Decrypt`, `playlistAesEncrypt/Decrypt`, `cryptoRSAEncrypt`, `rsaEncrypt2`) | `KugouCrypto` |
| `util/util.js` (`randomString`, `calculateMid`, `generateWebGLHash`, `getGuid`) | `KugouCrypto` |
| `module/register_dev.js` | `KugouClient.RegisterDev` |
| `module/get_verify_info.js` | `KugouClient.GetVerifyInfo` |
| `module/sidedt.js` + `module/verify_user_info.js` | `KugouClient.SideDt` + `VerifyUserInfo` |
| `module/captcha_sent.js` | `KugouClient.CaptchaSent` |
| `module/user_verify.js` | `KugouClient.UserVerify` |
| `module/song_auth.js` | `KugouClient.SongAuth` |
| `module/song_url_auth.js` | `KugouClient.SongUrlAuth` |
| `module/song_url_auth_merge.js` | `KugouClient.SongUrlAuthMerge` |
| `module/song_url_new.js` | `KugouClient.SongUrlNew` |

**Non-goals:**

- No search / plain `/song/url` / privilege / lyrics / playlist / QR-login modules (later work).
- No `createCloudRequest` (cloudlist playlist encryption) and no `cryptoH5RsaEncryptHex` (youth/H5 endpoints) — not part of the risk flow.
- `X-Real-IP` / `X-Forwarded-For` headers from `request.js:106-110` are not ported (local client). `uuid='-'` quirk and `KugouRisk` `dfid` default `0` vs request `dfid` default `-` are intentional; see Device identity.
- No `generate_simulate.js` `console.log` of the plaintext.
- No Engine, PlayerView, settings, or `Lang` changes; no live network calls in Verify.

## Constraints

- Target `net48`, `<LangVersion>latest</LangVersion>`, framework assemblies only (Verify checks references). Only `System.Security.Cryptography`, `System.Numerics` and existing helpers (`Util`, `HttpProxyHelper`, `ApiException`) are used; no new NuGet packages.
- RSA-OAEP-SHA256 is not available from `RSACryptoServiceProvider` on net48 (CAPI supports OAEP-SHA1 only); it is implemented with `BigInteger.ModPow` + `MGF1(SHA-256)` like `Weapi.RsaEncrypt`.
- Existing uncommitted files in the working tree (`docs/release-notes/v2.8.5.md`, `docs/research/`) are left untouched.
- Comments in code stay short and explain non-obvious upstream quirks only.

## Approaches considered

- **A (picked): minimal request layer + full risk port.** A `KugouClient` that already speaks the gateway protocol (default params/headers/signature/device identity/SSA hook) holding every risk/verify/auth endpoint. Runnable against the real service, reusable as the base for the later Kugou source.
- **B: risk subsystem only, injected sender, no transport.** Smaller, but nothing can be sent until a client exists and the signing layer gets built anyway.
- **C: algorithm-only (`generateSimulate` + crypto).** Does not satisfy "完整移植" because the verify/auth endpoints would stay unported.

## File layout

- `src/KugouCrypto.cs` (`internal static class KugouCrypto`): MD5/SHA helpers, AES helpers, RSA helpers, signature functions, random/device identity helpers, constants. No network.
- `src/KugouRisk.cs` (`internal static class KugouRisk`): `GenerateSimulate(mid, userid, dfid, webglHash)` and `GenerateEdtData(...)`; pure data + crypto, deterministic seam for tests.
- `src/KugouClient.cs` (`public sealed class KugouClient`, `public sealed class KugouResponse`, `public sealed class KugouApiException : ApiException`): device state, `Send(...)` gateway transport with default params/headers/signing and the SSA hook, plus the 10 endpoints.
- `src/KugouDevice.cs` (`public sealed class KugouDevice`): identity + per-platform credential slots, `LoadOrCreate(path)` / `Save(path)` JSON in `%LOCALAPPDATA%\HD2Phone\kg_device.json` (see "Device identity" below).
- `src/HD2QD.HD2Music.csproj`: add the four `<Compile Include>` entries (alphabetical next to existing entries).
- `tests/Verify.cs`: one `CheckKugouRiskPort(asm)` gate with offline vectors (no network).

## Crypto design (`KugouCrypto`)

Constants embedded verbatim from `kugoumusicapi/util/config.json`, `util/helper.js`, `util/crypto.js`, `util/generate_simulate.js`:

- Config; platform selection: `bool lite` (standard `appid=1005, clientver=20489`; lite `appid=3116, clientver=11440`; `srcappid=2919`).
- Signature salts: Android standard `OIlwieks28dk2k092lksi2UIkp`, Android lite `LnT6xpN3khm36zse0QzvmgTZ3waWdRSA` (also `signParamsKey` lite salt), Web `NVPh5oo715z5DIWAeQlhMDsWXXQV4hwt`, register `signatureRegisterParams` salt `1014` on sorted values (`helper.js:115-121`), `signKey` standard `57ae12eb6890223e355ccfcb74edf70d` / lite `185672dd44712f60bb1736df5a377e82`.
- Public keys (PEM SPKI embedded as strings; parsed for modulus/exponent): verify OAEP key = 2048-bit `publicKey` from `generate_simulate.js:35` (single key, not platform-switched); `publicRasKey` / `publicLiteRasKey` = 1024-bit keys from `crypto.js:4-5` used by `cryptoRSAEncrypt` and `rsaEncrypt2` (platform-switched).

Functions (signatures and exact semantics matching upstream):

1. `Md5Hex(string)` = lowercase hex MD5 of UTF-8. `Md5Hex(object)` = MD5 of `Util.Serialize` JSON (JavaScriptSerializer output matches JS `JSON.stringify` for the simple maps used here — verified on test vectors).
2. `SignatureAndroid(Dictionary<string,object> params, string body, bool lite)`: sort keys ordinal; each `k=v` with `v` = JSON string for object/array values, plain `ToString()` otherwise (InvariantCulture); `MD5(salt + joined + (body ?? "") + salt)`.
3. `SignatureWeb(params, body)`: same shape with web salt; `body` appended as raw string (used only by QR login later; implemented here with the same helper).
4. `SignatureRegister(params)`: take values only, sort them as strings, `MD5("1014" + joined + "1014")`.
5. `SignKey(hash, mid, userid, appid, lite)` = `MD5(hash + salt + appid + mid + userid)` (userid default 0); `SignParamsKey(data, appid, clientver, lite)` = `MD5(appid + salt + clientver + data)`.
6. `CryptoAesEncrypt(object data, string key = null)` = `cryptoAesEncrypt`: JSON/string → UTF-8 bytes; `key` defaults to `RandomString(16).ToLowerInvariant()` (16 alphanumerics from `1234567890ABCDEFGHIJKLMNOPQRSTUVWXYZ`, `util.js:34-45`); `md5 = MD5Hex(key)`; AES-CBC key = ASCII `md5[0..32]` (32 chars = AES-256), IV = ASCII `md5[16..32]`, PKCS7, ciphertext lowercase hex. Returns `(AesHex, key)`.
7. `CryptoAesDecrypt(string hex, string key)` reverse of (6). Separately the `register_dev` envelope uses `playlistAesEncrypt`/`playlistAesDecrypt` (`crypto.js:315-345`): `encryptKey = md5(key).substring(0, 16)` (16 ASCII chars = AES-128), `iv = md5(key).substring(16, 32)`, ciphertext **base64**. Both derivations are ported as distinct functions because the key slice sizes differ; each gets a pinned vector.
8. `CryptoRsaEncrypt(object data, bool lite)` (`cryptoRSAEncrypt`): plaintext = JSON.stringify for objects / UTF-8 for strings; key length 128 bytes (1024-bit); right-pad with zero bytes to 128 (`padded.set(buffer)` leaves zeros at the end); big-endian `BigInteger`; `ModPow(e=65537, n)`; lowercase hex padded to 256 chars (`rsaRawEncrypt`).
9. `RsaEncrypt2(object data, bool lite)` (`rsaEncrypt2`): PKCS#1 v1.5 type 2 (`0x00 0x02 PS 0x00 M`, PS = 128 - 3 - len non-zero random bytes) + raw ModPow, lowercase hex. Random bytes from `RNGCryptoServiceProvider`; deterministic seam accepts a supplied PS byte array so Verify pins the ciphertext.
10. `RsaOaepSha256(byte[] message, byte[] seed = null)`: OAEP with SHA-256 / MGF1-SHA-256 on the 2048-bit `generate_simulate.js` key; base64 output. `seed` (32 random bytes for the OAEP seed field) defaults to `RNGCryptoServiceProvider`; tests pass a fixed seed.
11. `RandomString(len)` ∈ `1234567890ABCDEFGHIJKLMNOPQRSTUVWXYZ` (upper as upstream; `.ToLowerInvariant()` where used); `GenerateGuid()`; `CalculateMid(guid)` = decimal string of `BigInteger.Parse(MD5Hex(guid), HexNumber)`; `GenerateWebGlHash()` = decimal string of random 64-bit (`hi*2^32+lo`, `util.js:298-301`).

## Risk behaviour (`KugouRisk`)

- `GenerateSimulate(mid, userid, dfid, webglHash, Random rng, DateTime nowUtc, …)` returns `(string Edt, string Sid)`:
  - `SENTINEL = 0xffffffff - rng.Next(20)`; `key = MD5Hex(RandomString(16)).Substring(0,16)` (16 ASCII chars = AES-128 key); IV = ASCII `kugousecurity123` (16 bytes); plaintext = `mid={mid};userid={userid};dfid={dfid};webgl={webglHash};webdriver=0;ts={ms};data={data}`; `ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()`.
  - `data` = `GenerateEdtData(startX, startY, endX, endY, mousePoints, rng, sentinel)`: entries joined by `:`; initial two `5,0,0` + `5,SENTINEL,0` pairs; window event `6,dt,ei,750,500` + `6,SENTINEL,ei,750,500`; 3 scroll events `5,dt,ei` + `5,SENTINEL,ei`; bezier path (`c1x = sx+(ex-sx)*0.3+ri(-80,80)`, `c1y = sy+(ey-sy)*0.2+ri(-60,60)`, `c2x = sx+(ex-sx)*0.7+ri(-60,60)`, `c2y = sy+(ey-sy)*0.8+ri(-40,40)`; per-point jitter `max(0.5, 3 - t*2.5)`, coordinates rounded) with `ri(8,50)` delays, every 12th frame a scroll event (`ri(20,60)`), sub-index alternates 0/1; final point `3,dt,1,round(endX+ri(-5,5)),round(endY+ri(-5,5))` + sentinel. Random ranges for the simulate call: points `ri(30,60)`, startX `ri(200,600)`, startY `ri(200,500)`, endX `ri(500,700)`, endY `ri(80,150)`.
  - EDT = base64(AES-128-CBC-PKCS7(plaintext, key, IV="kugousecurity123")); SID = base64(RSA-OAEP-SHA256(key, oaepPublicKey)).
  - `mid`/`userid`/`dfid` default to `0` when null/empty; `webglHash` falls back to `GenerateWebGlHash()` (upstream).
- The upstream `console.log(sidPlaintext)` is not ported.

## Transport (`KugouClient`)

- Constructor `KugouClient(KugouDevice device = null, bool lite = false, string devicePath = null, Func<KugouRequest, KugouResponse> sender = null)`; when `device == null`, `KugouDevice.LoadOrCreate(devicePath ?? Util.Root/kg_device.json)`.
- `public sealed class KugouRequest { string Url; string Method; string Body; byte[] BodyBytes; Dictionary<string,string> Headers; }`, `public sealed class KugouResponse { int HttpStatus; string RawText; byte[] RawBytes; Dictionary<string,object> Body; Dictionary<string,string> Headers; string SsaCode; string Edt; string Sid; bool Ok; }` — plain data so Verify can inject a recording sender. `Body` is the parsed JSON object (null if not JSON); `RawBytes` is the undecoded response payload for `RegisterDev`'s AES-encrypted response.
- **Result contract**: `Send` returns `KugouResponse` when `Ok` (`HttpStatus` 2xx, body parses as JSON, `body.status` missing or `!= 0`, and `body.error_code` missing or `== 0` — the upstream success rule `status===0 || (error_code && error_code!==0)` is the failure rule). Otherwise it throws `KugouApiException` (`Code` = `error_code` when present, else `body.status` when numeric; `Body` = raw text; `Response` = the full `KugouResponse` including parsed `Body`, `SsaCode`, `Edt`, `Sid`). Callers recover `eventid` or `edt/sid` from `ex.Response`. Non-2xx HTTP responses are parsed and SSA-attached the same way when the body is JSON; the transport's own connection errors throw `ApiException` without a `Response`.
- Default sender: `HttpWebRequest` (mirrors `HttpJson.Send`: proxy via `HttpProxyHelper`, timeout 8 s, gzip/deflate, `ServicePointManager.SecurityProtocol |= Tls12`, body cap 16 MiB), no auto cookie container (Kugou auth is a param/cookie *object*, not a Cookie header). Returns response headers (case-insensitive) so `ssa-code` can be read; on non-2xx HTTP the body is still returned in `KugouResponse`.
- `Send(KugouCall call)` internals:
  - Input: `path`, `baseUrl`, `method`, `params` (query), `data` (object → JSON body string, or `byte[]` raw), `encryptType` (`android`/`web`/`register`), `xRouter`, `extraHeaders`, `encryptKey` (bool), `notSign` (bool), `clearDefaultParams` (bool), `raw` (bool, for register_dev).
  - Default params (unless `clearDefaultParams`): `dfid` (active slot's dfid or `-`), `mid` (device.Mid), `uuid: "-"` (literal, upstream `request.js:96` — NOT the persisted GUID), `appid`, `clientver`, `clienttime` (epoch seconds); if active slot's userId non-empty add `userid`, if token non-empty add `token`.
  - Default headers: `dfid`, `clienttime`, `mid`, `kg-rc: 1`, `kg-thash: 5d816a0`, `kg-rec: 1`, `kg-rf: B9EDA08A64250DEFFBCADDEE00F8F25F`, `User-Agent: Android15-1070-11083-46-0-DiscoveryDRADProtocol-wifi` (no Referer, no Cookie header). `x-router` when set.
  - `encryptKey: true` → `params["key"] = SignKey(params["hash"], params["mid"], params["userid"], params["appid"], lite)`.
  - Signature: unless `params["signature"]` exists or `notSign`, `params["signature"] = Signature{Android|Web|Register}(params, body)` where `body` is the JSON string data (or raw string) for POST and `""` for GET (`request.js:143-160`).
  - Body: `data` string sent as-is with `Content-Type: application/json;charset=utf-8` only when present; params encoded as query string (`HttpJson.Query` semantics: URL-encoded, ordinal key order) — signature is computed over the unencoded params *before* encoding, matching axios behavior where axios signs params values as given.
  - Response: parse JSON body if possible; `status = body.status`/`error_code` failure maps to `ApiException` with message `kugou <path> failed` + code; header `ssa-code` (case-insensitive) is recorded, and — matching `request.js:219-258` on both success and failure — when present, `GenerateSimulate(mid, userid, dfid, webgl)` is run and `edt`, `sid`, `ssaCode` are attached to the parsed JSON dictionary; `KugouResponse` also carries `SsaCode` and `Edt`/`Sid`.

## Endpoints on `KugouClient`

All return the parsed JSON `Dictionary<string, object>` unless noted; failures throw `KugouApiException` (with `Response`) or `ApiException` (transport); `ssa-code` responses are not auto-verified (caller drives `GetVerifyInfo` → `SideDt`).

| Method | Upstream | Request |
|---|---|---|
| `RegisterDev(string userId = null, string token = null)` → sets `Device.Dfid` and saves device file; returns parsed decrypted body | `register_dev.js` | `POST https://userservice.kugou.com/risk/v3/r_register_dev?part=1&platid=1&p=<p>` (android signature over defaults + query params); body = `playlistAesEncrypt(dataMap).str` (AES-128-CBC key = `md5(rand6)[0..16]`, IV = `md5(rand6)[16..32]`, PKCS7, ciphertext **base64**, `Content-Type` not set/JSON raw string); `p = rsaEncrypt2({aes: rand6, uid: userid, token})` (hex, 256 chars); response bytes are AES-128-CBC **base64 text** → decrypt with the same `rand6` → JSON (base64 of result may be direct); on `status == 1` set `data.dfid` |
| `GetVerifyInfo(string eventId)` | `get_verify_info.js` | `POST /verifyservice/v3/get_verify_info` (gateway) body `{eventid, userid, platid: 2, rtype: 1, wasm: 1, i: "", sid: "", edt: ""}`, android sig, default params |
| `SideDt(string eventId, int vType, string verifyCode, string sid = null, string edt = null)` | `sidedt.js` + `verify_user_info.js` | generate `sid/edt` with `KugouRisk.GenerateSimulate(Device.Mid, userid, Device.Dfid, Device.Webgl)` when not supplied, then call `VerifyUserInfo` |
| `VerifyUserInfo(...)` | `verify_user_info.js` | `POST https://verifyservice.kugou.com/v4/verify_user_info?clientver=11510` body `{eventid, userid, platid: 2, v_type, wasm: 1, i: "", sid, edt}` + for `v_type == 23`: `verifycode`, `pk = CryptoRsaEncrypt({key: aes.key}, lite)`, `params = aes.str` from `CryptoAesEncrypt(new Dictionary<string,object>())`; for `v_type == 32`: same with `CryptoAesEncrypt({code: verifycode})`; android sig |
| `CaptchaSent(string mobile)` | `captcha_sent.js` | `POST http://login.user.kugou.com/v7/send_mobile_code` body `{businessid: 5, mobile, plat: 3}`, android sig, cookie object `{mid: Device.Mid}` (i.e. default param `mid` only) |
| `UserVerify()` | `user_verify.js` | `GET gateway /v1/user_verify?module_id=51`, x-router `trackercdngz.kugou.com`, android sig; on `status == 1 && data.auth` stores `Device.Auth` (added optional field) |
| `SongAuth(hash, albumAudioId, auth)` | `song_auth.js` | `GET gateway /v1/authorization?authorization=&module_id=51&album_audio_id=&clientver=11561&hash=` x-router `trackercdngz.kugou.com`, android sig |
| `SongUrlAuth(hash, albumAudioId, auth, openTime, quality, lite…)` | `song_url_auth.js` | `GET gateway /tracker/v5/url?...` with the module's full param map (`need_ogg:1`, `module_id:51`, `clientver:11561`, `ssa_flag:is_fromtrack`, `page_id`, `ppage_id`, `behavior:play`, `cmd:26`, `pid`, `pidversion:3001`, `cdnBackup:1`, `open_time`, `auth`, `ptype:0`, `needs_m:0`, `mtype:0`, `version:11430`, `album_id`, `quality`) + `encryptKey: true`, `notSign: true`, cookie dfid random 24-char upper string |
| `SongUrlAuthMerge(hash, albumAudioId, auth, quality)` | `song_url_auth_merge.js` | `SongAuth` → take `data.auth` + `data.open_time` → `SongUrlAuth` |
| `SongUrlNew(hash, albumAudioId, freePart, vipToken, vipType, token)` | `song_url_new.js` | `POST http://gateway.kugou.com/v6/priv_url` x-router `tracker.kugou.com`, android sig, JSON body per module (`resource`, `tracker_param{key: MD5(hash + signKey lite salt + appid + mid + userid), …}` uses the **lite** salt constant `185672…` unconditionally as upstream; `qualities` array; `vip`, `token`, `userid`) |

## Device identity (`KugouDevice`)

- First create (`kg_device.json` absent or unparsable): `Uuid = Crypto.GenerateGuid()` (UUID v4 string), `Mid = CalculateMid(Uuid)` (decimal of `MD5Hex(Uuid)`), `Dev = RandomString(10).ToUpperInvariant()`, `Mac = "02:00:00:00:00:00"`, `Webgl = GenerateWebGlHash()`, `Dfid = ""`, `Auth = ""`, plus optional per-platform credentials (below).
- **Wire `uuid` param is the literal `-` in every request** (upstream `request.js:96`: `const uuid = '-'`), while the persisted `Uuid` is the GUID used only for `Mid` derivation. Keep both: `Device.Uuid` is the GUID; the request default param `uuid` is always `-`.
- JSON schema: `{"version":1,"dev":...,"uuid":...,"mac":...,"mid":...,"webgl":...,"dfid":...,"auth":...,"official":{"token":...,"userId":...,"t1":...},"lite":{"token":...,"userId":...,"t1":...}}`. `LoadOrCreate` tolerates missing fields/older shapes (missing → regenerate only the missing identity fields if `mid/uuid` absent; top-level `dfid/auth/token/userId/t1` are also read as fallback for the `official` slot).
- **Per-platform credentials**: `Dfid`, `Auth`, `Token`, `UserId`, `T1` live in the slot for the platform the client was constructed with (`KugouClient(..., bool lite)` → `Device.Slot(lite)`; standard slot is also exposed as legacy top-level fields when `lite == false` for easy inspection). A `dfid` registered under standard is not reused for lite; `RegisterDev` writes only the active platform's slot and `UserVerify` sets only that slot's `Auth`.
- `Save(path)` writes atomically (`Util.AtomicWrite`); `KugouDevice` never logs token/userid values.

## Testing in `tests/Verify.cs`

New `CheckKugouRiskPort(asm)` wired into the `--ci` gate list next to `gate("weapi", ...)` and into the normal check list. It uses reflection on `Hd2Qd.HD2Music.KugouCrypto`, `KugouRisk`, `KugouClient` (assembly is loaded from the DLL). Assertions (no network, injected sender):

1. Crypto fixed vectors (computed once from the upstream JS at commit `43136d7` with Node and pinned as literals in Verify):
   - `SignatureAndroid` with a sample params map + data; `SignatureWeb`; `SignatureRegister`; `SignKey`; `SignParamsKey` (standard and lite salts).
   - `CryptoAesEncrypt` given a fixed key seam → {key, hex}; `PlaylistAesEncrypt/Decrypt` round trip pinned ciphertext; `CryptoRsaEncrypt` sample → 256-hex; `RsaEncrypt2` with seeded padding → 256-hex; `RsaOaepSha256` (e.g. key `"0123456789abcdef"`, fixed seed) → base64 that Node `forge` produces for the same OAEP parameters (cross-validate in dev, pin result).
   - `GenerateSimulate` deterministic seam `GenerateSimulate(mid, userid, dfid, webglHash, Random rng, long tsMs)` returning `KugouSimulation { Edt, Sid, Key }`. Verify asserts: `Edt` base64-decodes to a multiple of 16 bytes and decrypting with `Key` + IV `kugousecurity123` (PKCS7) yields `mid=...;userid=...;dfid=...;webgl=...;webdriver=0;ts=<tsMs>;data=...`; `data` starts `5,0,0:5,<SENTINEL>,0:5,0,0:5,<SENTINEL>,0:` and contains `6,` and `3,` entries; `Sid` equals `RsaOaepSha256(UTF8(Key), fixedSeed)`; two runs with the same seed give identical Edt bytes. Also pin `GenerateEdtData` with a fixed `rng` against a golden string generated from the upstream JS with the same RNG sequence (Node cross-check in dev; the JS uses `Math.random`, so the golden is produced by a small Node harness that replaces `Math.random` with the same LCG C# uses).
2. `KugouClient` with a recording sender:
   - Default params/headers present (`dfid/mid/uuid/appid/clientver/clienttime`, `kg-*` headers, UA, no Referer/Cookie).
   - Signature equals `SignatureAndroid` over the exact params the sender received; query string matches `params`; `encryptKey` path puts `key` in params and signature skipped when `notSign`.
   - SSA: sender returns body `{"status":0,"error_code":20028,…}` with header `ssa-code: gz_tx_event_x` → client throws/returns with `ssaCode`, `edt`, `sid` attached (and generates them using device identity), and on success with ssa-code header same attach.
   - `GetVerifyInfo` body shape; `VerifyUserInfo` v_type 23 body contains `pk`, `params`, `verifycode`; v_type 32 contains `code`; `SideDt` passes generated sid/edt through to `verify_user_info`; `CaptchaSent` URL/body; `UserVerify` URL/x-router and auth cookie stored into device; `SongAuth` and `SongUrlAuth` URLs/params/flags; `SongUrlAuthMerge` performs two calls in order; `SongUrlNew` body uses lite salt key and qualities array; `RegisterDev` sends hex/base64 body and parses decrypted JSON from a fixture response (with fixed aes key seam) and stores `dfid`.
   - Device persistence: `LoadOrCreate` generates `mid = CalculateMid(uuid)`, saves JSON, second load returns same values; `dfid` default `-` in request params when empty.
3. Verify must stay offline: no real `HttpWebRequest` unless a test explicitly checks URL construction via the injected sender; default sender is not exercised (or exercised against an unroutable URL only if needed — skip).

## Verification plan

- `cmd /c build.bat` full green (Release build + Verify.exe).
- Node cross-check script (scratch, not committed): require the upstream `util/helper.js`, `util/crypto.js`, `util/generate_simulate.js` from `/tmp/moekoe-research/kugoumusicapi` with `crypto-js`, `node-forge`, `pako` resolvable (install in scratch dir if node_modules absent), compute every pinned vector used in Verify (signatures, AES, playlist AES, raw RSA, PKCS1 RSA with fixed padding, OAEP with fixed seed, ED T data with seeded random) and confirm equality before finalizing Verify literals.
- Manual test path documented in the spec/PR message: call `RegisterDev`/`GetVerifyInfo` later when the client is wired; not part of Verify.

## Risks / notes for the builder

- `KugouClient` must not reference WPF/UI types; only `System.Net`, crypto, `System.Numerics`, `Util`, `ApiException`, `HttpProxyHelper`.
- `Dictionary<string, object>` from `Util.Parse` uses `JavaScriptSerializer` (ints as `int`, longs as `long`); all JSON numeric conversions must use `Util.Long/Util.Str` helpers.
- `register_dev` response is AES-128-CBC (base64) — the default sender must expose the raw response bytes (`KugouResponse.RawBytes`) so `RegisterDev` can decrypt before JSON parse; `KugouResponse` carries `RawBytes` for that.
- `SongUrlNew` builds `tracker_param.key` with the **lite** salt constant `185672dd44712f60bb1736df5a377e82` regardless of platform (upstream hardcodes it) — keep that quirk and comment it.
- `Appid`, `ClientVer` constants must match config; `lite` flag switches them at call time — device defaults do not store them.
- `Device.Dfid` initial default in params is `"-"`; `KugouRisk` plaintext `dfid` uses `0` when missing (upstream `dfid = dfid || 0` only for the simulate plaintext; request default is `'-'`).
- Do not log `sid/edt` plaintext or credentials.


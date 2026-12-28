import type { OAuthClientType } from '@/types/oauthClient'

export type SnippetLanguage = 'cURL' | 'C#' | 'TypeScript' | 'Python'

export interface PkceOptions {
  authBaseUrl: string
  clientId: string
  clientType: OAuthClientType
  redirectUri: string
  scope: string
}

export const SNIPPET_LANGUAGES: readonly SnippetLanguage[] = ['cURL', 'C#', 'TypeScript', 'Python']

export function buildPkceSnippet(lang: SnippetLanguage, opts: PkceOptions): string {
  return { cURL: curlPkce, 'C#': csharpPkce, TypeScript: tsPkce, Python: pythonPkce }[lang](opts)
}

export function buildHmacSnippet(lang: SnippetLanguage, developerBaseUrl: string): string {
  return { cURL: curlHmac, 'C#': csharpHmac, TypeScript: tsHmac, Python: pythonHmac }[lang](developerBaseUrl)
}

// Redirect URI 等值由開發者自行填寫，一律依語言跳脫，避免範例壞掉或執行到資料內容。
const shellQuote = (value: string) => `'${value.replaceAll("'", `'\\''`)}'`

// JSON 字串同時是合法的 C#、TypeScript、Python 常值；另跳脫 C# 視為換行的三個字元。
const literal = (value: string) =>
  JSON.stringify(value).replace(/[\u0085\u2028\u2029]/g, (c) => `\\u${c.charCodeAt(0).toString(16).padStart(4, '0')}`)

function curlPkce(o: PkceOptions): string {
  const secretArg = o.clientType === 'Confidential'
    ? ` \\\n  --data-urlencode "client_secret=\${CLIENT_SECRET:?請設定環境變數 CLIENT_SECRET}"`
    : ''
  const query = new URLSearchParams({
    client_id: o.clientId,
    response_type: 'code',
    redirect_uri: o.redirectUri,
    scope: o.scope,
    code_challenge_method: 'S256',
  })
  return `#!/usr/bin/env bash
set -euo pipefail

CLIENT_ID=${shellQuote(o.clientId)}
REDIRECT_URI=${shellQuote(o.redirectUri)}
VERIFIER="$(openssl rand -base64 32 | tr '+/' '-_' | tr -d '=\\n')"
CHALLENGE="$(printf '%s' "$VERIFIER" | openssl dgst -sha256 -binary | openssl base64 -A | tr '+/' '-_' | tr -d '=')"
STATE="$(openssl rand -hex 16)"

AUTH_URL=${shellQuote(`${o.authBaseUrl}/connect/authorize?${query}`)}"&code_challenge=$CHALLENGE&state=$STATE"
echo "請於瀏覽器開啟並完成同意：$AUTH_URL"
read -r -p "貼上完整回調網址：" CALLBACK_URL

# 取最後一個同名參數：code 與 state 附加在 Redirect URI 原有的查詢字串之後
param() { [[ "$CALLBACK_URL" =~ .*[?\\&]$1=([^\\&#]*) ]] && printf '%s' "\${BASH_REMATCH[1]}"; }
[[ "$(param state)" == "$STATE" ]] || { echo "state 不符，中止換票" >&2; exit 1; }
CODE="$(param code)" || { echo "回調網址沒有 code" >&2; exit 1; }

curl -fsS -X POST ${shellQuote(`${o.authBaseUrl}/connect/token`)} \\
  --data-urlencode "grant_type=authorization_code" \\
  --data-urlencode "client_id=$CLIENT_ID" \\
  --data-urlencode "code=$CODE" \\
  --data-urlencode "redirect_uri=$REDIRECT_URI" \\
  --data-urlencode "code_verifier=$VERIFIER"${secretArg}
echo`
}

function curlHmac(developerBaseUrl: string): string {
  return `#!/usr/bin/env bash
set -euo pipefail

API_KEY="\${API_KEY:?請設定環境變數 API_KEY}"
API_SECRET="\${API_SECRET:?請設定環境變數 API_SECRET}"
METHOD="POST"
PATH_AND_QUERY="/api/v1/m2m/echo"
BODY='{"ping":"hello"}'
TS="$(date +%s)"
BODY_HASH="$(printf '%s' "$BODY" | openssl dgst -sha256 | awk '{print $NF}')"
CANONICAL="$(printf '%s\\n%s\\n%s\\n%s' "$METHOD" "$PATH_AND_QUERY" "$TS" "$BODY_HASH")"
SIGNATURE="$(printf '%s' "$CANONICAL" | openssl dgst -sha256 -hmac "$API_SECRET" | awk '{print $NF}')"

curl -fsS -X POST "${developerBaseUrl}$PATH_AND_QUERY" \\
  -H "Content-Type: application/json" \\
  -H "X-Api-Key: $API_KEY" \\
  -H "X-Timestamp: $TS" \\
  -H "X-Signature: $SIGNATURE" \\
  -d "$BODY"
echo`
}

function pythonPkce(o: PkceOptions): string {
  const secretImport = o.clientType === 'Confidential' ? 'import os\n' : ''
  const secretField = o.clientType === 'Confidential'
    ? `\n    "client_secret": os.environ["CLIENT_SECRET"],`
    : ''
  return `${secretImport}import base64
import hashlib
import secrets
import sys
import urllib.parse
import urllib.request

client_id = ${literal(o.clientId)}
redirect_uri = ${literal(o.redirectUri)}
scope = ${literal(o.scope)}
state = secrets.token_urlsafe(16)
verifier = base64.urlsafe_b64encode(secrets.token_bytes(32)).rstrip(b"=").decode()
challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()

params = urllib.parse.urlencode({
    "client_id": client_id,
    "response_type": "code",
    "redirect_uri": redirect_uri,
    "scope": scope,
    "code_challenge": challenge,
    "code_challenge_method": "S256",
    "state": state,
})
print(f"請於瀏覽器開啟並完成同意：${o.authBaseUrl}/connect/authorize?{params}", flush=True)
callback = urllib.parse.parse_qs(urllib.parse.urlsplit(input("貼上完整回調網址：").strip()).query)
if callback.get("state", [""])[-1] != state:
    sys.exit("state 不符，中止換票")
code = callback.get("code", [""])[-1]
if not code:
    sys.exit("回調網址沒有 code")

form = urllib.parse.urlencode({
    "grant_type": "authorization_code",
    "client_id": client_id,
    "code": code,
    "redirect_uri": redirect_uri,
    "code_verifier": verifier,${secretField}
}).encode()
req = urllib.request.Request("${o.authBaseUrl}/connect/token", data=form, method="POST")
with urllib.request.urlopen(req) as resp:
    print(resp.read().decode())`
}

function pythonHmac(developerBaseUrl: string): string {
  return `import hashlib
import hmac
import os
import time
import urllib.request

api_key = os.environ["API_KEY"]
api_secret = os.environ["API_SECRET"]
method = "POST"
path_and_query = "/api/v1/m2m/echo"
body = b'{"ping":"hello"}'
ts = str(int(time.time()))
body_hash = hashlib.sha256(body).hexdigest()
canonical = f"{method}\\n{path_and_query}\\n{ts}\\n{body_hash}".encode()
signature = hmac.new(api_secret.encode(), canonical, hashlib.sha256).hexdigest()

req = urllib.request.Request(
    f"${developerBaseUrl}{path_and_query}",
    data=body,
    method=method,
    headers={
        "Content-Type": "application/json",
        "X-Api-Key": api_key,
        "X-Timestamp": ts,
        "X-Signature": signature,
    },
)
with urllib.request.urlopen(req) as resp:
    print(resp.read().decode())`
}

function tsPkce(o: PkceOptions): string {
  const secretEntry = o.clientType === 'Confidential'
    ? `\n  client_secret: process.env.CLIENT_SECRET ?? '',`
    : ''
  return `import { createHash, randomBytes } from 'node:crypto'
import { createInterface } from 'node:readline/promises'

const clientId = ${literal(o.clientId)}
const redirectUri = ${literal(o.redirectUri)}
const scope = ${literal(o.scope)}
const state = randomBytes(16).toString('base64url')
const verifier = randomBytes(32).toString('base64url')
const challenge = createHash('sha256').update(verifier).digest('base64url')

const params = new URLSearchParams({
  client_id: clientId,
  response_type: 'code',
  redirect_uri: redirectUri,
  scope,
  code_challenge: challenge,
  code_challenge_method: 'S256',
  state,
})
console.log(\`請於瀏覽器開啟並完成同意：${o.authBaseUrl}/connect/authorize?\${params}\`)

const rl = createInterface({ input: process.stdin, output: process.stdout })
const callback = new URL((await rl.question('貼上完整回調網址：')).trim()).searchParams
rl.close()
if (callback.getAll('state').at(-1) !== state) {
  console.error('state 不符，中止換票')
  process.exit(1)
}
const code = callback.getAll('code').at(-1)
if (!code) {
  console.error('回調網址沒有 code')
  process.exit(1)
}

const form = new URLSearchParams({
  grant_type: 'authorization_code',
  client_id: clientId,
  code,
  redirect_uri: redirectUri,
  code_verifier: verifier,${secretEntry}
})
const res = await fetch('${o.authBaseUrl}/connect/token', {
  method: 'POST',
  body: form,
})
console.log(await res.text())`
}

function tsHmac(developerBaseUrl: string): string {
  return `import { createHash, createHmac } from 'node:crypto'

const apiKey = process.env.API_KEY ?? ''
const apiSecret = process.env.API_SECRET ?? ''
const method = 'POST'
const pathAndQuery = '/api/v1/m2m/echo'
const body = JSON.stringify({ ping: 'hello' })
const ts = Math.floor(Date.now() / 1000).toString()
const bodyHash = createHash('sha256').update(body, 'utf8').digest('hex')
const canonical = \`\${method}\\n\${pathAndQuery}\\n\${ts}\\n\${bodyHash}\`
const signature = createHmac('sha256', apiSecret).update(canonical, 'utf8').digest('hex')

const res = await fetch(\`${developerBaseUrl}\${pathAndQuery}\`, {
  method,
  headers: {
    'Content-Type': 'application/json',
    'X-Api-Key': apiKey,
    'X-Timestamp': ts,
    'X-Signature': signature,
  },
  body,
})
console.log(await res.text())`
}

function csharpPkce(o: PkceOptions): string {
  const secretPair = o.clientType === 'Confidential'
    ? `\n    ["client_secret"] = Environment.GetEnvironmentVariable("CLIENT_SECRET") ?? "",`
    : ''
  return `using System.Security.Cryptography;
using System.Text;
using System.Web;

var clientId = ${literal(o.clientId)};
var redirectUri = ${literal(o.redirectUri)};
var scope = ${literal(o.scope)};

static string Base64Url(byte[] bytes) =>
    Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
var challenge = Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
var state = Base64Url(RandomNumberGenerator.GetBytes(16));

var authUrl = $"${o.authBaseUrl}/connect/authorize"
    + $"?client_id={Uri.EscapeDataString(clientId)}"
    + "&response_type=code"
    + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}"
    + $"&scope={Uri.EscapeDataString(scope)}"
    + $"&code_challenge={Uri.EscapeDataString(challenge)}"
    + "&code_challenge_method=S256"
    + $"&state={state}";

Console.WriteLine($"請於瀏覽器開啟並完成同意：{authUrl}");
var callback = HttpUtility.ParseQueryString(new Uri((Console.ReadLine() ?? "").Trim()).Query);
if (callback.GetValues("state")?.LastOrDefault() != state)
{
    Console.Error.WriteLine("state 不符，中止換票");
    Environment.Exit(1);
}
var code = callback.GetValues("code")?.LastOrDefault();
if (string.IsNullOrEmpty(code))
{
    Console.Error.WriteLine("回調網址沒有 code");
    Environment.Exit(1);
}

using var http = new HttpClient();
var form = new Dictionary<string, string>
{
    ["grant_type"] = "authorization_code",
    ["client_id"] = clientId,
    ["code"] = code,
    ["redirect_uri"] = redirectUri,
    ["code_verifier"] = verifier,${secretPair}
};
using var res = await http.PostAsync("${o.authBaseUrl}/connect/token", new FormUrlEncodedContent(form));
Console.WriteLine(await res.Content.ReadAsStringAsync());`
}

function csharpHmac(developerBaseUrl: string): string {
  return `using System.Security.Cryptography;
using System.Text;

var apiKey = Environment.GetEnvironmentVariable("API_KEY") ?? "";
var apiSecret = Environment.GetEnvironmentVariable("API_SECRET") ?? "";
const string method = "POST";
const string pathAndQuery = "/api/v1/m2m/echo";
const string body = """{"ping":"hello"}""";

var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
var bodyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
var canonical = $"{method}\\n{pathAndQuery}\\n{ts}\\n{bodyHash}";
var signature = Convert.ToHexStringLower(
    HMACSHA256.HashData(Encoding.UTF8.GetBytes(apiSecret), Encoding.UTF8.GetBytes(canonical)));

using var http = new HttpClient();
using var req = new HttpRequestMessage(HttpMethod.Post, $"${developerBaseUrl}{pathAndQuery}");
req.Content = new StringContent(body, Encoding.UTF8, "application/json");
req.Headers.Add("X-Api-Key", apiKey);
req.Headers.Add("X-Timestamp", ts);
req.Headers.Add("X-Signature", signature);
using var res = await http.SendAsync(req);
Console.WriteLine(await res.Content.ReadAsStringAsync());`
}

import { createSign, generateKeyPairSync, randomBytes } from 'node:crypto'
import { createServer } from 'node:http'
import { URL, URLSearchParams } from 'node:url'

const PORT = Number(process.env.PORT || 8094)
const ISSUER = (process.env.MOCK_OIDC_ISSUER || `http://mock-oidc.1111.com.tw:${PORT}/`).replace(/\/+$/, '') + '/'
const KID = 'mock-oidc-key-1'

const { publicKey, privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 })
const publicJwk = { ...publicKey.export({ format: 'jwk' }), kid: KID, use: 'sig', alg: 'RS256' }

const authCodes = new Map()
let activeUser = {
  sub: 'mock-google-1001',
  email: 'social-demo@example.com',
  email_verified: true,
  name: '社群示範會員',
}

function base64Url(input) {
  return Buffer.from(input).toString('base64url')
}

function signIdToken(payload) {
  const header = base64Url(JSON.stringify({ alg: 'RS256', typ: 'JWT', kid: KID }))
  const body = base64Url(JSON.stringify(payload))
  const signer = createSign('RSA-SHA256')
  signer.update(`${header}.${body}`)
  const sig = signer.sign(privateKey).toString('base64url')
  return `${header}.${body}.${sig}`
}

function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = []
    req.on('data', (c) => chunks.push(c))
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')))
    req.on('error', reject)
  })
}

const esc = (s) =>
  String(s ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')

function renderAuthorizePage(params) {
  const clientId = params.get('client_id') || ''
  const redirectUri = params.get('redirect_uri') || ''
  const state = params.get('state') || ''
  const nonce = params.get('nonce') || ''
  const scope = params.get('scope') || 'openid email profile'

  return `<!doctype html>
<html lang="zh-Hant">
<head>
  <meta charset="utf-8" />
  <title>Mock Google 帳號授權</title>
  <style>
    body { margin: 0; min-height: 100vh; display: grid; place-items: center; background: #f8fafc; font-family: system-ui, -apple-system, sans-serif; color: #0f172a; }
    .card { width: 420px; background: #fff; border: 1px solid #e2e8f0; border-radius: 12px; padding: 28px; box-shadow: 0 10px 25px rgba(15,23,42,0.08); }
    .brand { display: flex; align-items: center; gap: 10px; font-weight: 700; font-size: 18px; margin-bottom: 16px; }
    .dot { width: 14px; height: 14px; border-radius: 50%; background: #4285f4; display: inline-block; }
    .user-box { background: #f1f5f9; border-radius: 8px; padding: 12px 14px; margin: 14px 0 20px; }
    .name { font-weight: 700; font-size: 15px; }
    .email { color: #475569; font-size: 13px; margin-top: 2px; }
    .scope { font-size: 12px; color: #64748b; margin-bottom: 18px; }
    .actions { display: flex; gap: 10px; justify-content: flex-end; }
    button { padding: 10px 16px; border-radius: 8px; border: 1px solid #cbd5e1; font-weight: 600; cursor: pointer; font-size: 14px; }
    .primary { background: #2563eb; border-color: #2563eb; color: #fff; }
    .secondary { background: #fff; color: #334155; }
  </style>
</head>
<body>
  <main class="card">
    <div class="brand"><span class="dot"></span>Mock Google OIDC Provider</div>
    <p><strong>Auth Platform</strong> 要求使用以下帳號登入並存取您的基本資料：</p>
    <div class="user-box">
      <div class="name">${esc(activeUser.name)}</div>
      <div class="email">${esc(activeUser.email)}（sub: ${esc(activeUser.sub)}）</div>
    </div>
    <p class="scope">授權範圍：${esc(scope)}</p>
    <form method="post" action="/authorize/decision" class="actions">
      <input type="hidden" name="client_id" value="${esc(clientId)}" />
      <input type="hidden" name="redirect_uri" value="${esc(redirectUri)}" />
      <input type="hidden" name="state" value="${esc(state)}" />
      <input type="hidden" name="nonce" value="${esc(nonce)}" />
      <button type="submit" name="decision" value="deny" class="secondary">取消</button>
      <button type="submit" name="decision" value="approve" class="primary">同意並登入</button>
    </form>
  </main>
</body>
</html>`
}

const server = createServer(async (req, res) => {
  const url = new URL(req.url || '/', `http://127.0.0.1:${PORT}`)

  if (req.method === 'GET' && url.pathname === '/health') {
    res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' })
    res.end('ok')
    return
  }

  if (req.method === 'GET' && url.pathname === '/.well-known/openid-configuration') {
    res.writeHead(200, { 'Content-Type': 'application/json' })
    res.end(
      JSON.stringify({
        issuer: ISSUER,
        authorization_endpoint: `${ISSUER}authorize`,
        token_endpoint: `${ISSUER}token`,
        jwks_uri: `${ISSUER}jwks`,
        response_types_supported: ['code'],
        subject_types_supported: ['public'],
        id_token_signing_alg_values_supported: ['RS256'],
        scopes_supported: ['openid', 'email', 'profile'],
        token_endpoint_auth_methods_supported: ['client_secret_post', 'client_secret_basic'],
      }),
    )
    return
  }

  if (req.method === 'GET' && url.pathname === '/jwks') {
    res.writeHead(200, { 'Content-Type': 'application/json' })
    res.end(JSON.stringify({ keys: [publicJwk] }))
    return
  }

  if (req.method === 'POST' && url.pathname === '/__control/user') {
    const raw = await readBody(req)
    const body = JSON.parse(raw || '{}')
    activeUser = {
      sub: String(body.sub || activeUser.sub),
      email: String(body.email || activeUser.email),
      email_verified: body.email_verified !== false,
      name: String(body.name || activeUser.name),
    }
    res.writeHead(200, { 'Content-Type': 'application/json' })
    res.end(JSON.stringify(activeUser))
    return
  }

  if (req.method === 'GET' && url.pathname === '/authorize') {
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' })
    res.end(renderAuthorizePage(url.searchParams))
    return
  }

  if (req.method === 'POST' && url.pathname === '/authorize/decision') {
    const form = new URLSearchParams(await readBody(req))
    const redirectUri = form.get('redirect_uri') || ''
    const state = form.get('state') || ''
    const decision = form.get('decision') || 'deny'

    const target = new URL(redirectUri)
    if (decision !== 'approve') {
      target.searchParams.set('error', 'access_denied')
      if (state) target.searchParams.set('state', state)
      res.writeHead(302, { Location: target.toString() })
      res.end()
      return
    }

    const code = randomBytes(16).toString('hex')
    authCodes.set(code, {
      clientId: form.get('client_id') || '',
      redirectUri,
      nonce: form.get('nonce') || '',
      user: { ...activeUser },
      expiresAt: Date.now() + 120_000,
    })

    target.searchParams.set('code', code)
    if (state) target.searchParams.set('state', state)
    res.writeHead(302, { Location: target.toString() })
    res.end()
    return
  }

  if (req.method === 'POST' && url.pathname === '/token') {
    const form = new URLSearchParams(await readBody(req))
    const code = form.get('code') || ''
    const entry = authCodes.get(code)
    authCodes.delete(code)

    if (!entry || entry.expiresAt < Date.now()) {
      res.writeHead(400, { 'Content-Type': 'application/json' })
      res.end(JSON.stringify({ error: 'invalid_grant' }))
      return
    }

    const now = Math.floor(Date.now() / 1000)
    const idToken = signIdToken({
      iss: ISSUER,
      sub: entry.user.sub,
      aud: entry.clientId,
      nonce: entry.nonce || undefined,
      iat: now,
      exp: now + 300,
      email: entry.user.email,
      email_verified: entry.user.email_verified,
      name: entry.user.name,
    })

    res.writeHead(200, { 'Content-Type': 'application/json' })
    res.end(
      JSON.stringify({
        access_token: `mock-access-${code}`,
        token_type: 'Bearer',
        expires_in: 300,
        id_token: idToken,
      }),
    )
    return
  }

  res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8' })
  res.end('Not Found')
})

server.listen(PORT, '0.0.0.0', () => {
  console.log(`Mock OIDC Provider listening on ${PORT}, issuer=${ISSUER}`)
})

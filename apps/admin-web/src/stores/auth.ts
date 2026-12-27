import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import type { LocationQuery } from 'vue-router'
import { CONNECTION_ERROR_MESSAGE, isConnectionError, safeFetch } from '@/lib/connectionError'
import { challengeOf, randomString } from '@/lib/pkce'

const AUTH_SERVER_URL = import.meta.env.VITE_AUTH_SERVER_URL ?? 'http://localhost:5102'
const TOKEN_URL = import.meta.env.VITE_TOKEN_URL ?? '/connect/token'
// 與 Token 端點一樣走同源代理，避免跨網域 CORS。
const USERINFO_URL = import.meta.env.VITE_USERINFO_URL ?? '/connect/userinfo'
// 會員 Session Cookie 由 identity-api 簽發，登出也要由它註銷；與 Token 端點一樣走同源代理（identity-api 沒有開 CORS）。
const LOGOUT_URL = import.meta.env.VITE_LOGOUT_URL ?? '/api/v1/auth/logout'
const CLIENT_ID = 'admin-web'
const SCOPE = 'openid profile email admin_api'

const KEYS = { verifier: 'oauth.verifier', state: 'oauth.state', returnPath: 'oauth.returnPath' }

const LAST_LOGIN_KEY = 'oauth.lastLoginAt'
const RELOGIN_GUARD_MS = 30_000

const redirectUri = () => `${window.location.origin}/oauth/callback`

// 只接受站內相對路徑，避免登入後被導向外部網址（Open Redirect）。
const safeReturnPath = (path: string | null) => (path && path.startsWith('/') && !path.startsWith('//') ? path : '/applications')

export interface AdminProfile {
  sub: string
  email?: string
  nickname?: string
}

// Access Token 是未加密的 JWT，解碼 payload 中的 role claim 供前端顯示與導頁（權限仍由後端判定）。
function parseTokenRole(token: string | null): string | null {
  if (!token) return null
  try {
    const segment = token.split('.')[1]
    if (!segment) return null
    const base64 = segment.replace(/-/g, '+').replace(/_/g, '/')
    const payload = JSON.parse(atob(base64)) as { role?: unknown }
    return typeof payload.role === 'string' ? payload.role : null
  } catch {
    return null
  }
}

// 管理後台認證狀態的單一真實來源。
// Access Token 只存在記憶體，不寫入 localStorage / sessionStorage，降低 XSS 竊取風險；
// 重新整理頁面後會經由 auth-server 的 SSO 無感重新取得。
export const useAuthStore = defineStore('auth', () => {
  const accessToken = ref<string | null>(null)
  const expiresAt = ref(0)
  const profile = ref<AdminProfile | null>(null)
  const error = ref<string | null>(null)
  const logoutError = ref<string | null>(null)
  const isLoggingOut = ref(false)
  const isLoading = ref(false)

  const isAuthenticated = computed(() => accessToken.value !== null && Date.now() < expiresAt.value - 10_000)
  const role = computed(() => parseTokenRole(accessToken.value))
  const isSuperAdmin = computed(() => role.value === 'super_admin')
  const displayIdentity = computed(() => profile.value?.email ?? profile.value?.nickname ?? profile.value?.sub ?? '')

  function setToken(token: string, expiresInSeconds: number) {
    accessToken.value = token
    expiresAt.value = Date.now() + expiresInSeconds * 1000
  }

  function clear() {
    accessToken.value = null
    expiresAt.value = 0
    profile.value = null
    error.value = null
    logoutError.value = null
  }

  // 身分資訊只是顯示用：取不到不影響已完成的登入，profile 維持 null。
  async function fetchProfile(): Promise<void> {
    isLoading.value = true
    try {
      const response = await fetch(USERINFO_URL, { headers: { Authorization: `Bearer ${accessToken.value}` } })
      profile.value = response.ok ? ((await response.json()) as AdminProfile) : null
    } catch {
      profile.value = null
    } finally {
      isLoading.value = false
    }
  }

  // Dogfooding：以自身 auth-server 的 Authorization Code + PKCE 登入。已有 SSO Session 時會無感回跳。
  async function startLogin(returnPath: string) {
    const verifier = randomString()
    const state = randomString(16)
    sessionStorage.setItem(KEYS.verifier, verifier)
    sessionStorage.setItem(KEYS.state, state)
    sessionStorage.setItem(KEYS.returnPath, returnPath)

    const params = new URLSearchParams({
      client_id: CLIENT_ID,
      response_type: 'code',
      redirect_uri: redirectUri(),
      scope: SCOPE,
      state,
      code_challenge: await challengeOf(verifier),
      code_challenge_method: 'S256',
    })
    window.location.assign(`${AUTH_SERVER_URL}/connect/authorize?${params}`)
  }

  // 成功回傳登入前的站內路徑；失敗回傳 null 並設定 error。
  async function completeLogin(query: LocationQuery): Promise<string | null> {
    const verifier = sessionStorage.getItem(KEYS.verifier)
    const expectedState = sessionStorage.getItem(KEYS.state)
    const returnPath = sessionStorage.getItem(KEYS.returnPath)
    Object.values(KEYS).forEach((key) => sessionStorage.removeItem(key))
    error.value = null

    if (query.error) {
      error.value = String(query.error_description ?? query.error)
      return null
    }

    if (!verifier || !expectedState || query.state !== expectedState || typeof query.code !== 'string') {
      error.value = '登入狀態不一致，請重新登入。'
      return null
    }

    let token: { access_token: string; expires_in: number }
    try {
      const response = await fetch(TOKEN_URL, {
        method: 'POST',
        headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
        body: new URLSearchParams({
          grant_type: 'authorization_code',
          code: query.code,
          client_id: CLIENT_ID,
          redirect_uri: redirectUri(),
          code_verifier: verifier,
        }),
      })

      if (!response.ok) {
        error.value = '無法取得存取權杖，請重新登入。'
        return null
      }

      token = (await response.json()) as { access_token: string; expires_in: number }
    } catch {
      error.value = '無法取得存取權杖，請重新登入。'
      return null
    }

    setToken(token.access_token, token.expires_in)
    await fetchProfile()
    sessionStorage.setItem(LAST_LOGIN_KEY, String(Date.now()))
    return safeReturnPath(returnPath)
  }

  // Single Sign-Out：僅於登出成功（2xx）或 401（後端已無有效會話）時清空狀態並導回登入流程；其他失敗保留原頁並顯示錯誤。
  async function logout() {
    if (isLoggingOut.value) return
    isLoggingOut.value = true
    logoutError.value = null
    try {
      const response = await safeFetch(LOGOUT_URL, { method: 'POST', credentials: 'include' })
      if (isConnectionError(response)) {
        logoutError.value = CONNECTION_ERROR_MESSAGE
        return
      }
      if (!response.ok && response.status !== 401) {
        const body = (await response.json().catch(() => null)) as { detail?: string } | null
        logoutError.value = body?.detail?.trim() || '登出失敗，請稍後再試。'
        return
      }
      clear()
      await startLogin('/applications')
    } finally {
      isLoggingOut.value = false
    }
  }

  // 剛完成登入卻又被 API 回 401，代表重新登入也無法解決（例如 Token 不被 API 接受），此時不能再導向登入，否則會無限迴圈。
  const justLoggedIn = () => Date.now() - Number(sessionStorage.getItem(LAST_LOGIN_KEY) ?? 0) < RELOGIN_GUARD_MS

  return {
    accessToken,
    profile,
    error,
    logoutError,
    isLoggingOut,
    role,
    isSuperAdmin,
    isLoading,
    isAuthenticated,
    displayIdentity,
    setToken,
    clear,
    fetchProfile,
    startLogin,
    completeLogin,
    justLoggedIn,
    logout,
  }
})

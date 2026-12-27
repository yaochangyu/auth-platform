import { computed, ref } from 'vue'
import { useRoute } from 'vue-router'
import type { ProblemDetails, SocialIdentity, SocialProviderName } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'
import { isConnectionError } from '@/lib/connectionError'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''
const BASE = `${API_BASE}/api/v1/member`

// 已綁定的社群帳號管理：列表、綁定、解除（需目前密碼），以及無密碼會員的「設定密碼」（Email 驗證碼）。
export function useSocialIdentities() {
  const route = useRoute()
  const isLoading = ref(false)
  const isSubmitting = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const loadFailed = ref(false)
  const providerError = ref<ProblemDetails | null>(null)
  const identities = ref<SocialIdentity[]>([])
  const providers = ref<SocialProviderName[]>([])
  const hasPassword = ref(true)
  const codeSent = ref(false)
  const passwordSet = ref(false)

  // 綁定完成後由後端導回本頁，以 `social=linked|error` 告知結果。
  const linkResult = computed(() => {
    const status = String(route.query.social ?? '')
    if (status === 'linked') {
      return { ok: true, message: '已綁定社群帳號。' }
    }
    if (status === 'error') {
      return {
        ok: false,
        message: route.query.code === 'already-linked' ? '這個社群帳號已被綁定，無法重複綁定。' : '綁定失敗，請再試一次。',
      }
    }
    return null
  })

  async function request(method: string, path: string, body?: unknown) {
    isSubmitting.value = true
    error.value = null
    try {
      const response = await apiFetch(`${BASE}${path}`, {
        method,
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
      })
      const data = response.status === 204 ? null : await response.json()
      if (!response.ok) {
        error.value = data as ProblemDetails
      }
      return { ok: response.ok, data }
    } finally {
      isSubmitting.value = false
    }
  }

  async function fetchIdentities() {
    isLoading.value = true
    error.value = null
    loadFailed.value = false
    providerError.value = null
    try {
      const response = await apiFetch(`${BASE}/social-identities`, { credentials: 'include' })
      if (response.ok) {
        const data = (await response.json()) as { items: SocialIdentity[]; hasPassword: boolean }
        identities.value = data.items
        hasPassword.value = data.hasPassword
      } else if (isConnectionError(response)) {
        loadFailed.value = true
        error.value = (await response.json()) as ProblemDetails
      }

      const providersRes = await apiFetch(`${API_BASE}/api/v1/auth/external/providers`)
      if (providersRes.ok) {
        providers.value = ((await providersRes.json()) as { providers: SocialProviderName[] }).providers
      } else if (isConnectionError(providersRes)) {
        providerError.value = (await providersRes.json()) as ProblemDetails
      }
    } finally {
      isLoading.value = false
    }
  }

  // 整頁導向發起端點；returnUrl 由後端校驗，完成後回到本頁。
  function link(provider: SocialProviderName) {
    const returnUrl = encodeURIComponent(`${window.location.origin}/social-identities`)
    window.location.assign(`${BASE}/social-identities/${provider}/link?returnUrl=${returnUrl}`)
  }

  async function unlink(provider: SocialProviderName, currentPassword: string) {
    const { ok } = await request('DELETE', `/social-identities/${provider}`, { currentPassword })
    if (ok) {
      await fetchIdentities()
    }
    return ok
  }

  async function sendSetPasswordCode() {
    const { ok } = await request('POST', '/password/set-code')
    codeSent.value = ok
    return ok
  }

  async function setPassword(code: string, newPassword: string, confirmPassword: string) {
    const { ok } = await request('POST', '/password/set', { code, newPassword, confirmPassword })
    if (ok) {
      passwordSet.value = true
      codeSent.value = false
      await fetchIdentities()
    }
    return ok
  }

  return {
    isLoading,
    isSubmitting,
    error,
    loadFailed,
    providerError,
    identities,
    providers,
    hasPassword,
    codeSent,
    passwordSet,
    linkResult,
    fetchIdentities,
    link,
    unlink,
    sendSetPasswordCode,
    setPassword,
  }
}

import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import type { SocialCallbackState, SocialLoginStatus, SocialProviderName } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''
const STATUSES: SocialLoginStatus[] = ['two-factor', 'link-required', 'email-required', 'error']
const ALLOWED_TWO_FACTOR_METHODS = new Set(['totp', 'email-otp', 'recovery-code'])

function parseMethods(raw: string | undefined): string[] {
  if (!raw) return ['totp', 'email-otp', 'recovery-code']
  const parsed = raw
    .split(',')
    .map((m) => m.trim())
    .filter((m) => ALLOWED_TWO_FACTOR_METHODS.has(m))
  return parsed.length > 0 ? parsed : ['totp', 'email-otp', 'recovery-code']
}

function parseDefaultMethod(raw: string | undefined, methods: string[]): 'totp' | 'email-otp' {
  if ((raw === 'totp' || raw === 'email-otp') && methods.includes(raw)) {
    return raw
  }
  return methods.includes('totp') ? 'totp' : 'email-otp'
}

// 登入頁的社群登入：取得已啟用的提供者、導向發起端點（保留 returnUrl），並解讀回呼後的 `social=` 狀態。
export function useSocialLogin() {
  const route = useRoute()
  const store = useAuthStore()
  const providers = ref<SocialProviderName[]>([])

  const callback = computed<SocialCallbackState | null>(() => {
    const status = String(route.query.social ?? '')
    if (!STATUSES.includes(status as SocialLoginStatus)) {
      return null
    }
    const pick = (key: string) => (route.query[key] ? String(route.query[key]) : undefined)
    const methods = status === 'two-factor' ? parseMethods(pick('methods')) : undefined
    const defaultMethod = status === 'two-factor' && methods ? parseDefaultMethod(pick('defaultMethod'), methods) : undefined
    return {
      status: status as SocialLoginStatus,
      provider: pick('provider'),
      code: pick('code'),
      challengeToken: pick('challengeToken'),
      methods,
      defaultMethod,
      ticket: pick('ticket'),
    }
  })

  async function loadProviders() {
    try {
      const response = await apiFetch(`${API_BASE}/api/v1/auth/external/providers`)
      if (response.ok) {
        providers.value = ((await response.json()) as { providers: SocialProviderName[] }).providers
      }
    } catch {
      providers.value = []
    }
  }

  // returnUrl 原樣帶給後端，由後端校驗；前端不自行採用。
  function startLogin(provider: SocialProviderName) {
    const returnUrl = route.query.returnUrl ? `?returnUrl=${encodeURIComponent(String(route.query.returnUrl))}` : ''
    window.location.assign(`${API_BASE}/api/v1/auth/external/${provider}/login${returnUrl}`)
  }

  // 需要第二因子時，把票證交給既有的 2FA 畫面（與密碼登入相同）。
  onMounted(async () => {
    await loadProviders()
    if (callback.value?.status === 'two-factor' && callback.value.challengeToken) {
      store.twoFactorMethods = callback.value.methods ?? ['totp', 'email-otp', 'recovery-code']
      store.twoFactorDefaultMethod = callback.value.defaultMethod ?? 'totp'
      store.twoFactorChallengeToken = callback.value.challengeToken
    }
  })

  return { providers, callback, startLogin }
}

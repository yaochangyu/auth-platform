import { ref } from 'vue'
import type { LoginAttemptDto, LoginAttemptListResponse, ProblemDetails } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

const FAILURE_REASONS: Record<string, string> = {
  'invalid-password': '密碼錯誤',
  'invalid-second-factor': '第二因子驗證失敗',
  backoff: '嘗試過於頻繁',
  'password-disabled': '密碼登入已停用',
  'member-not-active': '帳號尚未啟用',
  'member-suspended': '帳號已停權',
  'password-expired': '密碼已到期',
}

const DEVICE_TYPES: Record<string, string> = {
  desktop: '電腦',
  mobile: '手機',
  tablet: '平板',
}

const LOGIN_METHODS: Record<string, string> = {
  password: '密碼',
  'two-factor': '二階段驗證',
  'trusted-device': '信任裝置',
  reentry: '敏感操作重新輸入密碼',
  google: 'Google',
  microsoft: 'Microsoft',
  line: 'LINE',
  facebook: 'Facebook',
  apple: 'Apple',
}

export function loginMethodText(method: string) {
  return LOGIN_METHODS[method] ?? method
}

export function failureReasonText(reason?: string | null) {
  return reason ? (FAILURE_REASONS[reason] ?? reason) : ''
}

// 查不到地點時顯示「未知」；國家代碼以瀏覽器的 Intl 轉成中文名稱。
export function locationText(attempt: { countryCode?: string | null; city?: string | null }) {
  if (!attempt.countryCode) {
    return '未知'
  }

  const country = new Intl.DisplayNames(['zh-TW'], { type: 'region' }).of(attempt.countryCode) ?? attempt.countryCode
  return attempt.city ? `${country} ${attempt.city}` : country
}

export function deviceText(attempt: { deviceType: string; operatingSystem: string; browser: string }) {
  const parts = [
    DEVICE_TYPES[attempt.deviceType],
    attempt.operatingSystem === 'unknown' ? undefined : attempt.operatingSystem,
    attempt.browser === 'unknown' ? undefined : attempt.browser,
  ].filter(Boolean)
  return parts.length > 0 ? parts.join(' · ') : '未知'
}

export function useLoginHistory() {
  const isLoading = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const attempts = ref<LoginAttemptDto[]>([])

  async function fetchAttempts() {
    isLoading.value = true
    error.value = null

    try {
      const response = await apiFetch(`${API_BASE}/api/v1/member/login-attempts`, {
        credentials: 'include',
      })

      if (response.ok) {
        attempts.value = ((await response.json()) as LoginAttemptListResponse).items
      } else {
        error.value = (await response.json()) as ProblemDetails
      }
    } finally {
      isLoading.value = false
    }
  }

  return { isLoading, error, attempts, fetchAttempts }
}

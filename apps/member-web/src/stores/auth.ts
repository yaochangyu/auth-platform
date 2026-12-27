import { defineStore } from 'pinia'
import { apiFetch } from '@/lib/apiFetch'
import { CONNECTION_ERROR_MESSAGE, isConnectionError } from '@/lib/connectionError'
import { router } from '@/router'
import type {
  CompleteRegistrationRequest,
  CompleteRegistrationResponse,
  LoginRequest,
  LoginResponse,
  MemberProfileResponse,
  ProblemDetails,
  RegisterRequest,
  RegisterResponse,
  TwoFactorChallengeResponse,
} from '@/types/auth'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''
const PASSWORD_EXPIRED_TYPE = 'https://auth.1111.com.tw/errors/password-expired'

// 認證相關狀態的單一真實來源：登入結果、會員 Profile 與表單回饋都在這裡，登出時由 $reset() 一次清空。
export const useAuthStore = defineStore('auth', {
  state: () => ({
    profile: null as MemberProfileResponse | null,
    isLoading: false,
    isSubmitting: false,
    isLoggingOut: false,
    error: null as ProblemDetails | null,
    logoutError: null as string | null,
    registerResult: null as RegisterResponse | null,
    completeRegistrationResult: null as CompleteRegistrationResponse | null,
    loginResult: null as LoginResponse | null,
    // 已啟用 2FA 的會員密碼通過後只拿到待驗證票證（5 分鐘有效），尚未登入。
    twoFactorChallengeToken: null as string | null,
    twoFactorMethods: [] as string[],
    twoFactorDefaultMethod: null as string | null,
    // 密碼到期時登入回應附的短效票證；只放記憶體。
    changeToken: null as string | null,
    passwordExpiredTrigger: null as string | null,
  }),

  getters: {
    isAuthenticated: (state) => state.profile !== null,
  },

  actions: {
    // 回傳是否成功，供 Router Auth Guard 判斷要不要放行；連線失敗時保留既有 profile。
    async fetchProfile(): Promise<'ok' | 'unauthenticated' | 'connection-error'> {
      this.isLoading = true

      try {
        const response = await apiFetch(`${API_BASE}/api/v1/member/profile`, {
          credentials: 'include',
        })

        if (response.ok) {
          this.profile = (await response.json()) as MemberProfileResponse
          return 'ok'
        }

        if (isConnectionError(response)) {
          return 'connection-error'
        }

        this.profile = null
        return 'unauthenticated'
      } catch {
        this.profile = null
        return 'unauthenticated'
      } finally {
        this.isLoading = false
      }
    },

    async register(payload: RegisterRequest): Promise<void> {
      this.isSubmitting = true
      this.error = null
      this.registerResult = null

      try {
        const response = await apiFetch(`${API_BASE}/api/v1/auth/register`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload),
        })
        const data = await response.json()

        if (response.ok) {
          this.registerResult = data as RegisterResponse
        } else {
          this.error = data as ProblemDetails
        }
      } finally {
        this.isSubmitting = false
      }
    },

    async completeRegistration(payload: CompleteRegistrationRequest): Promise<void> {
      this.isSubmitting = true
      this.error = null
      this.completeRegistrationResult = null

      try {
        const response = await apiFetch(`${API_BASE}/api/v1/auth/register/complete`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload),
        })
        const data = await response.json()

        if (response.ok) {
          this.completeRegistrationResult = data as CompleteRegistrationResponse
        } else {
          this.error = data as ProblemDetails
        }
      } finally {
        this.isSubmitting = false
      }
    },

    async login(payload: LoginRequest): Promise<boolean> {
      this.isSubmitting = true
      this.error = null
      this.loginResult = null

      try {
        const response = await apiFetch(`${API_BASE}/api/v1/auth/login`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          credentials: 'include',
          body: JSON.stringify(payload),
        })
        const data = await response.json()

        if (response.status === 202) {
          const challenge = data as TwoFactorChallengeResponse
          this.twoFactorChallengeToken = challenge.challengeToken
          this.twoFactorMethods = challenge.methods
          this.twoFactorDefaultMethod = challenge.defaultMethod
          return false
        }

        if (response.ok) {
          this.loginResult = data as LoginResponse
        } else if (!(await this.handlePasswordExpired(data as ProblemDetails))) {
          this.error = data as ProblemDetails
        }

        return response.ok
      } finally {
        this.isSubmitting = false
      }
    },

    // 安全關鍵：轉址一律使用後端回傳、已校驗過的 returnUrl，嚴禁直接採用前端未校驗的 query 字串。
    // returnUrl 的讀取封裝在此，呼叫端（元件）不需要也不應該知道 query 參數的存在。
    async loginAndRedirect(credentials: Pick<LoginRequest, 'email' | 'password'>): Promise<boolean> {
      const returnUrl = new URLSearchParams(window.location.search).get('returnUrl') ?? undefined
      const ok = await this.login({ ...credentials, returnUrl })
      if (ok) {
        this.finishLogin()
      }
      return ok
    },

    // 登入第二步：票證加上 Authenticator 驗證碼或復原碼；票證逾時（401）須回到輸入密碼。
    // email-otp 須先寄碼（寄碼不消耗票證，每分鐘最多 1 封）。
    async sendLoginEmailOtp(): Promise<boolean> {
      this.error = null
      const response = await apiFetch(`${API_BASE}/api/v1/auth/login/two-factor/email-otp`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'include',
        body: JSON.stringify({ challengeToken: this.twoFactorChallengeToken }),
      })

      if (!response.ok) {
        this.error = (await response.json()) as ProblemDetails
        if (response.status === 401) {
          this.twoFactorChallengeToken = null
        }
      }

      return response.ok
    },

    async completeTwoFactor(secondFactor: { code?: string; recoveryCode?: string; emailCode?: string; trustDevice?: boolean }): Promise<boolean> {
      this.isSubmitting = true
      this.error = null

      try {
        const response = await apiFetch(`${API_BASE}/api/v1/auth/login/two-factor`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          credentials: 'include',
          body: JSON.stringify({ challengeToken: this.twoFactorChallengeToken, ...secondFactor }),
        })
        const data = await response.json()

        if (response.ok) {
          this.loginResult = data as LoginResponse
          this.twoFactorChallengeToken = null
          this.finishLogin()
        } else if (await this.handlePasswordExpired(data as ProblemDetails)) {
          this.twoFactorChallengeToken = null
        } else {
          this.error = data as ProblemDetails
          if (response.status === 401) {
            this.twoFactorChallengeToken = null
          }
        }

        return response.ok
      } finally {
        this.isSubmitting = false
      }
    },

    // 密碼即將到期時先停在登入頁顯示提示（由元件依 loginResult 呈現），否則直接前往目的地。
    finishLogin() {
      if (!this.loginResult?.passwordExpiresAt) {
        window.location.assign(this.loginResult?.returnUrl ?? '/member')
      }
    },

    async handlePasswordExpired(problem: ProblemDetails): Promise<boolean> {
      if (problem.type !== PASSWORD_EXPIRED_TYPE || !problem.changeToken) {
        return false
      }

      this.changeToken = problem.changeToken
      this.passwordExpiredTrigger = problem.details?.trigger ?? null
      await router.push('/password-expired')
      return true
    },

    // 只有登出請求成功（2xx）或 401（後端已無有效會話）時才清空本地狀態；其他失敗時保留登入狀態並回報錯誤。
    async logout(): Promise<boolean> {
      if (this.isLoggingOut) return false
      this.isLoggingOut = true
      this.logoutError = null
      try {
        const response = await apiFetch(`${API_BASE}/api/v1/auth/logout`, {
          method: 'POST',
          credentials: 'include',
        })

        if (isConnectionError(response)) {
          this.logoutError = CONNECTION_ERROR_MESSAGE
          return false
        }

        if (!response.ok && response.status !== 401) {
          const body = (await response.json().catch(() => null)) as { detail?: string } | null
          this.logoutError = body?.detail?.trim() || '登出失敗，請稍後再試。'
          return false
        }

        this.$reset()
        return true
      } finally {
        this.isLoggingOut = false
      }
    },

    async logoutAndRedirect(): Promise<void> {
      if (await this.logout()) {
        window.location.assign('/login')
      }
    },

    // 表單回饋（錯誤、註冊結果）是跨頁共用的狀態，換頁時清掉。
    clearFeedback() {
      this.error = null
      this.logoutError = null
      this.registerResult = null
      this.completeRegistrationResult = null
    },
  },
})

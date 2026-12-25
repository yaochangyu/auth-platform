import type { Router } from 'vue-router'

const TWO_FACTOR_REQUIRED_TYPE = 'https://auth.1111.com.tw/errors/two-factor-required'

/** 攔截全域 fetch 回應：僅當後端回 403 且錯誤類型為 two-factor-required 時導向 /two-factor。 */
export function installTwoFactorInterceptor(router: Router): void {
  const originalFetch = window.fetch.bind(window)
  window.fetch = async (input, init) => {
    const response = await originalFetch(input, init)
    if (response.status === 403) {
      const problem = (await response.clone().json().catch(() => null)) as { type?: string } | null
      if (problem?.type === TWO_FACTOR_REQUIRED_TYPE && router.currentRoute.value.path !== '/two-factor') {
        void router.replace('/two-factor')
      }
    }
    return response
  }
}

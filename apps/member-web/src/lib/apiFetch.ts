import { safeFetch } from '@/lib/connectionError'
import { router } from '@/router'

const TWO_FACTOR_REQUIRED_TYPE = 'https://auth.1111.com.tw/errors/two-factor-required'

/** 共用 API fetch：僅當後端回 403 且錯誤類型為 two-factor-required 時導向 /two-factor（保留 returnUrl）。 */
export async function apiFetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const response = await safeFetch(input, init)
  if (response.status === 403) {
    const problem = (await response.clone().json().catch(() => null)) as {
      type?: string
      returnUrl?: string
    } | null
    if (problem?.type === TWO_FACTOR_REQUIRED_TYPE && router.currentRoute.value.path !== '/two-factor') {
      const query = problem.returnUrl ? { returnUrl: problem.returnUrl } : undefined
      void router.replace({ path: '/two-factor', query })
    }
  }
  return response
}

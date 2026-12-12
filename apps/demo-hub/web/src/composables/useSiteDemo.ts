import { ref } from 'vue'
import type { SiteSessionResponse } from '@/types/demo'

export function useSiteDemo(slug: () => string) {
  const session = ref<SiteSessionResponse | null>(null)
  const isLoading = ref(false)
  const isActing = ref(false)
  const error = ref<string | null>(null)

  async function loadSession(): Promise<void> {
    isLoading.value = true
    error.value = null
    try {
      const res = await fetch(`/api/demo/sites/${encodeURIComponent(slug())}/session`, {
        credentials: 'include',
      })
      if (!res.ok) {
        const data = (await res.json().catch(() => null)) as { title?: string } | null
        throw new Error(data?.title ?? `找不到站台 ${slug()}`)
      }
      session.value = (await res.json()) as SiteSessionResponse
    } catch (err) {
      error.value = err instanceof Error ? err.message : '載入站台狀態失敗。'
    } finally {
      isLoading.value = false
    }
  }

  function startSsoLogin(scopes: string[]): void {
    const params = new URLSearchParams()
    if (scopes.length > 0) {
      params.set('scopes', scopes.join(' '))
    }
    const query = params.toString()
    window.location.assign(`/sites/${encodeURIComponent(slug())}/login${query ? `?${query}` : ''}`)
  }

  async function postAction(action: 'userinfo' | 'refresh' | 'revoke' | 'logout'): Promise<void> {
    isActing.value = true
    error.value = null
    try {
      const res = await fetch(`/api/demo/sites/${encodeURIComponent(slug())}/${action}`, {
        method: 'POST',
        credentials: 'include',
      })
      if (action === 'logout') {
        await loadSession()
        return
      }
      if (!res.ok) {
        const data = (await res.json().catch(() => null)) as { title?: string } | null
        throw new Error(data?.title ?? `操作失敗（HTTP ${res.status}）`)
      }
      session.value = (await res.json()) as SiteSessionResponse
    } catch (err) {
      error.value = err instanceof Error ? err.message : '操作失敗。'
    } finally {
      isActing.value = false
    }
  }

  return {
    session,
    isLoading,
    isActing,
    error,
    loadSession,
    startSsoLogin,
    callUserInfo: () => postAction('userinfo'),
    refreshToken: () => postAction('refresh'),
    revokeToken: () => postAction('revoke'),
    logoutSite: () => postAction('logout'),
  }
}

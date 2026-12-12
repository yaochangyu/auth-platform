import { ref } from 'vue'
import type {
  CreateSitePayload,
  DemoHubConfig,
  DemoSite,
  ProvisionSitePayload,
  UpdateSitePayload,
} from '@/types/demo'

async function extractErrorMessage(response: Response): Promise<string> {
  try {
    const data = (await response.json()) as {
      title?: string
      detail?: string
      errors?: Record<string, string[]>
    }
    if (data.errors) {
      const first = Object.values(data.errors).flat()[0]
      if (first) return first
    }
    return data.title ?? data.detail ?? `請求失敗（HTTP ${response.status}）`
  } catch {
    return `請求失敗（HTTP ${response.status}）`
  }
}

export function useDemoHub() {
  const config = ref<DemoHubConfig | null>(null)
  const sites = ref<DemoSite[]>([])
  const isLoading = ref(false)
  const error = ref<string | null>(null)

  async function refreshAll(): Promise<void> {
    isLoading.value = true
    error.value = null
    try {
      const [cfgRes, sitesRes] = await Promise.all([
        fetch('/api/demo/config', { credentials: 'include' }),
        fetch('/api/demo/sites', { credentials: 'include' }),
      ])
      if (!cfgRes.ok) throw new Error(await extractErrorMessage(cfgRes))
      if (!sitesRes.ok) throw new Error(await extractErrorMessage(sitesRes))
      config.value = (await cfgRes.json()) as DemoHubConfig
      sites.value = (await sitesRes.json()) as DemoSite[]
    } catch (err) {
      error.value = err instanceof Error ? err.message : '載入資料失敗。'
    } finally {
      isLoading.value = false
    }
  }

  function linkDeveloperAccount(): void {
    window.location.assign('/auth/developer/login')
  }

  async function unlinkDeveloperAccount(): Promise<void> {
    await fetch('/api/demo/developer/logout', { method: 'POST', credentials: 'include' })
    await refreshAll()
  }

  async function createSite(payload: CreateSitePayload): Promise<DemoSite> {
    const res = await fetch('/api/demo/sites', {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    })
    if (!res.ok) throw new Error(await extractErrorMessage(res))
    const created = (await res.json()) as DemoSite
    await refreshAll()
    return created
  }

  async function provisionSite(payload: ProvisionSitePayload): Promise<DemoSite> {
    const res = await fetch('/api/demo/sites/provision', {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    })
    if (!res.ok) throw new Error(await extractErrorMessage(res))
    const created = (await res.json()) as DemoSite
    await refreshAll()
    return created
  }

  async function updateSite(slug: string, payload: UpdateSitePayload): Promise<DemoSite> {
    const res = await fetch(`/api/demo/sites/${encodeURIComponent(slug)}`, {
      method: 'PUT',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    })
    if (!res.ok) throw new Error(await extractErrorMessage(res))
    const updated = (await res.json()) as DemoSite
    await refreshAll()
    return updated
  }

  async function deleteSite(slug: string): Promise<void> {
    const res = await fetch(`/api/demo/sites/${encodeURIComponent(slug)}`, {
      method: 'DELETE',
      credentials: 'include',
    })
    if (!res.ok) throw new Error(await extractErrorMessage(res))
    await refreshAll()
  }

  return {
    config,
    sites,
    isLoading,
    error,
    refreshAll,
    linkDeveloperAccount,
    unlinkDeveloperAccount,
    createSite,
    provisionSite,
    updateSite,
    deleteSite,
  }
}

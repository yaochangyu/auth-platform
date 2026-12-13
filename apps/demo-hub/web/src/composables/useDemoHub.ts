import { ref } from 'vue'
import type {
  CreateSitePayload,
  DemoHubConfig,
  DemoSite,
  DeveloperApplicationStatus,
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
  const applicationStatuses = ref<Record<string, DeveloperApplicationStatus>>({})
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

  async function fetchApplicationStatus(slug: string): Promise<DeveloperApplicationStatus> {
    error.value = null
    const res = await fetch(`/api/demo/sites/${encodeURIComponent(slug)}/application-status`, {
      credentials: 'include',
    })
    if (!res.ok) {
      const msg = await extractErrorMessage(res)
      error.value = msg
      throw new Error(msg)
    }
    const status = (await res.json()) as DeveloperApplicationStatus
    applicationStatuses.value = { ...applicationStatuses.value, [slug]: status }
    return status
  }

  async function issueSiteSecret(slug: string): Promise<DemoSite> {
    error.value = null
    const res = await fetch(`/api/demo/sites/${encodeURIComponent(slug)}/issue-secret`, {
      method: 'POST',
      credentials: 'include',
    })
    if (!res.ok) {
      const msg = await extractErrorMessage(res)
      error.value = msg
      throw new Error(msg)
    }
    const updated = (await res.json()) as DemoSite
    await refreshAll()
    return updated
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
    applicationStatuses,
    isLoading,
    error,
    refreshAll,
    linkDeveloperAccount,
    unlinkDeveloperAccount,
    createSite,
    provisionSite,
    fetchApplicationStatus,
    issueSiteSecret,
    updateSite,
    deleteSite,
  }
}

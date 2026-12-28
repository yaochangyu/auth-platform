import { ref } from 'vue'
import { apiRequest, problemOf } from '@/composables/useApi'
import type { ActivityLogListResponse, ProblemDetails } from '@/types/application'

export function useActivityLogs(applicationId: string) {
  const isLoading = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const logs = ref<ActivityLogListResponse>({ items: [], total: 0, page: 1, pageSize: 20 })

  async function fetchLogs(page = 1, pageSize = 20) {
    isLoading.value = true
    error.value = null
    try {
      const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
      const response = await apiRequest(`/api/v1/applications/${encodeURIComponent(applicationId)}/activity-logs?${params}`)
      if (response.ok) {
        logs.value = (await response.json()) as ActivityLogListResponse
      } else {
        error.value = await problemOf(response)
      }
    } catch {
      // 200 但不是 JSON（例如 Proxy 回的錯誤頁）時不能顯示成「尚無變更紀錄」。
      error.value = { title: '發生未預期的錯誤，請稍後再試。', status: 0 }
    } finally {
      isLoading.value = false
    }
  }

  return { isLoading, error, logs, fetchLogs }
}

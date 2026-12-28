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
    } finally {
      isLoading.value = false
    }
  }

  return { isLoading, error, logs, fetchLogs }
}

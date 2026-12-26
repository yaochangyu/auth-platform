import { ref } from 'vue'
import { apiRequest, problemOf } from '@/composables/useApi'
import type { FailedEmailList } from '@/types/admin'
import type { ProblemDetails } from '@/types/problem'

export function useFailedEmails() {
  const isLoading = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const emails = ref<FailedEmailList>({ items: [], total: 0, page: 1, pageSize: 50 })

  async function fetchEmails(page: number) {
    isLoading.value = true
    error.value = null
    try {
      const response = await apiRequest(`/api/v1/admin/failed-emails?page=${page}&pageSize=50`)
      if (response.ok) {
        emails.value = (await response.json()) as FailedEmailList
      } else {
        error.value = await problemOf(response)
      }
    } finally {
      isLoading.value = false
    }
  }

  return { isLoading, error, emails, fetchEmails }
}

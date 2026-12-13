import { ref } from 'vue'
import type { ProblemDetails, SessionDto } from '@/types/auth'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

export function useDevices() {
  const isLoading = ref(false)
  const isRevoking = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const devices = ref<SessionDto[]>([])

  async function fetchDevices() {
    isLoading.value = true
    error.value = null

    try {
      const response = await fetch(`${API_BASE}/api/v1/member/sessions`, { credentials: 'include' })

      if (response.ok) {
        devices.value = ((await response.json()) as { items: SessionDto[] }).items
      } else {
        error.value = (await response.json()) as ProblemDetails
      }
    } finally {
      isLoading.value = false
    }
  }

  async function revokeDevice(sessionId: string) {
    isRevoking.value = true
    error.value = null

    try {
      const response = await fetch(`${API_BASE}/api/v1/member/sessions/${sessionId}`, {
        method: 'DELETE',
        credentials: 'include',
      })

      if (response.ok) {
        devices.value = devices.value.filter((device) => device.sessionId !== sessionId)
      } else {
        error.value = (await response.json()) as ProblemDetails
      }

      return response.ok
    } finally {
      isRevoking.value = false
    }
  }

  return { isLoading, isRevoking, error, devices, fetchDevices, revokeDevice }
}

import { ref } from 'vue'
import type { ProblemDetails, SessionDto } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

export function useDevices() {
  const isLoading = ref(false)
  const isRevoking = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const logoutAllError = ref<ProblemDetails | null>(null)
  const logoutAllMessage = ref<string | null>(null)
  const devices = ref<SessionDto[]>([])

  async function fetchDevices() {
    isLoading.value = true
    error.value = null

    try {
      const response = await apiFetch(`${API_BASE}/api/v1/member/sessions`, { credentials: 'include' })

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
      const response = await apiFetch(`${API_BASE}/api/v1/member/sessions/${sessionId}`, {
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

  async function logoutAllDevices(currentPassword: string) {
    isRevoking.value = true
    logoutAllError.value = null
    logoutAllMessage.value = null

    try {
      const response = await apiFetch(`${API_BASE}/api/v1/member/sessions/logout-all`, {
        method: 'POST',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ currentPassword }),
      })
      const data = await response.json()

      if (response.ok) {
        devices.value = devices.value.filter((device) => device.isCurrent)
        logoutAllMessage.value = (data as { message: string }).message
      } else {
        logoutAllError.value = data as ProblemDetails
      }

      return response.ok
    } finally {
      isRevoking.value = false
    }
  }

  function clearLogoutAllError() {
    logoutAllError.value = null
  }

  return { isLoading, isRevoking, error, logoutAllError, logoutAllMessage, devices, fetchDevices, revokeDevice, logoutAllDevices, clearLogoutAllError }
}

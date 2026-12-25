import { ref } from 'vue'
import { apiRequest, problemOf } from '@/composables/useApi'
import type {
  Administrator,
  CreateEmployeeRequestPayload,
  CreateEmployeeResponse,
  EmailInUseOccupier,
  MemberReinstatementResponse,
  MemberSuspensionResponse,
} from '@/types/admin'
import type { ProblemDetails } from '@/types/problem'

// 這組端點由 identity-api 提供（同源代理）。
const BASE = '/api/v1/admin/members'
const EMPLOYEES_BASE = '/api/v1/admin/employees'

export function useAdminMembers() {
  const isLoading = ref(false)
  const isSaving = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const members = ref<Administrator[] | null>(null)

  async function run(path: string, init?: RequestInit): Promise<Response | null> {
    error.value = null
    const response = await apiRequest(path, init)
    if (response.ok) {
      return response
    }

    error.value = await problemOf(response)
    return null
  }

  async function search(email: string) {
    members.value = null
    isLoading.value = true
    try {
      const response = await run(`${BASE}?${new URLSearchParams({ email })}`)
      if (response) {
        members.value = ((await response.json()) as { items: Administrator[] }).items
      }
    } finally {
      isLoading.value = false
    }
  }

  async function postAction<T>(path: string, body: Record<string, unknown>): Promise<T | null> {
    isSaving.value = true
    try {
      const response = await run(path, { method: 'POST', body: JSON.stringify(body) })
      return response ? ((await response.json()) as T) : null
    } finally {
      isSaving.value = false
    }
  }

  const suspend = (memberId: string, currentPassword: string, reason: string) =>
    postAction<MemberSuspensionResponse>(`${BASE}/suspensions`, { memberId, currentPassword, reason })

  const reinstate = (memberId: string, currentPassword: string, reason?: string) =>
    postAction<MemberReinstatementResponse>(`${BASE}/reinstatements`, {
      memberId,
      currentPassword,
      ...(reason?.trim() ? { reason: reason.trim() } : {}),
    })

  async function createEmployee(
    payload: CreateEmployeeRequestPayload,
  ): Promise<{ created?: CreateEmployeeResponse; occupier?: EmailInUseOccupier }> {
    error.value = null
    isSaving.value = true
    try {
      const response = await apiRequest(EMPLOYEES_BASE, { method: 'POST', body: JSON.stringify(payload) })
      if (response.ok) {
        return { created: (await response.json()) as CreateEmployeeResponse }
      }

      const problem = await problemOf(response)
      const ext = problem as unknown as Record<string, unknown>
      if (response.status === 409 && problem.type?.endsWith('/email-in-use') && typeof ext.memberId === 'string') {
        const occupier: EmailInUseOccupier = {
          memberId: ext.memberId,
          memberStatus: ext.memberStatus as EmailInUseOccupier['memberStatus'],
          role: ext.role as EmailInUseOccupier['role'],
          emailVerified: Boolean(ext.emailVerified),
        }
        error.value = problem
        return { occupier }
      }

      error.value = problem
      return {}
    } finally {
      isSaving.value = false
    }
  }

  const clearError = () => {
    error.value = null
  }

  return { isLoading, isSaving, error, members, search, suspend, reinstate, createEmployee, clearError }
}

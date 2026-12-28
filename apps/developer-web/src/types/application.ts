import type { OAuthClientRequest } from '@/types/oauthClient'

export type ApplicationStatus = 'Active' | 'PendingReview' | 'Suspended' | 'Rejected'
export type FieldChangeStatus = 'None' | 'PendingReview' | 'Rejected'
export type MemberConsentField =
  | 'nickname'
  | 'email'
  | 'birthday'
  | 'education'
  | 'job_title'
  | 'address'
  | 'phone_number'

export const MEMBER_CONSENT_FIELDS: ReadonlyArray<{ field: MemberConsentField; label: string }> = [
  { field: 'nickname', label: '暱稱' },
  { field: 'email', label: 'Email' },
  { field: 'birthday', label: '生日' },
  { field: 'education', label: '學歷' },
  { field: 'job_title', label: '職稱' },
  { field: 'address', label: '通訊地址' },
  { field: 'phone_number', label: '手機號碼' },
]

export interface FieldConsentItem {
  field: MemberConsentField
  required: boolean
  purpose: string
}

export interface ApplicationRequest {
  name: string
  description: string
  contactEmail: string
  logoUrl: string | null
  homepageUrl: string | null
  purpose: string
  organizationName: string | null
}

export interface CreateApplicationRequest extends ApplicationRequest {
  oauthClient: OAuthClientRequest
  fieldConsents?: FieldConsentItem[]
}

export interface ApplicationDto extends ApplicationRequest {
  id: string
  clientId: string
  reviewComment: string | null
  reviewedAt: string | null
  status: ApplicationStatus
  approvedFieldConsents: FieldConsentItem[]
  pendingFieldConsents: FieldConsentItem[]
  fieldChangeStatus: FieldChangeStatus
  fieldChangeReviewComment: string | null
  activeMemberCount: number
  createdAt: string
  updatedAt: string
}

export type DeveloperActivityAction =
  | 'application.secret_issue'
  | 'application.secret_revoke'
  | 'application.api_key_issue'
  | 'application.api_key_revoke'
  | 'application.oauth_config_update'
  | 'application.suspend'

export interface ActivityLogItem {
  id: number
  occurredAt: string
  action: DeveloperActivityAction
  summary: string
  actor: string
}

export interface ActivityLogListResponse {
  items: ActivityLogItem[]
  total: number
  page: number
  pageSize: number
}

export interface ApplicationListResponse {
  items: ApplicationDto[]
}

export interface ProblemDetails {
  type?: string
  title: string
  status: number
  errors?: Record<string, string[]>
}

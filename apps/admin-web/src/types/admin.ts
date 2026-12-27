export type ApplicationStatus = 'Active' | 'PendingReview' | 'Suspended' | 'Rejected'
export type FieldChangeStatus = 'None' | 'PendingReview' | 'Rejected'
export type FieldChangeDecision = 'Approve' | 'Reject'
export type MemberStatus = 'Pending' | 'Active' | 'Suspended'
export type OAuthClientType = 'Public' | 'Confidential'

export type MemberConsentField =
  | 'nickname'
  | 'email'
  | 'birthday'
  | 'education'
  | 'job_title'
  | 'address'
  | 'phone_number'

export interface FieldConsentItem {
  field: MemberConsentField
  required: boolean
  purpose: string
}

export const FIELD_CONSENT_LABELS: Record<MemberConsentField, string> = {
  nickname: '暱稱',
  email: 'Email',
  birthday: '生日',
  education: '學歷',
  job_title: '職稱',
  address: '通訊地址',
  phone_number: '手機號碼',
}

export interface AdminApplication {
  id: string
  ownerMemberId: string
  ownerStatus: MemberStatus
  clientId: string
  name: string
  description: string
  contactEmail: string
  logoUrl: string | null
  homepageUrl: string | null
  purpose: string
  organizationName: string | null
  reviewComment: string | null
  reviewedAt: string | null
  clientType: OAuthClientType | null
  redirectUris: string[]
  postLogoutRedirectUris: string[]
  scopes: string[]
  status: ApplicationStatus
  approvedFieldConsents: FieldConsentItem[]
  pendingFieldConsents: FieldConsentItem[]
  fieldChangeStatus: FieldChangeStatus
  fieldChangeReviewComment: string | null
  reviewVersion: string
  createdAt: string
  updatedAt: string
}

export interface AdminApplicationList {
  items: AdminApplication[]
  total: number
  page: number
  pageSize: number
}

export interface CircuitBreakerResult {
  revokedApiKeys: number
  revokedAuthorizations: number
  revokedTokens: number
}

export interface StatusChangeResponse {
  application: AdminApplication
  circuitBreaker: CircuitBreakerResult | null
}

export interface AuditLog {
  id: number
  occurredAt: string
  actorMemberId: string
  actorEmail: string | null
  actorAuthSource: AuthSource | null
  clientIp: string
  action: string
  targetType: string
  targetId: string
  targetEmail: string | null
  targetAuthSource: AuthSource | null
  before: Record<string, unknown> | null
  after: Record<string, unknown> | null
  details: Record<string, unknown> | null
}

export interface AuditLogList {
  items: AuditLog[]
  total: number
  page: number
  pageSize: number
}

export type PlatformRole = 'member' | 'employee' | 'admin' | 'super_admin'
export type AuthSource = 'database' | 'ldap'

export interface Administrator {
  memberId: string
  email: string
  displayName: string
  status: MemberStatus
  role: PlatformRole
  authSource: AuthSource
  isAdministrator: boolean
  createdAt: string
}

export interface SuspendedApplicationSummary {
  id: string
  name: string
  clientId: string
}

export interface MemberSuspensionResponse {
  member: Administrator
  suspendedApplications: SuspendedApplicationSummary[]
  circuitBreaker: CircuitBreakerResult
  directorySynced: boolean
}

export interface MemberReinstatementResponse {
  member: Administrator
  suspendedApplications: SuspendedApplicationSummary[]
}

export interface CreateEmployeeRequestPayload {
  email: string
  displayName: string
  currentPassword: string
  releaseUnverifiedMemberId?: string
}

export interface CreateEmployeeResponse {
  member: Administrator
  temporaryPassword: string
}

export interface EmailInUseOccupier {
  memberId: string
  memberStatus: MemberStatus
  role: PlatformRole
  emailVerified: boolean
}

export interface ResetEmployeePasswordResponse {
  member: Administrator
  temporaryPassword: string
}

export interface ChangeEmployeeEmailRequestPayload {
  memberId: string
  newEmail: string
  currentPassword: string
  releaseUnverifiedMemberId?: string
}

export interface ChangeEmployeeEmailResponse {
  member: Administrator
  directorySynced: boolean
}

export interface FailedEmail {
  id: string
  toEmail: string
  subject: string
  status: 'Retrying' | 'Exhausted'
  attemptCount: number
  maxRetries: number
  createdAt: string
  lastAttemptAt: string | null
}

export interface FailedEmailList {
  items: FailedEmail[]
  total: number
  page: number
  pageSize: number
}

import type { OAuthClientRequest } from '@/types/oauthClient'

export type ApplicationStatus = 'Active' | 'PendingReview' | 'Suspended' | 'Rejected'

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
}

export interface ApplicationDto extends ApplicationRequest {
  id: string
  clientId: string
  reviewComment: string | null
  reviewedAt: string | null
  status: ApplicationStatus
  createdAt: string
  updatedAt: string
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

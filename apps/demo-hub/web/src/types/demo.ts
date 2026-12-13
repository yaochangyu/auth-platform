export interface DemoSite {
  id: string
  slug: string
  name: string
  description: string
  accentColor: string
  clientId: string
  hasSecret: boolean
  developerApplicationId: string | null
  redirectUri: string
  defaultScopes: string[]
  isSeeded: boolean
  createdAt: string
  updatedAt: string
}

export interface DeveloperLinkStatus {
  connected: boolean
  email: string | null
  nickname: string | null
  sub: string | null
  expiresAt: string | null
}

export interface DemoHubConfig {
  publicBaseUrl: string
  authPublicBaseUrl: string
  memberWebPublicBaseUrl: string
  developerWebPublicBaseUrl: string
  adminWebPublicBaseUrl: string
  mailpitPublicUrl: string
  smspitPublicUrl: string
  devHubClientId: string
  devHubRedirectUri: string
  developer: DeveloperLinkStatus
}

export interface DecodedJwt {
  header: Record<string, unknown>
  payload: Record<string, unknown>
}

export interface SiteTokenSnapshot {
  tokenType: string | null
  scope: string | null
  expiresIn: number | null
  expiresAt: string | null
  hasRefreshToken: boolean
  accessTokenPreview: string | null
  accessTokenDecoded: DecodedJwt | null
  idTokenDecoded: DecodedJwt | null
}

export interface OAuthTraceStep {
  step: string
  method: string
  endpoint: string
  statusCode: number | null
  timestamp: string
  detail: unknown
}

export interface SiteSessionResponse {
  site: DemoSite
  authenticated: boolean
  lastError: string | null
  tokens: SiteTokenSnapshot | null
  userInfo: Record<string, unknown> | null
  lastCodeVerifier: string | null
  lastCodeChallenge: string | null
  lastAuthorizeUrl: string | null
  trace: OAuthTraceStep[]
}

export interface CreateSitePayload {
  slug: string
  name: string
  description: string
  accentColor: string
  clientId: string
  clientSecret: string
  defaultScopes: string[]
}

export interface UpdateSitePayload {
  name: string
  description: string
  accentColor: string
  clientId: string
  clientSecret: string | null
  defaultScopes: string[]
}

export interface ProvisionSitePayload {
  slug: string
  name: string
  description: string
  purpose: string
  organizationName: string | null
  accentColor: string
  defaultScopes: string[]
}

export interface DeveloperApplicationStatus {
  status: 'Active' | 'PendingReview' | 'Suspended' | 'Rejected' | string
  reviewComment: string | null
  reviewedAt: string | null
}

export interface EmailInboxItem {
  id: string
  to: string
  subject: string
  createdAt: string
  snippet: string
  actionLinks: string[]
}

export interface SmsInboxItem {
  id: string
  to: string
  message: string
  createdAt: string
  otp: string | null
}

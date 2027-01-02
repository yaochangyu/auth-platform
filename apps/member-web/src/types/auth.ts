export type MemberStatus = 'Pending' | 'Active' | 'Suspended'

export interface RegisterRequest {
  email: string
}

export interface RegisterResponse {
  message: string
}

export interface CompleteRegistrationRequest {
  verificationToken: string
  password: string
  confirmPassword: string
  displayName: string
  phoneNumber?: string | null
}

export interface CompleteRegistrationResponse {
  memberId: string
  email: string
  status: MemberStatus
  message: string
}

export interface VerifyEmailResponse {
  memberId: string
  email: string
  status: MemberStatus
  message: string
}

export interface LoginRequest {
  email: string
  password: string
  returnUrl?: string | null
}

export interface LoginResponse {
  memberId: string
  email: string
  displayName: string
  status: MemberStatus
  returnUrl?: string | null
  // 只在密碼即將到期（14 天內）時有值。
  passwordExpiresAt?: string | null
}

export interface PasswordStatus {
  hasPassword: boolean
  expiresAt?: string | null
  expiringSoon: boolean
  expired: boolean
  // 目前這個 Session 是否必須先改密碼。
  changeRequired: boolean
}

export interface LogoutResponse {
  message: string
}

export interface ForgotPasswordRequest {
  email: string
}

export interface ForgotPasswordResponse {
  message: string
}

export interface ResetPasswordRequest {
  verificationToken: string
  newPassword: string
  confirmPassword: string
}

export interface ResetPasswordResponse {
  message: string
}

export interface MemberProfileResponse {
  id: string
  email: string
  displayName: string
  status: MemberStatus
  authSource: 'database' | 'ldap'
  emailVerifiedAt?: string | null
  createdAt: string
  updatedAt?: string | null
}

export interface ChangePasswordRequest {
  currentPassword: string
  newPassword: string
  confirmPassword: string
}

export interface ChangePasswordResponse {
  message: string
}

export interface ConnectedAppFieldConsentDto {
  field: string
  label: string
  required: boolean
  purpose: string
}

export interface ConnectedAppDto {
  appId: string
  appName: string
  appIdentifier: string
  logoUrl?: string | null
  scopes: string[]
  authorizedAt: string
  lastUsedAt?: string | null
  consentedFields: ConnectedAppFieldConsentDto[]
}

export interface ConnectedAppListResponse {
  items: ConnectedAppDto[]
  totalCount: number
}

export interface LoginAttemptDto {
  occurredAt: string
  succeeded: boolean
  failureReason?: string | null
  method: string
  ipAddress: string
  countryCode?: string | null
  city?: string | null
  deviceType: string
  operatingSystem: string
  browser: string
}

export interface LoginAttemptListResponse {
  items: LoginAttemptDto[]
}

export interface SessionDto {
  sessionId: string
  isCurrent: boolean
  createdAt: string
  lastSeenAt: string
  countryCode?: string | null
  city?: string | null
  deviceType: string
  operatingSystem: string
  browser: string
}

export interface ProblemDetails {
  type: string
  title: string
  status: number
  detail?: string
  errors?: Record<string, string[]>
  retryAfterSeconds?: number
  // password-expired 時附帶。
  changeToken?: string
  returnUrl?: string | null
  details?: { trigger?: string }
}

export interface ConsentScopeDto {
  name: string
  description: string
}

export interface FieldConsentItemDto {
  field: string
  label: string
  required: boolean
  purpose: string
  isFilled: boolean
}

export interface ConsentDetailsResponse {
  applicationName: string
  scopes: ConsentScopeDto[]
  fields: FieldConsentItemDto[]
}

export interface ConfirmEmailChangeResponse {
  memberId: string
  email: string
  message: string
}

export interface TwoFactorStatus {
  enabled: boolean
  totpEnabled: boolean
  emailOtpEnabled: boolean
  // 只綁 Email 驗證碼時，信箱被盜可同時通過密碼重設與第二因子，介面須揭露。
  emailOtpOnly: boolean
  recoveryCodesRemaining: number
}

export interface TotpSetup {
  secret: string
  otpauthUri: string
}

export interface TwoFactorChallengeResponse {
  twoFactorRequired: boolean
  challengeToken: string
  expiresInSeconds: number
  methods: string[]
  defaultMethod: 'totp' | 'email-otp'
}

// 社群登入：後端回報已啟用的提供者；回呼後以 `social=` 查詢字串告知結果。
export type SocialProviderName = 'google' | 'microsoft' | 'line' | 'facebook' | 'apple'

export type SocialLoginStatus = 'two-factor' | 'link-required' | 'email-required' | 'error'

export interface SocialCallbackState {
  status: SocialLoginStatus
  provider?: string
  code?: string
  challengeToken?: string
  methods?: string[]
  defaultMethod?: 'totp' | 'email-otp'
  ticket?: string
}

// 會員中心「已綁定的社群帳號」。
export interface SocialIdentity {
  provider: SocialProviderName
  linkedAt: string
  lastLoginAt: string | null
}

export interface SocialIdentityList {
  items: SocialIdentity[]
  hasPassword: boolean
}

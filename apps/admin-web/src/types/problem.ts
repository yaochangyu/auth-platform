export interface ProblemDetails {
  type?: string
  title: string
  status: number
  retryAfterSeconds?: number
  errors?: Record<string, string[]>
}

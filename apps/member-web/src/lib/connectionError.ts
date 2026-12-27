const failed = new WeakSet<Response>()

export const CONNECTION_ERROR_MESSAGE = '無法連線，請檢查網路後再試一次'
export const isConnectionError = (response: Response) => failed.has(response)

export async function safeFetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  try {
    return await fetch(input, init)
  } catch {
    const problem = { type: 'about:blank', title: CONNECTION_ERROR_MESSAGE, status: 0 }
    const response = new Response(JSON.stringify(problem), {
      status: 503,
      headers: { 'Content-Type': 'application/problem+json' },
    })
    failed.add(response)
    return response
  }
}

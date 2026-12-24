// query 帶來的 returnUrl 不可直接採用：只放行站內路徑、.1111.com.tw，以及與本站同主機（本機示範環境的授權端在另一個埠）。
export function safeReturnUrl(value: unknown, fallback = '/member'): string {
  if (typeof value !== 'string' || value === '') {
    return fallback
  }

  try {
    const url = new URL(value, window.location.origin)
    const trusted =
      url.hostname === window.location.hostname || url.hostname === '1111.com.tw' || url.hostname.endsWith('.1111.com.tw')
    return trusted && (url.protocol === 'https:' || url.protocol === 'http:') ? url.href : fallback
  } catch {
    return fallback
  }
}

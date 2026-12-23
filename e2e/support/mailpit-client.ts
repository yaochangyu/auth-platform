import { poll } from './poll'

export const MAILPIT_URL = `http://127.0.0.1:${process.env.E2E_MAILPIT_PORT ?? 8025}/api/v1`

export class MailpitClient {
  constructor(private base = MAILPIT_URL) {}

  /** 依收件者（與可選主旨）輪詢信件，從內文萃取 token=XXXX */
  async waitForToken(to: string, subject?: string, timeoutMs?: number): Promise<string> {
    const query = `to:${to}` + (subject ? ` subject:"${subject}"` : '')
    return poll(async () => {
      const res = await fetch(`${this.base}/search?query=${encodeURIComponent(query)}`)
      const { messages } = (await res.json()) as { messages: { ID: string }[] }
      if (!messages?.length) return undefined
      const msg = (await (await fetch(`${this.base}/message/${messages[0].ID}`)).json()) as { Text?: string; HTML?: string }
      const body = msg.Text || msg.HTML || ''
      return /token=([\w-]+)/.exec(body)?.[1]
    }, `${to} 的信件 token`, timeoutMs)
  }

  async clearMessages(): Promise<void> {
    await fetch(`${this.base}/messages`, { method: 'DELETE' })
  }
}

import { poll } from './poll'
import { e2ePort } from './isolation-guard'

export const MAILPIT_URL = `http://127.0.0.1:${e2ePort('E2E_MAILPIT_PORT')}/api/v1`

export class MailpitClient {
  constructor(private base = MAILPIT_URL) {}

  /** 依收件者（與可選主旨）輪詢信件，從內文萃取 token=XXXX */
  waitForToken(to: string, subject?: string, timeoutMs?: number): Promise<string> {
    return this.waitForMatch(to, /token=([\w-]+)/, `${to} 的信件 token`, subject, timeoutMs)
  }

  /** 依收件者（與可選主旨）輪詢信件，從內文萃取 6 位數驗證碼 */
  waitForCode(to: string, subject?: string, timeoutMs?: number): Promise<string> {
    return this.waitForMatch(to, /驗證碼為[：:]\s*(\d{6})/, `${to} 的信件驗證碼`, subject, timeoutMs)
  }

  private async waitForMatch(
    to: string,
    pattern: RegExp,
    label: string,
    subject?: string,
    timeoutMs?: number,
  ): Promise<string> {
    const query = `to:${to}` + (subject ? ` subject:"${subject}"` : '')
    return poll(async () => {
      const res = await fetch(`${this.base}/search?query=${encodeURIComponent(query)}`)
      const { messages } = (await res.json()) as { messages: { ID: string }[] }
      if (!messages?.length) return undefined
      for (const summary of messages) {
        const msg = (await (await fetch(`${this.base}/message/${summary.ID}`)).json()) as { Text?: string; HTML?: string }
        const body = msg.Text || msg.HTML || ''
        const match = pattern.exec(body)?.[1]
        if (match) return match
      }
      return undefined
    }, label, timeoutMs)
  }

  /** 依收件者與主旨輪詢，回傳整封信 */
  waitForMessage(to: string, subject: string): Promise<{ From: { Name: string }; Text: string }> {
    const query = `to:${to} subject:"${subject}"`
    return poll(async () => {
      const res = await fetch(`${this.base}/search?query=${encodeURIComponent(query)}`)
      const { messages } = (await res.json()) as { messages: { ID: string }[] }
      if (!messages?.length) return undefined
      return (await (await fetch(`${this.base}/message/${messages[0].ID}`)).json()) as { From: { Name: string }; Text: string }
    }, `${to} 的「${subject}」信件`)
  }

  async clearMessages(): Promise<void> {
    await fetch(`${this.base}/messages`, { method: 'DELETE' })
  }
}

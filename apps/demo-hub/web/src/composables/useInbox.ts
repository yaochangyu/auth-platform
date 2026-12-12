import { ref } from 'vue'
import type { EmailInboxItem, SmsInboxItem } from '@/types/demo'

export function useInbox() {
  const emails = ref<EmailInboxItem[]>([])
  const smsList = ref<SmsInboxItem[]>([])
  const isLoading = ref(false)
  const error = ref<string | null>(null)

  async function fetchInbox(): Promise<void> {
    isLoading.value = true
    error.value = null
    try {
      const [emailRes, smsRes] = await Promise.all([
        fetch('/api/demo/inbox/emails'),
        fetch('/api/demo/inbox/sms'),
      ])
      if (!emailRes.ok || !smsRes.ok) {
        throw new Error('讀取虛擬信箱或簡訊閘道失敗。')
      }
      emails.value = (await emailRes.json()) as EmailInboxItem[]
      smsList.value = (await smsRes.json()) as SmsInboxItem[]
    } catch (err) {
      error.value = err instanceof Error ? err.message : '讀取失敗。'
    } finally {
      isLoading.value = false
    }
  }

  return {
    emails,
    smsList,
    isLoading,
    error,
    fetchInbox,
  }
}

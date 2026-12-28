import { ref } from 'vue'

// http 等不安全來源沒有 navigator.clipboard，瀏覽器也可能拒絕寫入：失敗時由畫面提示手動複製。
export function useClipboard() {
  const copiedKey = ref<string | null>(null)
  const failedKey = ref<string | null>(null)

  async function copy(key: string, value: string) {
    try {
      await navigator.clipboard.writeText(value)
      copiedKey.value = key
      failedKey.value = null
    } catch {
      copiedKey.value = null
      failedKey.value = key
    }
  }

  function reset() {
    copiedKey.value = null
    failedKey.value = null
  }

  return { copiedKey, failedKey, copy, reset }
}

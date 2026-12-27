import { readonly, shallowRef } from 'vue'

const visible = shallowRef(false)
let retryHandler: (() => void | Promise<void>) | null = null

export function showConnectionError(onRetry: () => void | Promise<void>): void {
  retryHandler = onRetry
  visible.value = true
}

export function clearConnectionError(): void {
  visible.value = false
  retryHandler = null
}

export function useConnectionBanner() {
  async function retry() {
    await retryHandler?.()
  }

  return {
    hasConnectionError: readonly(visible),
    retry,
  }
}

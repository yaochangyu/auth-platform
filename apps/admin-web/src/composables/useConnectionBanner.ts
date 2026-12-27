import { readonly, shallowRef } from 'vue'

const visible = shallowRef(false)
let retryHandler: (() => void | Promise<void>) | null = null
let navigationSeq = 0

export function getNavigationSeq(): number {
  return navigationSeq
}

export function nextNavigationSeq(): number {
  navigationSeq += 1
  visible.value = false
  retryHandler = null
  return navigationSeq
}

export function showConnectionError(onRetry: () => void | Promise<void>, seq?: number): void {
  if (seq !== undefined && seq !== navigationSeq) return
  retryHandler = onRetry
  visible.value = true
}

export function clearConnectionError(seq?: number): void {
  if (seq !== undefined && seq !== navigationSeq) return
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

import { readonly, shallowRef } from 'vue'
import type { Router } from 'vue-router'

const CHUNK_RELOAD_KEY = 'chunk.reloadTarget'
const CHUNK_ERROR_RE = /dynamically imported module|module script|Unable to preload CSS/i

const failedTargetPath = shallowRef<string | null>(null)

function isChunkLoadError(error: unknown): boolean {
  const message = error instanceof Error ? error.message : String(error)
  return CHUNK_ERROR_RE.test(message)
}

/** 掛載路由程式檔載入失敗復原機制：同目標網址最多自動重載一次，離線或重試仍失敗時改顯示錯誤提示。 */
export function setupChunkRecovery(router: Router): void {
  router.onError((error, to) => {
    if (!isChunkLoadError(error)) {
      return
    }

    const target = to.fullPath
    if (!navigator.onLine || sessionStorage.getItem(CHUNK_RELOAD_KEY) === target) {
      failedTargetPath.value = target
      return
    }

    sessionStorage.setItem(CHUNK_RELOAD_KEY, target)
    window.location.assign(target)
  })

  router.afterEach((to, _from, failure) => {
    if (failure) {
      return
    }
    if (to.fullPath === sessionStorage.getItem(CHUNK_RELOAD_KEY)) {
      sessionStorage.removeItem(CHUNK_RELOAD_KEY)
    }
    failedTargetPath.value = null
  })
}

export function useChunkRecovery() {
  function reloadTarget() {
    if (failedTargetPath.value) {
      window.location.assign(failedTargetPath.value)
    }
  }

  return {
    failedTargetPath: readonly(failedTargetPath),
    reloadTarget,
  }
}

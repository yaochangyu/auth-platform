import { readonly, shallowRef } from 'vue'
import { isNavigationFailure, NavigationFailureType, type Router } from 'vue-router'

const RELOADED_PATHS_KEY = 'chunk.reloadedPaths'

const failedTargetPath = shallowRef<string | null>(null)
const chunkErrors = new WeakSet<Error>()

// 只存路徑：查詢參數可能帶授權碼或一次性權杖。讀不到或格式不對時回傳 null，視為無法記錄。
function readReloadedPaths(): string[] | null {
  try {
    const value: unknown = JSON.parse(sessionStorage.getItem(RELOADED_PATHS_KEY) ?? '[]')
    return Array.isArray(value) ? value : null
  } catch {
    return null
  }
}

function writeReloadedPaths(paths: string[]): boolean {
  try {
    if (paths.length > 0) sessionStorage.setItem(RELOADED_PATHS_KEY, JSON.stringify(paths))
    else sessionStorage.removeItem(RELOADED_PATHS_KEY)
    return true
  } catch {
    return false
  }
}

// 同一網址帶 # 片段時 assign 只會捲動、不會重新載入，須改用 reload。
function loadPage(target: string) {
  const url = new URL(target, window.location.origin)
  if (url.pathname === window.location.pathname && url.search === window.location.search) {
    window.history.replaceState(window.history.state, '', target)
    window.location.reload()
  } else {
    window.location.assign(target)
  }
}

export function setupChunkRecovery(router: Router): void {
  // 由 Vite 判定動態匯入失敗，不比對各瀏覽器不同的錯誤訊息。
  window.addEventListener('vite:preloadError', (event) => chunkErrors.add(event.payload))

  router.onError((error, to) => {
    if (!chunkErrors.has(error)) return

    const reloaded = readReloadedPaths()
    if (!navigator.onLine || !reloaded || reloaded.includes(to.path) || !writeReloadedPaths([...reloaded, to.path])) {
      failedTargetPath.value = to.fullPath
      return
    }
    loadPage(to.fullPath)
  })

  router.afterEach((to, _from, failure) => {
    if (failure) {
      // 點選目前頁面的連結：回到仍在記憶體中的目前頁面。
      if (isNavigationFailure(failure, NavigationFailureType.duplicated)) failedTargetPath.value = null
      return
    }
    const reloaded = readReloadedPaths()
    if (reloaded?.includes(to.path)) writeReloadedPaths(reloaded.filter((path) => path !== to.path))
    failedTargetPath.value = null
  })
}

export function useChunkRecovery() {
  function reloadTarget() {
    if (failedTargetPath.value) loadPage(failedTargetPath.value)
  }

  return { failedTargetPath: readonly(failedTargetPath), reloadTarget }
}

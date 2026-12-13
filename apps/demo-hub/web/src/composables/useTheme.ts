import { computed, ref } from 'vue'

export type ThemeMode = 'system' | 'light' | 'dark'

const THEME_STORAGE_KEY = 'demo_hub_theme'

function readStoredMode(): ThemeMode {
  if (typeof window === 'undefined') return 'system'
  const raw = window.localStorage.getItem(THEME_STORAGE_KEY)
  return raw === 'light' || raw === 'dark' || raw === 'system' ? raw : 'system'
}

const mediaQuery =
  typeof window !== 'undefined' ? window.matchMedia('(prefers-color-scheme: dark)') : null

const mode = ref<ThemeMode>(readStoredMode())
const systemDark = ref<boolean>(mediaQuery?.matches ?? false)

const resolvedTheme = computed<'light' | 'dark'>(() => {
  if (mode.value === 'system') {
    return systemDark.value ? 'dark' : 'light'
  }
  return mode.value
})

function applyTheme() {
  if (typeof document === 'undefined') return
  document.documentElement.dataset.theme = resolvedTheme.value
  document.documentElement.style.colorScheme = resolvedTheme.value
}

if (mediaQuery) {
  mediaQuery.addEventListener('change', (event) => {
    systemDark.value = event.matches
    if (mode.value === 'system') {
      applyTheme()
    }
  })
}

applyTheme()

export function useTheme() {
  function setTheme(next: ThemeMode) {
    mode.value = next
    if (typeof window !== 'undefined') {
      window.localStorage.setItem(THEME_STORAGE_KEY, next)
    }
    applyTheme()
  }

  return {
    mode,
    resolvedTheme,
    setTheme,
  }
}

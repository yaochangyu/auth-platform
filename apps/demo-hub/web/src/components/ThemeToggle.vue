<script setup lang="ts">
import { Monitor, Moon, Sun } from '@lucide/vue'
import { useTheme, type ThemeMode } from '@/composables/useTheme'

const { mode, setTheme } = useTheme()

const OPTIONS: Array<{ value: ThemeMode; label: string; icon: typeof Monitor }> = [
  { value: 'system', label: '系統', icon: Monitor },
  { value: 'light', label: '亮色', icon: Sun },
  { value: 'dark', label: '深色', icon: Moon },
]
</script>

<template>
  <div
    role="group"
    aria-label="主題切換"
    class="inline-flex items-center rounded-[8px] border border-[var(--rule-strong)] bg-[var(--bg)] p-0.5"
  >
    <button
      v-for="item in OPTIONS"
      :key="item.value"
      type="button"
      :aria-pressed="mode === item.value"
      class="inline-flex items-center gap-1 rounded-[6px] border px-2 py-1 text-xs leading-none transition-[color,background-color,border-color] duration-150"
      :class="
        mode === item.value
          ? 'border-[var(--rule)] bg-[var(--surface)] font-medium text-[var(--ink)]'
          : 'border-transparent text-[var(--muted)] hover:text-[var(--ink)]'
      "
      @click="setTheme(item.value)"
    >
      <component :is="item.icon" class="size-3.5" :stroke-width="1.5" />
      <span>{{ item.label }}</span>
    </button>
  </div>
</template>

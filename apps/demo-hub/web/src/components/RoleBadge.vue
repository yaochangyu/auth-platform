<script setup lang="ts">
import { computed } from 'vue'

export type DemoRole = 'member' | 'developer' | 'admin' | 'tool'

const props = withDefaults(
  defineProps<{
    role: DemoRole
    label?: string
    size?: 'xs' | 'sm'
  }>(),
  {
    size: 'xs',
  },
)

const PRESETS: Record<
  DemoRole,
  {
    defaultLabel: string
    dotColor: string
  }
> = {
  member: {
    defaultLabel: '一般會員',
    dotColor: 'var(--accent)',
  },
  developer: {
    defaultLabel: '第三方開發者',
    dotColor: 'var(--ok)',
  },
  admin: {
    defaultLabel: '平台管理員',
    dotColor: 'var(--warn)',
  },
  tool: {
    defaultLabel: '除錯工具',
    dotColor: 'var(--muted)',
  },
}

const preset = computed(() => PRESETS[props.role])
const displayLabel = computed(() => props.label ?? preset.value.defaultLabel)
</script>

<template>
  <span
    class="inline-flex shrink-0 items-center gap-1.5 font-medium text-[var(--ink-2)]"
    :class="
      size === 'sm'
        ? 'rounded-[4px] border border-[var(--rule)] bg-[var(--raised)] px-2 py-0.5 text-xs'
        : 'text-xs'
    "
  >
    <span
      class="size-1.5 shrink-0 rounded-full"
      :style="{ backgroundColor: preset.dotColor }"
      aria-hidden="true"
    />
    <span>{{ displayLabel }}</span>
  </span>
</template>

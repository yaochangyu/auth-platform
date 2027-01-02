<script setup lang="ts">
import { Button } from '@/components/ui/button'
import type { SocialProviderName } from '@/types/auth'

defineProps<{ providers: SocialProviderName[] }>()
const emit = defineEmits<{ select: [provider: SocialProviderName] }>()

// 依各提供者的品牌規範：Google 與 Microsoft 為白底深色字；Apple 為黑底白字（HIG）。
const LABELS: Record<SocialProviderName, string> = {
  google: '使用 Google 登入',
  microsoft: '使用 Microsoft 登入',
  apple: '使用 Apple 登入',
}
</script>

<template>
  <div v-if="providers.length" class="space-y-3">
    <div class="flex items-center gap-3 text-xs text-muted-foreground">
      <span class="h-px flex-1 bg-border" />
      或
      <span class="h-px flex-1 bg-border" />
    </div>
    <Button
      v-for="provider in providers"
      :key="provider"
      type="button"
      :variant="provider === 'apple' ? 'default' : 'outline'"
      :class="
        provider === 'apple'
          ? 'w-full gap-2 border-[#000000] bg-[#000000] text-[#FFFFFF] hover:bg-[#1F1F1F] hover:text-[#FFFFFF] disabled:opacity-60'
          : 'w-full gap-2 bg-white text-neutral-800 hover:bg-neutral-50'
      "
      @click="emit('select', provider)"
    >
      <svg v-if="provider === 'google'" viewBox="0 0 48 48" class="size-5" aria-hidden="true">
        <path fill="#EA4335" d="M24 9.5c3.5 0 6.6 1.2 9.1 3.6l6.8-6.8C35.8 2.4 30.3 0 24 0 14.6 0 6.5 5.4 2.6 13.2l7.9 6.1C12.4 13.6 17.7 9.5 24 9.5z" />
        <path fill="#4285F4" d="M46.5 24.5c0-1.6-.1-3.1-.4-4.5H24v9h12.7c-.6 3-2.3 5.5-4.8 7.2l7.5 5.8c4.4-4.1 7.1-10.1 7.1-17.5z" />
        <path fill="#FBBC05" d="M10.5 28.7c-.5-1.5-.8-3-.8-4.7s.3-3.2.8-4.7l-7.9-6.1C.9 16.4 0 20.1 0 24s.9 7.6 2.6 10.8l7.9-6.1z" />
        <path fill="#34A853" d="M24 48c6.5 0 11.9-2.1 15.9-5.8l-7.5-5.8c-2.1 1.4-4.8 2.3-8.4 2.3-6.3 0-11.6-4.1-13.5-9.8l-7.9 6.1C6.5 42.6 14.6 48 24 48z" />
      </svg>
      <svg v-else-if="provider === 'apple'" viewBox="0 0 24 24" class="size-5" aria-hidden="true">
        <path
          fill="#FFFFFF"
          d="M17.05 20.28c-.98.95-2.05.88-3.08.4-1.09-.5-2.08-.48-3.24 0-1.44.62-2.2.44-3.06-.4C2.79 15.25 3.51 7.59 9.05 7.31c1.35.07 2.29.74 3.08.8 1.18-.24 2.31-.93 3.57-.84 1.51.12 2.65.72 3.4 1.8-3.12 1.87-2.38 5.98.48 7.13-.57 1.5-1.31 2.99-2.54 4.09l.01-.01zM12.03 7.25c-.15-2.23 1.66-4.07 3.74-4.25.29 2.58-2.34 4.5-3.74 4.25z"
        />
      </svg>
      <svg v-else viewBox="0 0 23 23" class="size-5" aria-hidden="true">
        <path fill="#F25022" d="M1 1h10v10H1z" />
        <path fill="#7FBA00" d="M12 1h10v10H12z" />
        <path fill="#00A4EF" d="M1 12h10v10H1z" />
        <path fill="#FFB900" d="M12 12h10v10H12z" />
      </svg>
      {{ LABELS[provider] }}
    </Button>
  </div>
</template>

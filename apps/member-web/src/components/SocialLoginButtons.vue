<script setup lang="ts">
import { Button } from '@/components/ui/button'
import type { SocialProviderName } from '@/types/auth'

defineProps<{ providers: SocialProviderName[] }>()
const emit = defineEmits<{ select: [provider: SocialProviderName] }>()

// 依各提供者的品牌規範：Google 與 Microsoft 為白底深色字；Facebook 為 #1877F2 藍底純白字與官方「f」標誌。
const LABELS: Record<SocialProviderName, string> = {
  google: '使用 Google 登入',
  microsoft: '使用 Microsoft 登入',
  facebook: '使用 Facebook 登入',
}

const BUTTON_CLASSES: Record<SocialProviderName, string> = {
  google: 'bg-white text-neutral-800 hover:bg-neutral-50',
  microsoft: 'bg-white text-neutral-800 hover:bg-neutral-50',
  facebook: 'border-transparent bg-[#1877F2] text-white hover:bg-[#166FE5] hover:text-white',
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
      :variant="provider === 'facebook' ? 'default' : 'outline'"
      :class="['w-full gap-2', BUTTON_CLASSES[provider]]"
      @click="emit('select', provider)"
    >
      <svg v-if="provider === 'google'" viewBox="0 0 48 48" class="size-5" aria-hidden="true">
        <path fill="#EA4335" d="M24 9.5c3.5 0 6.6 1.2 9.1 3.6l6.8-6.8C35.8 2.4 30.3 0 24 0 14.6 0 6.5 5.4 2.6 13.2l7.9 6.1C12.4 13.6 17.7 9.5 24 9.5z" />
        <path fill="#4285F4" d="M46.5 24.5c0-1.6-.1-3.1-.4-4.5H24v9h12.7c-.6 3-2.3 5.5-4.8 7.2l7.5 5.8c4.4-4.1 7.1-10.1 7.1-17.5z" />
        <path fill="#FBBC05" d="M10.5 28.7c-.5-1.5-.8-3-.8-4.7s.3-3.2.8-4.7l-7.9-6.1C.9 16.4 0 20.1 0 24s.9 7.6 2.6 10.8l7.9-6.1z" />
        <path fill="#34A853" d="M24 48c6.5 0 11.9-2.1 15.9-5.8l-7.5-5.8c-2.1 1.4-4.8 2.3-8.4 2.3-6.3 0-11.6-4.1-13.5-9.8l-7.9 6.1C6.5 42.6 14.6 48 24 48z" />
      </svg>
      <svg v-else-if="provider === 'facebook'" viewBox="0 0 24 24" class="size-5" aria-hidden="true">
        <path fill="#FFFFFF" d="M24 12.073c0-6.627-5.373-12-12-12s-12 5.373-12 12c0 5.99 4.388 10.954 10.125 11.854v-8.385H7.078v-3.47h3.047V9.43c0-3.007 1.792-4.669 4.533-4.669 1.312 0 2.686.235 2.686.235v2.953H15.83c-1.491 0-1.956.925-1.956 1.874v2.25h3.328l-.532 3.47h-2.796v8.385C19.612 23.027 24 18.062 24 12.073z" />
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

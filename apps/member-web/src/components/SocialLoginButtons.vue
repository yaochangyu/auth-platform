<script setup lang="ts">
import { Button } from '@/components/ui/button'
import type { SocialProviderName } from '@/types/auth'

defineProps<{ providers: SocialProviderName[] }>()
const emit = defineEmits<{ select: [provider: SocialProviderName] }>()

// 依各提供者的品牌規範：Google 與 Microsoft 為白底深色字；LINE 為 #06C755 綠底白字與官方遮罩規範；Facebook 為 #1877F2 藍底純白字與官方「f」標誌；Apple 為黑底白字（HIG）。
const LABELS: Record<SocialProviderName, string> = {
  google: '使用 Google 登入',
  microsoft: '使用 Microsoft 登入',
  line: '使用 LINE 登入',
  facebook: '使用 Facebook 登入',
  apple: '使用 Apple 登入',
}

const BUTTON_CLASSES: Record<SocialProviderName, string> = {
  google: 'w-full gap-2 bg-white text-neutral-800 hover:bg-neutral-50',
  microsoft: 'w-full gap-2 bg-white text-neutral-800 hover:bg-neutral-50',
  facebook: 'w-full gap-2 border-transparent bg-[#1877F2] text-white hover:bg-[#166FE5] hover:text-white',
  apple: 'w-full gap-2 border-[#000000] bg-[#000000] text-[#FFFFFF] hover:bg-[#1F1F1F] hover:text-[#FFFFFF] disabled:opacity-60',
  line: 'relative w-full gap-0 overflow-hidden border-0 bg-[#06C755] p-0 text-white hover:bg-[#06C755] hover:text-white disabled:opacity-65 before:pointer-events-none before:absolute before:inset-0 before:bg-transparent before:transition-colors hover:before:bg-black/10 active:before:bg-black/30 disabled:before:bg-transparent',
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
      :variant="provider === 'facebook' || provider === 'line' || provider === 'apple' ? 'default' : 'outline'"
      :class="BUTTON_CLASSES[provider]"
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
      <svg v-else-if="provider === 'facebook'" viewBox="0 0 24 24" class="size-5" aria-hidden="true">
        <path fill="#FFFFFF" d="M24 12.073c0-6.627-5.373-12-12-12s-12 5.373-12 12c0 5.99 4.388 10.954 10.125 11.854v-8.385H7.078v-3.47h3.047V9.43c0-3.007 1.792-4.669 4.533-4.669 1.312 0 2.686.235 2.686.235v2.953H15.83c-1.491 0-1.956.925-1.956 1.874v2.25h3.328l-.532 3.47h-2.796v8.385C19.612 23.027 24 18.062 24 12.073z" />
      </svg>
      <svg v-else-if="provider === 'microsoft'" viewBox="0 0 23 23" class="size-5" aria-hidden="true">
        <path fill="#F25022" d="M1 1h10v10H1z" />
        <path fill="#7FBA00" d="M12 1h10v10H12z" />
        <path fill="#00A4EF" d="M1 12h10v10H1z" />
        <path fill="#FFB900" d="M12 12h10v10H12z" />
      </svg>
      <template v-else>
        <span class="flex h-full items-center border-r border-black/[0.08] px-3">
          <svg viewBox="0 0 24 24" class="size-5" aria-hidden="true">
            <path
              fill="#FFFFFF"
              d="M19.365 9.863c.349 0 .63.285.63.631 0 .345-.281.63-.63.63H17.61v1.125h1.755c.349 0 .63.283.63.63 0 .344-.281.629-.63.629h-2.386a.63.63 0 0 1-.63-.629V8.108c0-.345.281-.63.63-.63h2.386c.349 0 .63.285.63.63 0 .349-.281.63-.63.63H17.61v1.125h1.755zm-3.855 3.016a.63.63 0 0 1-.631.63.624.624 0 0 1-.506-.254l-2.416-3.29v2.915a.63.63 0 0 1-1.26 0V8.108a.63.63 0 0 1 .63-.63c.2 0 .388.097.506.254l2.416 3.29V8.108a.63.63 0 0 1 1.26 0v4.771zm-5.741 0a.63.63 0 0 1-1.26 0V8.108a.63.63 0 0 1 1.26 0v4.771zm-2.466.63H4.917a.63.63 0 0 1-.63-.63V8.108a.63.63 0 0 1 1.26 0v4.141h1.756c.348 0 .629.283.629.63 0 .344-.281.629-.629.629M24 10.314C24 4.943 18.615.572 12 .572S0 4.943 0 10.314c0 4.811 4.27 8.842 10.035 9.608.391.082.923.258 1.058.59.12.301.079.766.038 1.08l-.164 1.02c-.045.301-.24 1.186 1.049.645 1.291-.539 6.916-4.078 9.436-6.975C23.176 14.393 24 12.458 24 10.314"
            />
          </svg>
        </span>
        <span class="flex-1 text-center font-medium">{{ LABELS[provider] }}</span>
      </template>
      <template v-if="provider !== 'line'">{{ LABELS[provider] }}</template>
    </Button>
  </div>
</template>

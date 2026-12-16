<script setup lang="ts">
import { computed } from 'vue'
import type { SocialCallbackState } from '@/types/auth'

const props = defineProps<{ state: SocialCallbackState }>()

const PROVIDER_NAMES: Record<string, string> = { google: 'Google', microsoft: 'Microsoft' }

const message = computed(() => {
  const { status, provider, code } = props.state
  if (status === 'link-required') {
    return `這個 Email 已有會員帳號。請先以原本的方式登入，再到會員中心綁定 ${PROVIDER_NAMES[provider ?? ''] ?? '社群'} 帳號。`
  }
  if (status === 'error') {
    if (code === 'locked') {
      return '帳號已暫時鎖定，請稍後再試。'
    }
    if (code === 'suspended') {
      return '帳號已停用，請聯絡客服。'
    }
    return '社群登入失敗，請再試一次。'
  }
  return ''
})
</script>

<template>
  <p v-if="message" class="rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm text-destructive" role="alert">{{ message }}</p>
</template>

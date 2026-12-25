<script setup lang="ts">
import { shallowRef } from 'vue'
import { Button } from '@/components/ui/button'
import type { ProblemDetails } from '@/types/auth'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

const isSending = shallowRef(false)
const sent = shallowRef(false)
const error = shallowRef<ProblemDetails | null>(null)

async function sendVerification(): Promise<void> {
  isSending.value = true
  error.value = null
  try {
    const response = await fetch(`${API_BASE}/api/v1/member/email/verification`, {
      method: 'POST',
      credentials: 'include',
    })
    if (response.ok) {
      sent.value = true
    } else {
      error.value = (await response.json().catch(() => null)) as ProblemDetails | null
    }
  } finally {
    isSending.value = false
  }
}
</script>

<template>
  <div class="space-y-3 rounded-md border border-amber-500/40 bg-amber-50 p-4 text-sm dark:bg-amber-950/30">
    <p class="font-medium text-card-foreground">您的員工 Email 尚未驗證，請點擊按鈕寄送驗證信。</p>
    <Button type="button" variant="outline" size="sm" :disabled="isSending || sent" @click="sendVerification">
      {{ isSending ? '寄送中...' : '寄送驗證信' }}
    </Button>
    <p v-if="sent" class="text-muted-foreground" role="status">驗證信已寄出，請至信箱點擊驗證連結。</p>
    <p v-if="error" class="text-destructive" role="alert">{{ error.title }}</p>
  </div>
</template>

<style scoped></style>

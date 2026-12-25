<script setup lang="ts">
import { Button } from '@/components/ui/button'
import { useEmployeeEmailVerification } from '@/composables/useVerification'

const { isSending, sent, error, sendVerification } = useEmployeeEmailVerification()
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

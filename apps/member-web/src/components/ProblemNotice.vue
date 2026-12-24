<script setup lang="ts">
import { onUnmounted, watch } from 'vue'
import { useCountdown } from '@/composables/useCountdown'
import type { ProblemDetails } from '@/types/auth'

// 需要輸入密碼或驗證碼的表單共用：錯誤訊息、退避倒數、密碼登入停用時的重設入口。
const PASSWORD_LOGIN_DISABLED_TYPE = 'https://auth.1111.com.tw/errors/password-login-disabled'

const props = defineProps<{ error: ProblemDetails | null; hideTitle?: boolean }>()
// 倒數中為 true，讓表單停用送出鈕。
const waiting = defineModel<boolean>('waiting', { default: false })

const { isRunning, label, start, stop } = useCountdown()

watch(
  () => props.error,
  (error) => {
    if (error?.retryAfterSeconds) {
      start(new Date(Date.now() + error.retryAfterSeconds * 1000).toISOString())
    } else {
      stop()
    }
  },
  { immediate: true },
)
watch(isRunning, (running) => (waiting.value = running), { immediate: true })
onUnmounted(() => (waiting.value = false))
</script>

<template>
  <div v-if="error" class="text-sm text-destructive" role="alert">
    <p v-if="!hideTitle">{{ error.title }}<slot /></p>
    <p v-if="isRunning">請於 {{ label }}後再試</p>
    <RouterLink v-if="error.type === PASSWORD_LOGIN_DISABLED_TYPE" to="/forgot-password" class="underline">忘記密碼？前往重設</RouterLink>
  </div>
</template>

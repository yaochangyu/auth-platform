<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import type { ProblemDetails } from '@/types/problem'

const PASSWORD_LOGIN_DISABLED_TYPE = 'https://auth.1111.com.tw/errors/password-login-disabled'

const props = defineProps<{ error: ProblemDetails | null }>()
// 退避倒數中為 true，讓畫面停用需要重新輸入密碼的按鈕。
const waiting = defineModel<boolean>('waiting', { default: false })

const seconds = ref(0)
let timer: ReturnType<typeof setInterval> | undefined

function stop() {
  clearInterval(timer)
  seconds.value = 0
}

watch(
  () => props.error,
  (error) => {
    stop()
    if (!error?.retryAfterSeconds) {
      return
    }

    const until = Date.now() + error.retryAfterSeconds * 1000
    const tick = () => {
      seconds.value = Math.max(0, Math.ceil((until - Date.now()) / 1000))
      if (seconds.value === 0) {
        clearInterval(timer)
      }
    }
    tick()
    timer = setInterval(tick, 1000)
  },
  { immediate: true },
)
watch(seconds, (value) => (waiting.value = value > 0), { immediate: true })
onUnmounted(stop)

// 密碼登入停用也是 403，不能當成「不是管理員」。
const isNotAdmin = computed(() => props.error?.status === 403 && props.error.type !== PASSWORD_LOGIN_DISABLED_TYPE)
</script>

<template>
  <p v-if="isNotAdmin" class="rounded-md border border-destructive/50 bg-destructive/5 p-3 text-sm text-destructive" role="alert">
    此帳號不是平台管理員，無法使用管理後台。
  </p>
  <div v-else-if="error" class="text-sm text-destructive" role="alert">
    <p>{{ error.title }}</p>
    <p v-if="seconds">請於 {{ seconds }} 秒後再試</p>
    <p v-if="error.type === PASSWORD_LOGIN_DISABLED_TYPE">請至會員中心使用「忘記密碼」重設密碼。</p>
  </div>
</template>

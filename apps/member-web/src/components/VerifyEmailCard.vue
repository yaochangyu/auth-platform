<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Button } from '@/components/ui/button'
import { useVerification } from '@/composables/useVerification'

const route = useRoute()
const router = useRouter()
const { isVerifying, error, result, verifyEmail } = useVerification()

const pendingReturnUrl = computed(() => {
  if (typeof route.query.returnUrl === 'string' && route.query.returnUrl.length > 0) {
    return route.query.returnUrl
  }
  return sessionStorage.getItem('member.pendingReturnUrl')
})

function goToLogin() {
  const target = pendingReturnUrl.value
  sessionStorage.removeItem('member.pendingReturnUrl')
  if (target) {
    router.push({ path: '/login', query: { returnUrl: target } })
  } else {
    router.push('/login')
  }
}

onMounted(() => {
  const token = route.query.token
  if (typeof token === 'string' && token.length > 0) {
    verifyEmail(token)
  }
})
</script>

<template>
  <h1 class="text-2xl font-semibold text-card-foreground">Email 驗證結果</h1>

  <p v-if="isVerifying" class="mt-4 text-muted-foreground">驗證中...</p>

  <div v-else-if="result" class="mt-4 space-y-2">
    <p class="text-card-foreground">{{ result.message }}</p>
    <p class="text-sm text-muted-foreground">會員狀態：{{ result.status }}</p>
    <div class="pt-2">
      <Button type="button" class="w-full" @click="goToLogin">前往登入</Button>
    </div>
  </div>

  <div v-else-if="error" class="mt-4 space-y-2">
    <p class="text-destructive">{{ error.title }}</p>
    <div v-if="error.status === 410" class="pt-2 text-sm">
      <RouterLink to="/register" class="text-primary hover:underline">請重新申請註冊</RouterLink>
    </div>
  </div>

  <p v-else class="mt-4 text-muted-foreground">缺少驗證權杖。</p>
</template>

<style scoped></style>

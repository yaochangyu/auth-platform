<script setup lang="ts">
import { computed, reactive } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAuth } from '@/composables/useAuth'

const route = useRoute()
const router = useRouter()
const { isSubmitting, error, completeRegistrationResult, completeRegistration } = useAuth()

const form = reactive({
  displayName: '',
  password: '',
  confirmPassword: '',
  phoneNumber: '',
})

const token = computed(() => (typeof route.query.token === 'string' ? route.query.token : ''))

const pendingReturnUrl = computed(() => {
  if (typeof route.query.returnUrl === 'string' && route.query.returnUrl.length > 0) {
    return route.query.returnUrl
  }
  return sessionStorage.getItem('member.pendingReturnUrl')
})

function onSubmit() {
  if (!token.value) return
  completeRegistration({
    verificationToken: token.value,
    displayName: form.displayName,
    password: form.password,
    confirmPassword: form.confirmPassword,
    phoneNumber: form.phoneNumber.trim() || null,
  })
}

function goToLogin() {
  const target = pendingReturnUrl.value
  sessionStorage.removeItem('member.pendingReturnUrl')
  if (target) {
    router.push({ path: '/login', query: { returnUrl: target } })
  } else {
    router.push('/login')
  }
}
</script>

<template>
  <p v-if="!token" class="text-muted-foreground">缺少驗證權杖。</p>

  <div v-else-if="completeRegistrationResult" class="space-y-2">
    <p class="text-card-foreground">{{ completeRegistrationResult.message }}</p>
    <p class="text-sm text-muted-foreground">會員狀態：{{ completeRegistrationResult.status }}</p>
    <div class="pt-2">
      <Button type="button" class="w-full" @click="goToLogin">前往登入</Button>
    </div>
  </div>

  <form v-else class="space-y-4" @submit.prevent="onSubmit">
    <div class="space-y-2">
      <Label for="displayName">暱稱</Label>
      <Input id="displayName" v-model="form.displayName" type="text" required />
      <p v-if="error?.errors?.displayName" class="text-sm text-destructive">
        {{ error.errors.displayName[0] }}
      </p>
    </div>

    <div class="space-y-2">
      <Label for="password">密碼</Label>
      <Input id="password" v-model="form.password" type="password" required />
      <p v-if="error?.errors?.password" class="text-sm text-destructive">
        {{ error.errors.password[0] }}
      </p>
    </div>

    <div class="space-y-2">
      <Label for="confirmPassword">確認密碼</Label>
      <Input id="confirmPassword" v-model="form.confirmPassword" type="password" required />
      <p v-if="error?.errors?.confirmPassword" class="text-sm text-destructive">
        {{ error.errors.confirmPassword[0] }}
      </p>
    </div>

    <div class="space-y-2">
      <Label for="phoneNumber">手機號碼（選填）</Label>
      <Input id="phoneNumber" v-model="form.phoneNumber" type="tel" />
      <p v-if="error?.errors?.phoneNumber" class="text-sm text-destructive">
        {{ error.errors.phoneNumber[0] }}
      </p>
    </div>

    <p v-if="error && !error.errors" class="text-sm text-destructive">{{ error.title }}</p>
    <div v-if="error?.status === 404 || error?.status === 410" class="text-sm">
      <RouterLink to="/register" class="text-primary hover:underline">請重新申請註冊</RouterLink>
    </div>

    <Button type="submit" class="w-full" :disabled="isSubmitting">
      {{ isSubmitting ? '送出中...' : '完成註冊' }}
    </Button>
  </form>
</template>

<style scoped></style>

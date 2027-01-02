<script setup lang="ts">
import { reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import PasswordExpiringPrompt from '@/components/PasswordExpiringPrompt.vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAuth } from '@/composables/useAuth'

const form = reactive({
  email: '',
  password: '',
})

const route = useRoute()
const { isSubmitting, error, loginResult, loginAndRedirect, twoFactorChallengeToken, twoFactorMethods, twoFactorDefaultMethod, sendLoginEmailOtp, completeTwoFactor } = useAuth()
const secondFactor = reactive({ code: '', emailCode: '', recoveryCode: '', trustDevice: false, method: '' as '' | 'totp' | 'email-otp' | 'recovery-code' })

// 預設用後端指定的方式；Email 驗證碼要先寄碼。
watch(twoFactorChallengeToken, (token) => {
  if (token) {
    secondFactor.method = (twoFactorDefaultMethod.value as 'totp' | 'email-otp') ?? 'totp'
    if (secondFactor.method === 'email-otp') {
      sendLoginEmailOtp()
    }
  }
})

function chooseMethod(method: 'totp' | 'email-otp' | 'recovery-code') {
  secondFactor.method = method
  if (method === 'email-otp') {
    sendLoginEmailOtp()
  }
}
const waiting = ref(false)

// returnUrl 取自登入回應（後端已校驗）。
const destination = () => loginResult.value?.returnUrl ?? '/member'
const skipChange = () => window.location.assign(destination())
const changeNow = () => window.location.assign(`/password-expired?returnUrl=${encodeURIComponent(destination())}`)

function onSubmit() {
  if (twoFactorChallengeToken.value) {
    completeTwoFactor({
      ...(secondFactor.method === 'recovery-code'
        ? { recoveryCode: secondFactor.recoveryCode }
        : secondFactor.method === 'email-otp'
          ? { emailCode: secondFactor.emailCode }
          : { code: secondFactor.code }),
      trustDevice: secondFactor.trustDevice,
    })
    return
  }

  loginAndRedirect({ email: form.email, password: form.password })
}
</script>

<template>
  <PasswordExpiringPrompt
    v-if="loginResult?.passwordExpiresAt"
    :expires-at="loginResult.passwordExpiresAt"
    @change="changeNow"
    @skip="skipChange"
  />
  <form v-else class="space-y-4" @submit.prevent="onSubmit">
    <template v-if="!twoFactorChallengeToken">
      <div class="space-y-2">
        <Label for="email">Email</Label>
        <Input id="email" v-model="form.email" type="text" required />
      </div>

      <div class="space-y-2">
        <Label for="password">密碼</Label>
        <Input id="password" v-model="form.password" type="password" required />
      </div>
    </template>

    <div v-else class="space-y-2">
      <Label for="secondFactor">
        {{ secondFactor.method === 'recovery-code' ? '復原碼' : secondFactor.method === 'email-otp' ? '信箱收到的 6 碼驗證碼' : 'Authenticator 的 6 碼驗證碼' }}
      </Label>
      <Input v-if="secondFactor.method === 'recovery-code'" id="secondFactor" v-model="secondFactor.recoveryCode" required />
      <Input v-else-if="secondFactor.method === 'email-otp'" id="secondFactor" v-model="secondFactor.emailCode" inputmode="numeric" maxlength="6" required />
      <Input v-else id="secondFactor" v-model="secondFactor.code" inputmode="numeric" maxlength="6" required />
      <label class="flex items-center gap-2 text-sm text-muted-foreground">
        <input v-model="secondFactor.trustDevice" type="checkbox" />
        信任此裝置 30 天（公用電腦請勿勾選）
      </label>
      <div class="flex flex-wrap gap-3 text-sm text-muted-foreground">
        <button v-if="twoFactorMethods.includes('totp') && secondFactor.method !== 'totp'" type="button" class="hover:underline" @click="chooseMethod('totp')">改用 Authenticator</button>
        <button v-if="twoFactorMethods.includes('email-otp')" type="button" class="hover:underline" @click="chooseMethod('email-otp')">
          {{ secondFactor.method === 'email-otp' ? '重新寄送 Email 驗證碼' : '改用 Email 驗證碼' }}
        </button>
        <button v-if="twoFactorMethods.includes('recovery-code') && secondFactor.method !== 'recovery-code'" type="button" class="hover:underline" @click="chooseMethod('recovery-code')">改用復原碼</button>
      </div>
    </div>

    <ProblemNotice v-model:waiting="waiting" :error="error" />

    <Button type="submit" class="w-full" :disabled="isSubmitting || waiting">
      {{ isSubmitting ? '登入中...' : '登入' }}
    </Button>

    <div class="flex justify-between text-sm text-muted-foreground">
      <RouterLink
        :to="route.query.returnUrl ? { path: '/register', query: { returnUrl: String(route.query.returnUrl) } } : '/register'"
        class="hover:underline"
      >
        還沒有帳號？前往註冊
      </RouterLink>
      <RouterLink to="/forgot-password" class="hover:underline">忘記密碼？</RouterLink>
    </div>

    <p class="text-xs text-muted-foreground">員工超過 180 天未變更密碼者，請使用『忘記密碼』</p>
  </form>
</template>

<style scoped></style>

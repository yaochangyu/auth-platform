<script setup lang="ts">
import { reactive, watch } from 'vue'
import { useRoute } from 'vue-router'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAuth } from '@/composables/useAuth'
import { useCountdown } from '@/composables/useCountdown'

const form = reactive({
  email: '',
  password: '',
})

const route = useRoute()
const { isSubmitting, error, loginAndRedirect, twoFactorChallengeToken, completeTwoFactor } = useAuth()
const secondFactor = reactive({ code: '', recoveryCode: '', useRecovery: false })
const countdown = useCountdown()
// 模板只會自動解包頂層的 ref；直接寫 countdown.isRunning 會拿到 ComputedRef 物件（恆為真值），登入按鈕會永遠停用。
const { isRunning, label } = countdown

watch(error, (value) => {
  if (value?.status === 423 && value.lockoutEndAt) {
    countdown.start(value.lockoutEndAt)
  } else {
    countdown.stop()
  }
})

watch(countdown.isRunning, (running) => {
  if (!running && error.value?.status === 423) {
    error.value = null
  }
})

function onSubmit() {
  if (twoFactorChallengeToken.value) {
    completeTwoFactor(secondFactor.useRecovery ? { recoveryCode: secondFactor.recoveryCode } : { code: secondFactor.code })
    return
  }

  loginAndRedirect({ email: form.email, password: form.password })
}
</script>

<template>
  <form class="space-y-4" @submit.prevent="onSubmit">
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
      <Label :for="secondFactor.useRecovery ? 'recoveryCode' : 'code'">
        {{ secondFactor.useRecovery ? '復原碼' : 'Authenticator 的 6 碼驗證碼' }}
      </Label>
      <Input v-if="secondFactor.useRecovery" id="recoveryCode" v-model="secondFactor.recoveryCode" required />
      <Input v-else id="code" v-model="secondFactor.code" inputmode="numeric" maxlength="6" required />
      <button type="button" class="text-sm text-muted-foreground hover:underline" @click="secondFactor.useRecovery = !secondFactor.useRecovery">
        {{ secondFactor.useRecovery ? '改用 Authenticator 驗證碼' : '改用復原碼' }}
      </button>
    </div>

    <div v-if="error?.status === 423" class="text-sm text-destructive">
      <p>{{ error.title }}</p>
      <p v-if="isRunning">帳號已暫時鎖定，剩餘 {{ label }}</p>
    </div>
    <p v-else-if="error" class="text-sm text-destructive">{{ error.title }}</p>

    <Button type="submit" class="w-full" :disabled="isSubmitting || isRunning">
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
  </form>
</template>

<style scoped></style>

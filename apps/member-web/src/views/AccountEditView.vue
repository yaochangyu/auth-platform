<script setup lang="ts">
import { reactive, ref, watchEffect } from 'vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import SetPasswordHint from '@/components/SetPasswordHint.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAccountEdit, type SecondFactorKind } from '@/composables/useAccountEdit'
import { useAuthStore } from '@/stores/auth'

const store = useAuthStore()
const name = useAccountEdit()
const mail = useAccountEdit()
const phone = useAccountEdit()

const displayName = ref('')
const waiting = ref(false)
const phoneWaiting = ref(false)
const emailForm = reactive({ newEmail: '', currentPassword: '', secondFactor: '', kind: 'totp' as SecondFactorKind })
const phoneForm = reactive({ phoneNumber: '', code: '', currentPassword: '' })

async function onChangePhone() {
  if (await phone.changePhone(phoneForm.phoneNumber, phoneForm.code, phoneForm.currentPassword)) {
    phoneForm.code = ''
    phoneForm.currentPassword = ''
  }
}

if (!store.profile) {
  store.fetchProfile()
}

watchEffect(() => {
  if (store.profile) {
    displayName.value = store.profile.displayName
  }
})
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-md space-y-8 rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">編輯會員資料</h1>
      <SetPasswordHint />

      <form class="space-y-3" @submit.prevent="name.updateDisplayName(displayName)">
        <div class="space-y-2">
          <Label for="displayName">顯示名稱</Label>
          <Input id="displayName" v-model="displayName" maxlength="50" required />
        </div>
        <p v-if="name.error.value" class="text-sm text-destructive">{{ name.error.value.title }}</p>
        <p v-if="name.message.value" class="text-sm text-muted-foreground">{{ name.message.value }}</p>
        <Button type="submit" :disabled="name.isSubmitting.value">儲存</Button>
      </form>

      <form
        class="space-y-3 border-t pt-6"
        @submit.prevent="mail.requestEmailChange(emailForm.newEmail, emailForm.currentPassword, emailForm.secondFactor, emailForm.kind)"
      >
        <h2 class="text-lg font-semibold text-card-foreground">變更登入 Email</h2>
        <p class="text-sm text-muted-foreground">
          目前：{{ store.profile?.email }}。確認信會寄到新 Email，點擊信中連結後才會生效。
        </p>
        <div class="space-y-2">
          <Label for="newEmail">新 Email</Label>
          <Input id="newEmail" v-model="emailForm.newEmail" type="email" maxlength="254" required />
        </div>
        <div class="space-y-2">
          <Label for="currentPassword">目前密碼</Label>
          <Input id="currentPassword" v-model="emailForm.currentPassword" type="password" required />
        </div>
        <div class="space-y-2">
          <Label for="emailSecondFactorKind">第二因子（已啟用二階段驗證時必填）</Label>
          <select
            id="emailSecondFactorKind"
            v-model="emailForm.kind"
            class="h-9 w-full rounded-md border bg-transparent px-3 text-sm"
          >
            <option value="totp">Authenticator 驗證碼</option>
            <option value="email">Email 驗證碼</option>
            <option value="recovery">復原碼</option>
          </select>
          <Input id="emailSecondFactor" v-model="emailForm.secondFactor" autocomplete="one-time-code" maxlength="32" />
          <Button
            v-if="emailForm.kind === 'email'"
            type="button"
            variant="outline"
            :disabled="mail.isSubmitting.value || waiting || !emailForm.currentPassword"
            @click="mail.sendEmailOtp(emailForm.currentPassword)"
          >
            寄出 Email 驗證碼
          </Button>
        </div>
        <ProblemNotice v-model:waiting="waiting" :error="mail.error.value" />
        <p v-if="mail.message.value" class="text-sm text-muted-foreground">{{ mail.message.value }}</p>
        <Button type="submit" :disabled="mail.isSubmitting.value || waiting">寄出確認信</Button>
      </form>

      <form class="space-y-3 border-t pt-6" @submit.prevent="onChangePhone">
        <h2 class="text-lg font-semibold text-card-foreground">變更手機號碼</h2>
        <div class="space-y-2">
          <Label for="newPhone">新手機號碼</Label>
          <Input id="newPhone" v-model="phoneForm.phoneNumber" type="tel" maxlength="10" required />
        </div>
        <Button
          type="button"
          variant="outline"
          :disabled="phone.isSubmitting.value || phoneWaiting || !phoneForm.phoneNumber"
          @click="phone.sendSmsOtp(phoneForm.phoneNumber)"
        >
          寄出簡訊驗證碼
        </Button>
        <div class="space-y-2">
          <Label for="phoneCode">簡訊驗證碼</Label>
          <Input id="phoneCode" v-model="phoneForm.code" inputmode="numeric" maxlength="6" required />
        </div>
        <div class="space-y-2">
          <Label for="phoneCurrentPassword">目前密碼</Label>
          <Input id="phoneCurrentPassword" v-model="phoneForm.currentPassword" type="password" required />
        </div>
        <ProblemNotice v-model:waiting="phoneWaiting" :error="phone.error.value" />
        <p v-if="phone.message.value" class="text-sm text-muted-foreground">{{ phone.message.value }}</p>
        <Button type="submit" :disabled="phone.isSubmitting.value || phoneWaiting">變更手機</Button>
      </form>
    </div>
  </main>
</template>

<style scoped></style>

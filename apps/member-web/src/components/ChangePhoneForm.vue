<script setup lang="ts">
import { reactive, ref } from 'vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAccountEdit } from '@/composables/useAccountEdit'

const phone = useAccountEdit()
const waiting = ref(false)
const form = reactive({ phoneNumber: '', code: '', currentPassword: '' })

async function onSubmit() {
  if (await phone.changePhone(form.phoneNumber, form.code, form.currentPassword)) {
    form.code = ''
    form.currentPassword = ''
  }
}
</script>

<template>
  <form class="space-y-3 border-t pt-6" @submit.prevent="onSubmit">
    <h2 class="text-lg font-semibold text-card-foreground">變更手機號碼</h2>
    <div class="space-y-2">
      <Label for="newPhone">新手機號碼</Label>
      <Input id="newPhone" v-model="form.phoneNumber" type="tel" maxlength="10" required />
    </div>
    <Button
      type="button"
      variant="outline"
      :disabled="phone.isSubmitting.value || waiting || !form.phoneNumber"
      @click="phone.sendSmsOtp(form.phoneNumber)"
    >
      寄出簡訊驗證碼
    </Button>
    <div class="space-y-2">
      <Label for="phoneCode">簡訊驗證碼</Label>
      <Input id="phoneCode" v-model="form.code" inputmode="numeric" maxlength="6" required />
    </div>
    <div class="space-y-2">
      <Label for="phoneCurrentPassword">目前密碼</Label>
      <Input id="phoneCurrentPassword" v-model="form.currentPassword" type="password" required />
    </div>
    <ProblemNotice v-model:waiting="waiting" :error="phone.error.value" />
    <p v-if="phone.message.value" class="text-sm text-muted-foreground">{{ phone.message.value }}</p>
    <Button type="submit" :disabled="phone.isSubmitting.value || waiting">變更手機</Button>
  </form>
</template>

<style scoped></style>

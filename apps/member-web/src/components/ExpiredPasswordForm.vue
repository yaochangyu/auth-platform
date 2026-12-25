<script setup lang="ts">
import { reactive } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useExpiredPassword } from '@/composables/useExpiredPassword'

const props = defineProps<{ changeToken: string; requireCurrentPassword?: boolean }>()
const emit = defineEmits<{ changed: [returnUrl: string | null] }>()

const form = reactive({ currentPassword: '', newPassword: '', confirmPassword: '' })
const { isSubmitting, error, changeExpiredPassword } = useExpiredPassword()

async function onSubmit() {
  const result = await changeExpiredPassword({
    changeToken: props.changeToken,
    ...(props.requireCurrentPassword ? { currentPassword: form.currentPassword } : {}),
    newPassword: form.newPassword,
    confirmPassword: form.confirmPassword,
  })
  if (result) {
    emit('changed', result.returnUrl ?? null)
  }
}
</script>

<template>
  <form class="space-y-4" @submit.prevent="onSubmit">
    <div v-if="requireCurrentPassword" class="space-y-2">
      <Label for="expired-current">目前密碼</Label>
      <Input id="expired-current" v-model="form.currentPassword" type="password" required />
    </div>

    <div class="space-y-2">
      <Label for="expired-new">新密碼</Label>
      <Input id="expired-new" v-model="form.newPassword" type="password" required />
      <p v-if="error?.errors?.newPassword" class="text-sm text-destructive">{{ error.errors.newPassword[0] }}</p>
    </div>

    <div class="space-y-2">
      <Label for="expired-confirm">確認新密碼</Label>
      <Input id="expired-confirm" v-model="form.confirmPassword" type="password" required />
      <p v-if="error?.errors?.confirmPassword" class="text-sm text-destructive">{{ error.errors.confirmPassword[0] }}</p>
    </div>

    <div v-if="error?.errors?.currentPassword" class="text-sm text-destructive" role="alert">
      <p>{{ error.errors.currentPassword[0] }}</p>
      <p>若密碼已到期，請改用 <RouterLink to="/forgot-password" class="underline">忘記密碼</RouterLink> 重設。</p>
    </div>

    <div v-if="error && !error.errors" class="text-sm text-destructive" role="alert">
      <p>{{ error.title }}</p>
      <RouterLink to="/login" class="underline">重新登入</RouterLink>
    </div>

    <Button type="submit" class="w-full" :disabled="isSubmitting">
      {{ isSubmitting ? '送出中...' : '變更密碼並登入' }}
    </Button>
  </form>
</template>

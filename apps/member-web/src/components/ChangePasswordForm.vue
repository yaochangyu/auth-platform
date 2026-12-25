<script setup lang="ts">
import { reactive, ref } from 'vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import SetPasswordHint from '@/components/SetPasswordHint.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useChangePassword } from '@/composables/useChangePassword'

// 沒有密碼的社群會員做需要密碼的操作時，後端回這個錯誤類型。
const PASSWORD_NOT_SET_TYPE = 'https://auth.1111.com.tw/errors/password-not-set'
const form = reactive({
  currentPassword: '',
  newPassword: '',
  confirmPassword: '',
})

const emit = defineEmits<{ changed: [] }>()
const waiting = ref(false)
const { isSubmitting, error, result, changePassword } = useChangePassword()

async function onSubmit() {
  if (await changePassword({ ...form })) {
    emit('changed')
  }
}
</script>

<template>
  <form v-if="!result" class="space-y-4" @submit.prevent="onSubmit">
    <SetPasswordHint />
    <div class="space-y-2">
      <Label for="currentPassword">目前密碼</Label>
      <Input id="currentPassword" v-model="form.currentPassword" type="password" required />
    </div>

    <div class="space-y-2">
      <Label for="newPassword">新密碼</Label>
      <Input id="newPassword" v-model="form.newPassword" type="password" required />
      <p v-if="error?.errors?.newPassword" class="text-sm text-destructive">
        {{ error.errors.newPassword[0] }}
      </p>
    </div>

    <div class="space-y-2">
      <Label for="confirmPassword">確認新密碼</Label>
      <Input id="confirmPassword" v-model="form.confirmPassword" type="password" required />
      <p v-if="error?.errors?.confirmPassword" class="text-sm text-destructive">
        {{ error.errors.confirmPassword[0] }}
      </p>
    </div>

    <ProblemNotice v-model:waiting="waiting" :error="error" :hide-title="!!error?.errors">
      <RouterLink v-if="error?.type === PASSWORD_NOT_SET_TYPE" to="/social-identities" class="underline">前往設定密碼</RouterLink>
    </ProblemNotice>

    <Button type="submit" class="w-full" :disabled="isSubmitting || waiting">
      {{ isSubmitting ? '送出中...' : '更新密碼' }}
    </Button>
  </form>

  <p v-else class="text-card-foreground">{{ result.message }}</p>
</template>

<style scoped></style>

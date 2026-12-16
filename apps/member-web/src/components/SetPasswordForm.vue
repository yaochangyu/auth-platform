<script setup lang="ts">
import { reactive } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import type { ProblemDetails } from '@/types/auth'

defineProps<{ codeSent: boolean; isSubmitting: boolean; error: ProblemDetails | null }>()
const emit = defineEmits<{
  sendCode: []
  submit: [payload: { code: string; newPassword: string; confirmPassword: string }]
}>()
const form = reactive({ code: '', newPassword: '', confirmPassword: '' })
</script>

<template>
  <form class="space-y-3" @submit.prevent="emit('submit', { ...form })">
    <p class="text-sm text-muted-foreground">
      你是以社群帳號註冊，還沒有密碼。解除社群綁定、修改 Email 等操作需要密碼，請先設定。
    </p>
    <Button v-if="!codeSent" type="button" variant="outline" class="w-full" :disabled="isSubmitting" @click="emit('sendCode')">
      寄送驗證碼到我的 Email
    </Button>
    <template v-else>
      <div class="space-y-2">
        <Label for="set-code">信箱收到的 6 碼驗證碼</Label>
        <Input id="set-code" v-model="form.code" inputmode="numeric" maxlength="6" required />
      </div>
      <div class="space-y-2">
        <Label for="set-new">新密碼</Label>
        <Input id="set-new" v-model="form.newPassword" type="password" required />
      </div>
      <div class="space-y-2">
        <Label for="set-confirm">確認新密碼</Label>
        <Input id="set-confirm" v-model="form.confirmPassword" type="password" required />
      </div>
      <Button type="submit" class="w-full" :disabled="isSubmitting">設定密碼</Button>
    </template>
    <p v-if="error" class="text-sm text-destructive">{{ error.errors?.newPassword?.[0] ?? error.title }}</p>
  </form>
</template>

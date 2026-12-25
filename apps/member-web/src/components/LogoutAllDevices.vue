<script setup lang="ts">
import { ref, watch } from 'vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import SetPasswordHint from '@/components/SetPasswordHint.vue'
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from '@/components/ui/alert-dialog'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import type { ProblemDetails } from '@/types/auth'

const props = defineProps<{
  isRevoking: boolean
  error: ProblemDetails | null
  message: string | null
  onLogoutAll: (currentPassword: string) => Promise<boolean>
}>()

const emit = defineEmits<{
  clearError: []
}>()

const open = ref(false)
const password = ref('')
const waiting = ref(false)

watch(open, (isOpen) => {
  if (!isOpen) {
    password.value = ''
    emit('clearError')
  }
})

async function onSubmit() {
  if (await props.onLogoutAll(password.value)) {
    open.value = false
  }
}
</script>

<template>
  <section class="space-y-3 border-t pt-6">
    <h2 class="text-lg font-semibold text-card-foreground">登出所有裝置</h2>
    <p class="text-sm text-muted-foreground">
      將會登出除目前這台以外的所有裝置，並撤銷已授權的第三方應用程式。
    </p>
    <SetPasswordHint />
    <p v-if="message" class="text-sm text-muted-foreground">{{ message }}</p>
    <AlertDialog v-model:open="open">
      <AlertDialogTrigger as-child>
        <Button variant="destructive" :disabled="isRevoking">登出所有裝置</Button>
      </AlertDialogTrigger>
      <AlertDialogContent>
        <form class="space-y-4" @submit.prevent="onSubmit">
          <AlertDialogHeader>
            <AlertDialogTitle>確定要登出所有其他裝置？</AlertDialogTitle>
            <AlertDialogDescription>
              請輸入目前密碼以確認操作；目前這台裝置會維持登入。
            </AlertDialogDescription>
          </AlertDialogHeader>
          <div class="space-y-2">
            <Label for="logoutAllPassword">目前密碼</Label>
            <Input id="logoutAllPassword" v-model="password" type="password" required />
          </div>
          <ProblemNotice v-model:waiting="waiting" :error="error" />
          <AlertDialogFooter>
            <AlertDialogCancel type="button">取消</AlertDialogCancel>
            <Button type="submit" variant="destructive" :disabled="isRevoking || waiting">確定登出</Button>
          </AlertDialogFooter>
        </form>
      </AlertDialogContent>
    </AlertDialog>
  </section>
</template>

<style scoped></style>

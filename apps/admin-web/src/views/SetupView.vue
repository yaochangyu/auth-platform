<script setup lang="ts">
import { reactive, ref } from 'vue'
import ErrorNotice from '@/components/ErrorNotice.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useSetup } from '@/composables/useSetup'
import { useAuthStore } from '@/stores/auth'

const auth = useAuthStore()
const { isSubmitting, error, createFirstAdmin } = useSetup()
const waiting = ref(false)
const form = reactive({ token: '', email: '', password: '', confirmPassword: '', displayName: '' })

const fields = [
  { key: 'token', label: '啟動權杖', type: 'password', autocomplete: 'off' },
  { key: 'email', label: 'Email', type: 'email', autocomplete: 'email' },
  { key: 'password', label: '密碼', type: 'password', autocomplete: 'new-password' },
  { key: 'confirmPassword', label: '確認密碼', type: 'password', autocomplete: 'new-password' },
  { key: 'displayName', label: '顯示名稱', type: 'text', autocomplete: 'name' },
] as const

// 建立成功不自動登入，導到登入頁：先登出，避免瀏覽器既有的其他會員 Session 無感登入。
async function submit() {
  if (await createFirstAdmin(form)) {
    await auth.logout()
  }
}
</script>

<template>
  <main class="mx-auto max-w-sm space-y-6 px-4 py-8">
    <h1 class="text-2xl font-semibold text-foreground">初始設定</h1>
    <p class="text-sm text-muted-foreground">
      建立第一位平台超級管理員（須先啟用二階段驗證才能使用管理功能）。Email 已註冊時，請輸入該帳號的現有密碼（顯示名稱不會變更），升級後需重新登入。
    </p>

    <form class="space-y-4" @submit.prevent="submit">
      <div v-for="field in fields" :key="field.key" class="space-y-1">
        <Label :for="field.key">{{ field.label }}</Label>
        <Input
          :id="field.key"
          v-model="form[field.key]"
          :type="field.type"
          :autocomplete="field.autocomplete"
          :aria-describedby="field.key === 'token' ? 'token-hint' : undefined"
          required
        />
        <div v-if="field.key === 'token'" id="token-hint" class="space-y-1 text-sm text-muted-foreground">
          <p>identity-api 啟動時印在日誌的一次性字串。請使用最後一筆，服務重啟後會換新。查詢指令範例：</p>
          <code class="block break-keep rounded-md bg-muted px-2 py-1 font-mono text-xs">docker compose logs identity-api | grep 啟動權杖 | tail -1</code>
        </div>
      </div>

      <ErrorNotice v-model:waiting="waiting" :error="error" />
      <p v-for="message in Object.values(error?.errors ?? {}).flat()" :key="message" class="text-sm text-destructive">{{ message }}</p>

      <Button type="submit" class="w-full" :disabled="isSubmitting || waiting">建立管理員</Button>
    </form>
  </main>
</template>

<script setup lang="ts">
import { onMounted } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { useConfirmEmailChange } from '@/composables/useAccountEdit'

const route = useRoute()
const { isConfirming, error, result, confirm } = useConfirmEmailChange()

onMounted(() => {
  const token = route.query.token
  if (typeof token === 'string' && token.length > 0) {
    confirm(token)
  }
})
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4">
    <div class="w-full max-w-sm rounded-lg border bg-card p-8 text-center shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">確認 Email 變更</h1>
      <p v-if="isConfirming" class="mt-4 text-muted-foreground">處理中...</p>
      <div v-else-if="result" class="mt-4 space-y-2">
        <p class="text-card-foreground">{{ result.message }}</p>
        <p class="text-sm text-muted-foreground">新的登入 Email：{{ result.email }}</p>
        <RouterLink to="/login" class="block pt-2 text-sm underline">前往登入</RouterLink>
      </div>
      <p v-else-if="error" class="mt-4 text-destructive">{{ error.title }}</p>
      <p v-else class="mt-4 text-muted-foreground">連結中缺少驗證權杖。</p>
    </div>
  </main>
</template>

<style scoped></style>

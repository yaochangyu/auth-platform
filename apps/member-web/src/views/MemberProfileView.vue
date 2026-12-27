<script setup lang="ts">
import { computed, onMounted, shallowRef } from 'vue'
import ChangePasswordForm from '@/components/ChangePasswordForm.vue'
import EmployeeEmailVerificationBanner from '@/components/EmployeeEmailVerificationBanner.vue'
import { fetchPasswordStatus } from '@/composables/usePasswordStatus'
import { useAuthStore } from '@/stores/auth'

const store = useAuthStore()

// 社群登入不經登入表單的提示，在會員中心首頁補上。
const expiresAt = shallowRef<string | null>(null)
const isDatabaseUser = computed(() => store.profile?.authSource === 'database')
const needsEmailVerification = computed(() => store.profile?.authSource === 'ldap' && !store.profile.emailVerifiedAt)

onMounted(async () => {
  const result = await fetchPasswordStatus()
  const status = result !== 'connection-error' ? result : null
  expiresAt.value = status?.expiringSoon || status?.expired ? (status.expiresAt ?? null) : null
})

onMounted(() => {
  if (!store.profile) {
    store.fetchProfile()
  }
})
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-md space-y-6 rounded-lg border bg-card p-8 shadow-sm">
      <div v-if="store.profile">
        <h1 class="text-2xl font-semibold text-card-foreground">會員中心</h1>
        <dl class="mt-4 space-y-2 text-sm">
          <div class="flex justify-between">
            <dt class="text-muted-foreground">Email</dt>
            <dd class="text-card-foreground">{{ store.profile.email }}</dd>
          </div>
          <div class="flex justify-between">
            <dt class="text-muted-foreground">暱稱</dt>
            <dd class="text-card-foreground">{{ store.profile.displayName }}</dd>
          </div>
          <div class="flex justify-between">
            <dt class="text-muted-foreground">狀態</dt>
            <dd class="text-card-foreground">{{ store.profile.status }}</dd>
          </div>
        </dl>
      </div>

      <EmployeeEmailVerificationBanner v-if="needsEmailVerification" />

      <div class="border-t pt-6">
        <h2 class="text-lg font-semibold text-card-foreground">修改密碼</h2>
        <p v-if="expiresAt" class="mt-2 text-sm text-destructive">
          密碼到期日：{{ new Date(expiresAt).toLocaleDateString('zh-TW') }}，請儘早變更。
        </p>
        <div class="mt-4">
          <ChangePasswordForm />
        </div>
      </div>

      <div class="space-y-2 border-t pt-6">
        <RouterLink to="/account/edit" class="block text-sm text-muted-foreground hover:underline">
          {{ isDatabaseUser ? '編輯顯示名稱與登入 Email →' : '編輯顯示名稱 →' }}
        </RouterLink>
        <RouterLink to="/two-factor" class="block text-sm text-muted-foreground hover:underline">
          二階段驗證（Authenticator）→
        </RouterLink>
        <RouterLink to="/devices" class="block text-sm text-muted-foreground hover:underline">
          管理登入中的裝置 →
        </RouterLink>
        <RouterLink to="/login-history" class="block text-sm text-muted-foreground hover:underline">
          查看登入紀錄 →
        </RouterLink>
        <RouterLink v-if="isDatabaseUser" to="/social-identities" class="block text-sm text-muted-foreground hover:underline">
          已綁定的社群帳號與密碼設定 →
        </RouterLink>
        <RouterLink to="/connected-apps" class="text-sm text-muted-foreground hover:underline">
          管理已連結的應用程式 →
        </RouterLink>
      </div>
    </div>
  </main>
</template>

<style scoped></style>

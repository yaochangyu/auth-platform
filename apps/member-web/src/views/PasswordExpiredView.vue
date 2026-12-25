<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import ChangePasswordForm from '@/components/ChangePasswordForm.vue'
import ExpiredPasswordForm from '@/components/ExpiredPasswordForm.vue'
import { Button } from '@/components/ui/button'
import { usePasswordReset } from '@/composables/usePasswordReset'
import { fetchPasswordStatus } from '@/composables/usePasswordStatus'
import { safeReturnUrl } from '@/lib/safeReturnUrl'
import { useAuthStore } from '@/stores/auth'

const route = useRoute()
const router = useRouter()
const store = useAuthStore()
// 剛從登入表單過來：持票證、尚未登入。否則是已登入的 Session（即將到期主動變更，或授權端導來的到期）。
const changeToken = store.changeToken
const requireCurrentPassword = store.passwordExpiredTrigger === 'reset'
const expired = ref(changeToken !== null)
const ready = ref(changeToken !== null)
const isLdapExpired = computed(() => !changeToken && expired.value && store.profile?.authSource === 'ldap')

const { isSubmitting: isSendingReset, error: resetError, forgotPasswordResult, forgotPassword } = usePasswordReset()

onMounted(async () => {
  if (changeToken) {
    return
  }

  if (!(await store.fetchProfile())) {
    router.replace({ path: '/login', query: { returnUrl: route.fullPath } })
    return
  }

  expired.value = (await fetchPasswordStatus())?.changeRequired ?? false
  ready.value = true
})

function sendResetEmail() {
  if (store.profile) {
    forgotPassword({ email: store.profile.email })
  }
}

function finish(returnUrl: string) {
  store.changeToken = null
  store.passwordExpiredTrigger = null
  window.location.assign(returnUrl)
}
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4">
    <div v-if="ready" class="w-full max-w-sm rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">
        {{ requireCurrentPassword ? '請設定新密碼' : expired ? '密碼已到期' : '變更密碼' }}
      </h1>
      <p class="mt-2 text-sm text-muted-foreground">
        {{
          requireCurrentPassword
            ? '請先設定新密碼後繼續。'
            : expired
              ? '密碼超過 180 天未變更，' + (isLdapExpired ? '請透過信箱連結重設密碼後繼續。' : '請設定新密碼後繼續。')
              : ''
        }}<template v-if="!isLdapExpired">新密碼不可與目前或最近 3 次用過的密碼相同。</template>
      </p>
      <div class="mt-6">
        <ExpiredPasswordForm
          v-if="changeToken"
          :change-token="changeToken"
          :require-current-password="requireCurrentPassword"
          @changed="(url) => finish(url ?? '/member')"
        />
        <div v-else-if="isLdapExpired" class="space-y-4">
          <p v-if="forgotPasswordResult" class="text-sm text-card-foreground">{{ forgotPasswordResult.message }}</p>
          <p v-if="resetError" class="text-sm text-destructive">{{ resetError.title }}</p>
          <Button v-if="!forgotPasswordResult" type="button" class="w-full" :disabled="isSendingReset" @click="sendResetEmail">
            {{ isSendingReset ? '寄送中...' : '寄送重設信' }}
          </Button>
        </div>
        <ChangePasswordForm v-else @changed="finish(safeReturnUrl(route.query.returnUrl))" />
      </div>
    </div>
  </main>
</template>

<style scoped></style>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import ChangePasswordForm from '@/components/ChangePasswordForm.vue'
import ExpiredPasswordForm from '@/components/ExpiredPasswordForm.vue'
import LdapExpiredResetPrompt from '@/components/LdapExpiredResetPrompt.vue'
import { clearConnectionError, getNavigationSeq, showConnectionError } from '@/composables/useConnectionBanner'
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

const heading = computed(() => {
  if (requireCurrentPassword) return '請設定新密碼'
  return expired.value ? '密碼已到期' : '變更密碼'
})

const description = computed(() => {
  if (requireCurrentPassword) {
    return '請先設定新密碼後繼續。新密碼不可與目前或最近 3 次用過的密碼相同。'
  }
  if (!expired.value) {
    return '新密碼不可與目前或最近 3 次用過的密碼相同。'
  }
  if (isLdapExpired.value) {
    return '密碼超過 180 天未變更，請透過信箱連結重設密碼後繼續。'
  }
  return '密碼超過 180 天未變更，請設定新密碼後繼續。新密碼不可與目前或最近 3 次用過的密碼相同。'
})

async function load() {
  const seq = getNavigationSeq()
  clearConnectionError(seq)
  const profileStatus = await store.fetchProfile()
  if (seq !== getNavigationSeq()) return
  if (profileStatus === 'connection-error') {
    showConnectionError(load, seq)
    return
  }
  if (profileStatus === 'unauthenticated') {
    router.replace({ path: '/login', query: { returnUrl: route.fullPath } })
    return
  }

  const pwStatus = await fetchPasswordStatus()
  if (seq !== getNavigationSeq()) return
  if (pwStatus === 'connection-error') {
    showConnectionError(load, seq)
    return
  }

  expired.value = pwStatus?.changeRequired ?? false
  ready.value = true
}

onMounted(() => {
  if (changeToken) {
    return
  }
  void load()
})

function finish(returnUrl: string) {
  store.changeToken = null
  store.passwordExpiredTrigger = null
  window.location.assign(returnUrl)
}
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4">
    <div v-if="ready" class="w-full max-w-sm rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">{{ heading }}</h1>
      <p class="mt-2 text-sm text-muted-foreground">{{ description }}</p>
      <div class="mt-6">
        <ExpiredPasswordForm
          v-if="changeToken"
          :change-token="changeToken"
          :require-current-password="requireCurrentPassword"
          @changed="(url) => finish(url ?? '/member')"
        />
        <LdapExpiredResetPrompt v-else-if="isLdapExpired && store.profile" :email="store.profile.email" />
        <ChangePasswordForm v-else @changed="finish(safeReturnUrl(route.query.returnUrl))" />
      </div>
    </div>
  </main>
</template>

<style scoped></style>

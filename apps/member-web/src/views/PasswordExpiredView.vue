<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import ChangePasswordForm from '@/components/ChangePasswordForm.vue'
import ExpiredPasswordForm from '@/components/ExpiredPasswordForm.vue'
import { fetchPasswordStatus } from '@/composables/usePasswordStatus'
import { safeReturnUrl } from '@/lib/safeReturnUrl'
import { useAuthStore } from '@/stores/auth'

const route = useRoute()
const router = useRouter()
const store = useAuthStore()
// 剛從登入表單過來：持票證、尚未登入。否則是已登入的 Session（即將到期主動變更，或授權端導來的到期）。
const changeToken = store.changeToken
const expired = ref(changeToken !== null)
const ready = ref(changeToken !== null)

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

function finish(returnUrl: string) {
  store.changeToken = null
  window.location.assign(returnUrl)
}
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4">
    <div v-if="ready" class="w-full max-w-sm rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">{{ expired ? '密碼已到期' : '變更密碼' }}</h1>
      <p class="mt-2 text-sm text-muted-foreground">
        {{ expired ? '密碼超過 180 天未變更，請設定新密碼後繼續。' : '' }}新密碼不可與目前或最近 3 次用過的密碼相同。
      </p>
      <div class="mt-6">
        <ExpiredPasswordForm v-if="changeToken" :change-token="changeToken" @changed="(url) => finish(url ?? '/member')" />
        <ChangePasswordForm v-else @changed="finish(safeReturnUrl(route.query.returnUrl))" />
      </div>
    </div>
  </main>
</template>

<style scoped></style>

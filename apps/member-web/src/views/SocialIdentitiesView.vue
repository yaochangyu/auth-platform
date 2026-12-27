<script setup lang="ts">
import { apiFetch } from '@/lib/apiFetch'
import { isConnectionError } from '@/lib/connectionError'
import { onMounted, ref } from 'vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import SetPasswordForm from '@/components/SetPasswordForm.vue'
import SocialIdentityList from '@/components/SocialIdentityList.vue'
import { useSocialIdentities } from '@/composables/useSocialIdentities'
import type { ProblemDetails, SocialProviderName } from '@/types/auth'

const { isLoading, isSubmitting, error, identities, hasPassword, codeSent, passwordSet, linkResult, fetchIdentities, link, unlink, sendSetPasswordCode, setPassword } = useSocialIdentities()
const providers = ref<SocialProviderName[]>([])
const providerError = ref<ProblemDetails | null>(null)
const waiting = ref(false)

onMounted(async () => {
  await fetchIdentities()
  const response = await apiFetch(`${import.meta.env.VITE_API_BASE_URL ?? ''}/api/v1/auth/external/providers`)
  if (response.ok) {
    providers.value = ((await response.json()) as { providers: SocialProviderName[] }).providers
  } else if (isConnectionError(response)) {
    providerError.value = (await response.json()) as ProblemDetails
  }
})
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-md space-y-6 rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">已綁定的社群帳號</h1>

      <p v-if="linkResult" class="text-sm" :class="linkResult.ok ? 'text-green-700' : 'text-destructive'" role="status">{{ linkResult.message }}</p>
      <p v-if="passwordSet" class="text-sm text-green-700" role="status">密碼已設定。</p>
      <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>

      <template v-else>
        <SocialIdentityList
          v-if="error?.status !== 0"
          :identities="identities"
          :providers="providers"
          :has-password="hasPassword"
          :is-submitting="isSubmitting || waiting"
          @link="link"
          @unlink="unlink"
        />
        <ProblemNotice v-if="hasPassword" v-model:waiting="waiting" :error="error ?? providerError" />
        <div v-if="!hasPassword" class="border-t pt-6">
          <SetPasswordForm
            :code-sent="codeSent"
            :is-submitting="isSubmitting"
            :error="error"
            @send-code="sendSetPasswordCode"
            @submit="(payload) => setPassword(payload.code, payload.newPassword, payload.confirmPassword)"
          />
        </div>
      </template>

      <RouterLink to="/member" class="block text-sm text-muted-foreground hover:underline">← 回會員中心</RouterLink>
    </div>
  </main>
</template>

<style scoped></style>

<script setup lang="ts">
import { onMounted, ref } from 'vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import SetPasswordForm from '@/components/SetPasswordForm.vue'
import SocialIdentityList from '@/components/SocialIdentityList.vue'
import { useSocialIdentities } from '@/composables/useSocialIdentities'

const {
  isLoading,
  isSubmitting,
  error,
  loadFailed,
  providerError,
  identities,
  providers,
  hasPassword,
  codeSent,
  passwordSet,
  linkResult,
  fetchIdentities,
  link,
  unlink,
  sendSetPasswordCode,
  setPassword,
} = useSocialIdentities()
const waiting = ref(false)

onMounted(fetchIdentities)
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
          :identities="identities"
          :providers="providers"
          :has-password="hasPassword"
          :is-submitting="isSubmitting || waiting"
          :load-failed="loadFailed"
          @link="link"
          @unlink="unlink"
        />
        <ProblemNotice v-if="hasPassword" v-model:waiting="waiting" :error="error ?? providerError" />
        <div v-if="!hasPassword" class="border-t pt-6">
          <SetPasswordForm
            :code-sent="codeSent"
            :is-submitting="isSubmitting"
            :error="error ?? providerError"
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

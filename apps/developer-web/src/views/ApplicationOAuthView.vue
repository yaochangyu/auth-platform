<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import ApplicationStatusBadge from '@/components/ApplicationStatusBadge.vue'
import ClientSecretsPanel from '@/components/ClientSecretsPanel.vue'
import OAuthClientForm from '@/components/OAuthClientForm.vue'
import { useApplications } from '@/composables/useApplications'
import { useOAuthClient } from '@/composables/useOAuthClient'
import type { OAuthClientRequest } from '@/types/oauthClient'

const applicationId = String(useRoute().params.applicationId)
const { application, error: appError, fetchOne } = useApplications()
const { isLoading, isSaving, error, client, issuedSecret, fetchClient, save, issueSecret, revokeSecret, dismissSecret } =
  useOAuthClient(applicationId)
const saved = ref(false)
const displayError = computed(() => error.value ?? (appError.value?.status === 0 ? appError.value : null))

const isPendingReview = computed(() => application.value?.status === 'PendingReview')
const canIssueSecret = computed(() => application.value?.status === 'Active')

onMounted(async () => {
  await Promise.all([fetchOne(applicationId), fetchClient()])
})

async function onSubmit(request: OAuthClientRequest) {
  saved.value = await save(request)
}
</script>

<template>
  <main class="mx-auto max-w-xl space-y-8 px-4 py-8">
    <RouterLink :to="`/apps/${applicationId}`" class="text-sm text-muted-foreground hover:underline">← 返回應用程式</RouterLink>

    <div class="flex flex-wrap items-center gap-3">
      <h1 class="text-2xl font-semibold text-foreground">OAuth 2.1 設定</h1>
      <ApplicationStatusBadge v-if="application" :status="application.status" />
    </div>

    <div
      v-if="isPendingReview"
      class="rounded-lg border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-900"
    >
      申請單審核中，OAuth 2.1 設定已鎖定唯讀；核准上線（Active）後才可發行 Client Secret。
    </div>

    <div class="space-y-1 rounded-lg border border-border px-4 py-3 text-sm text-muted-foreground">
      <p class="font-medium text-foreground">整合注意事項</p>
      <p>Token 綁定使用者授權當下的登入：使用者登出、切換帳號或登入過期（閒置 14 天，最長 30 天）後即失效。</p>
      <p>換票回 <code>invalid_grant</code> 時，請結束你應用程式自己的登入 Session，並重新導向授權。</p>
      <p>行動 App 建議以獨立（ephemeral）瀏覽器工作階段登入，避免使用者在手機瀏覽器切換帳號時一併被登出。</p>
    </div>

    <p v-if="isLoading && !client" class="text-sm text-muted-foreground">載入中...</p>
    <p v-if="displayError && !displayError.errors" class="text-sm text-destructive">{{ displayError.title }}</p>

    <template v-if="client">
      <p class="text-sm text-muted-foreground">Client ID：<code>{{ client.clientId }}</code></p>
      <p v-if="saved" class="text-sm text-emerald-700">已儲存 OAuth 設定。</p>

      <!-- 儲存後以最新內容重建表單（key），例如切換類型後 Secret 區塊會跟著出現或消失 -->
      <OAuthClientForm
        :key="JSON.stringify(client.redirectUris) + client.clientType + (isPendingReview ? '-locked' : '')"
        :client="client"
        :is-saving="isSaving"
        :disabled="isPendingReview"
        :errors="error?.errors"
        @submit="onSubmit"
      />

      <ClientSecretsPanel
        v-if="client.clientType === 'Confidential'"
        :secrets="client.secrets"
        :issued-secret="issuedSecret"
        :is-busy="isSaving"
        :can-issue="canIssueSecret"
        @issue="issueSecret"
        @revoke="revokeSecret"
        @dismiss="dismissSecret"
      />
      <p v-else class="text-sm text-muted-foreground">Public Client 不使用 Client Secret；改為 Confidential 並儲存後即可發行。</p>
    </template>
  </main>
</template>

<style scoped></style>

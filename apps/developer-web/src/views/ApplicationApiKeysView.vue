<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { useRoute } from 'vue-router'
import ApiKeyForm from '@/components/ApiKeyForm.vue'
import ApiKeyList from '@/components/ApiKeyList.vue'
import ApplicationStatusBadge from '@/components/ApplicationStatusBadge.vue'
import IssuedApiKeyAlert from '@/components/IssuedApiKeyAlert.vue'
import { useApiKeys } from '@/composables/useApiKeys'
import { useApplications } from '@/composables/useApplications'

const applicationId = String(useRoute().params.applicationId)
const { application, error: appError, fetchOne } = useApplications()
const { isLoading, isSaving, error, list, issued, fetchKeys, create, revoke, dismissIssued } = useApiKeys(applicationId)

const canCreateKey = computed(() => application.value?.status === 'Active')
const displayError = computed(() => error.value ?? (appError.value?.status === 0 ? appError.value : null))

onMounted(async () => {
  await Promise.all([fetchOne(applicationId), fetchKeys()])
})
</script>

<template>
  <main class="mx-auto max-w-xl space-y-6 px-4 py-8">
    <RouterLink :to="`/apps/${applicationId}`" class="text-sm text-muted-foreground hover:underline">← 返回應用程式</RouterLink>
    <div class="flex flex-wrap items-center gap-3">
      <h1 class="text-2xl font-semibold text-foreground">機器存取憑據（API Key）</h1>
      <ApplicationStatusBadge v-if="application" :status="application.status" />
    </div>
    <p class="text-sm text-muted-foreground">
      供沒有固定 IP 的後端服務呼叫平台。請求需帶 X-Api-Key、X-Timestamp（±5 分鐘內）與 X-Signature（以 API Secret 對
      Method、Path、Timestamp、Body 計算的 HMAC-SHA256）。
    </p>

    <div
      v-if="application && !canCreateKey"
      class="rounded-lg border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-900"
    >
      應用程式核准上線（Active）後才可建立新的 API Key。
    </div>

    <p v-if="displayError && !displayError.errors" class="text-sm text-destructive">{{ displayError.title }}</p>

    <IssuedApiKeyAlert v-if="issued" :issued="issued" @dismiss="dismissIssued" />

    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <ApiKeyList v-else :keys="list.items" :is-busy="isSaving" :hide-empty="displayError?.status === 0" @revoke="revoke" />

    <ApiKeyForm
      :allowed-scopes="list.allowedScopes"
      :is-saving="isSaving"
      :disabled="!canCreateKey"
      :errors="error?.errors"
      @submit="create"
    />
  </main>
</template>

<style scoped></style>

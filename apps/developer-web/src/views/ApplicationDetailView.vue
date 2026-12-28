<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import ActivityLogsPanel from '@/components/ActivityLogsPanel.vue'
import ApplicationForm from '@/components/ApplicationForm.vue'
import ApplicationStatusBadge from '@/components/ApplicationStatusBadge.vue'
import ApplicationSubmissionForm from '@/components/ApplicationSubmissionForm.vue'
import FieldConsentsEditor from '@/components/FieldConsentsEditor.vue'
import OAuthQuickstartPanel from '@/components/OAuthQuickstartPanel.vue'
import { useApplications } from '@/composables/useApplications'
import { useOAuthClient } from '@/composables/useOAuthClient'
import type { ApplicationRequest, CreateApplicationRequest, FieldConsentItem } from '@/types/application'

const applicationId = String(useRoute().params.applicationId)
const { isLoading, isSaving, error, application, fetchOne, update, resubmit, updateFieldConsents } = useApplications()
const { client, isLoading: isClientLoading, error: clientError, fetchClient } = useOAuthClient(applicationId)
const saved = ref(false)
const resubmitted = ref(false)
const fieldsSaved = ref(false)
// 重新送審會寫入變更紀錄但不換頁，換 key 讓歷史清單重新載入。
const activityLogsVersion = ref(0)
const displayError = computed(() => error.value ?? (clientError.value?.status === 0 ? clientError.value : null))
const activeFieldConsentDraft = computed(() => {
  if (!application.value) return []
  const app = application.value
  return app.status === 'PendingReview' || app.status === 'Rejected' || app.fieldChangeStatus !== 'None'
    ? app.pendingFieldConsents
    : app.approvedFieldConsents
})

onMounted(async () => {
  await Promise.all([fetchOne(applicationId), fetchClient()])
})

async function onSubmitUpdate(request: ApplicationRequest) {
  resubmitted.value = false
  fieldsSaved.value = false
  saved.value = await update(applicationId, request)
}

async function onSubmitResubmit(request: CreateApplicationRequest) {
  saved.value = false
  fieldsSaved.value = false
  if (await resubmit(applicationId, request)) {
    resubmitted.value = true
    activityLogsVersion.value++
    await fetchClient()
  }
}

async function onSaveFieldConsents(items: FieldConsentItem[]) {
  saved.value = false
  resubmitted.value = false
  fieldsSaved.value = await updateFieldConsents(applicationId, items)
}
</script>

<template>
  <main class="mx-auto max-w-2xl space-y-6 px-4 py-8">
    <RouterLink to="/apps" class="text-sm text-muted-foreground hover:underline">← 返回應用程式列表</RouterLink>

    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <p v-else-if="error && !application" class="text-sm text-destructive">{{ error.title }}</p>

    <template v-else-if="application">
      <div class="space-y-1">
        <div class="flex flex-wrap items-center gap-3">
          <h1 class="text-2xl font-semibold text-foreground">{{ application.name }}</h1>
          <ApplicationStatusBadge :status="application.status" />
        </div>
        <p class="text-sm text-muted-foreground">Client ID：<code>{{ application.clientId }}</code></p>
        <p class="text-sm text-muted-foreground">
          有效授權會員數：<span data-testid="active-member-count" class="font-medium text-foreground">{{ application.activeMemberCount }}</span>
        </p>
      </div>

      <div class="flex flex-wrap gap-4 text-sm font-medium">
        <RouterLink :to="`/apps/${applicationId}/oauth`" class="text-foreground underline">
          OAuth 2.1 設定與 Client Secret →
        </RouterLink>
        <RouterLink :to="`/apps/${applicationId}/api-keys`" class="text-foreground underline">
          機器存取憑據（API Key）→
        </RouterLink>
      </div>

      <div
        v-if="application.status === 'PendingReview'"
        class="rounded-lg border border-amber-300 bg-amber-50 p-4 text-sm text-amber-900"
      >
        <p class="font-medium">申請單審核中，內容已鎖定</p>
        <p class="mt-1">平台管理員審核期間暫時無法修改申請資料或 OAuth 設定；核准上線後將寄送通知信至聯絡窗口，屆時即可發行 Client Secret 與 API Key。</p>
      </div>

      <div
        v-else-if="application.status === 'Rejected'"
        class="rounded-lg border border-rose-300 bg-rose-50 p-4 text-sm text-rose-900"
      >
        <p class="font-medium">此申請單已被退件，請依下方原因修改後重新送出審核</p>
        <p class="mt-1 whitespace-pre-line">退件原因：{{ application.reviewComment ?? '（未提供詳細說明）' }}</p>
        <p v-if="application.reviewedAt" class="mt-1 text-xs text-rose-700">
          審核時間：{{ new Date(application.reviewedAt).toLocaleString() }}
        </p>
      </div>

      <div
        v-else-if="application.status === 'Suspended'"
        class="rounded-lg border border-destructive/40 bg-destructive/5 p-4 text-sm text-destructive"
      >
        <p class="font-medium">此應用程式目前已被管理員停用</p>
        <p class="mt-1">所有授權、Token 與 API Key 皆已失效，若有疑問請洽平台管理員。</p>
      </div>

      <p v-if="displayError && !displayError.errors" class="text-sm text-destructive">{{ displayError.title }}</p>
      <p v-if="saved" class="text-sm text-emerald-700">已儲存變更。</p>
      <p v-if="resubmitted" class="text-sm text-emerald-700">已重新送出審核申請，目前狀態為「待審核」。</p>

      <ApplicationSubmissionForm
        v-if="application.status === 'Rejected' && client"
        :key="`resubmit-${application.updatedAt}-${client.redirectUris.join(',')}`"
        :initial-app="application"
        :initial-o-auth="client"
        :initial-field-consents="application.pendingFieldConsents"
        submit-label="重新送出審核"
        :is-saving="isSaving"
        :errors="error?.errors"
        @submit="onSubmitResubmit"
      />

      <template v-else-if="application.status !== 'Rejected'">
        <ApplicationForm
          :key="`edit-${application.updatedAt}-${application.status}`"
          :initial="application"
          submit-label="儲存變更"
          :is-saving="isSaving"
          :disabled="application.status === 'PendingReview'"
          :errors="error?.errors"
          @submit="onSubmitUpdate"
        />

        <FieldConsentsEditor
          :key="`fields-${application.updatedAt}-${application.fieldChangeStatus}`"
          :model-value="activeFieldConsentDraft"
          :field-change-status="application.fieldChangeStatus"
          :field-change-review-comment="application.fieldChangeReviewComment"
          :disabled="application.status !== 'Active'"
          :show-save-button="application.status === 'Active'"
          :is-saving="isSaving"
          :saved="fieldsSaved"
          :errors="error?.errors"
          @save="onSaveFieldConsents"
        />
      </template>

      <OAuthQuickstartPanel :client-id="application.clientId" :client="client" :is-client-loading="isClientLoading" />
      <ActivityLogsPanel :key="activityLogsVersion" :application-id="applicationId" />
    </template>
  </main>
</template>

<style scoped></style>

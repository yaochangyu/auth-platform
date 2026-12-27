<script setup lang="ts">
import { computed, onMounted, shallowRef } from 'vue'
import { useRoute } from 'vue-router'
import type { AdminApplication, ApplicationStatus, FieldChangeDecision } from '@/types/admin'
import ApplicationFieldConsentsPanel from '@/components/ApplicationFieldConsentsPanel.vue'
import ErrorNotice from '@/components/ErrorNotice.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from '@/components/ui/alert-dialog'
import { Button } from '@/components/ui/button'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { useAdminApplications } from '@/composables/useAdminApplications'

const applicationId = String(useRoute().params.applicationId)
const { isLoading, isSaving, error, application, lastChange, fetchOne, changeStatus, reviewFieldChanges } = useAdminApplications()
const reason = shallowRef('')
const fieldChangeReason = shallowRef('')
const fieldChangeNotice = shallowRef('')
const reviewNotice = shallowRef('')
const needsReviewConfirmation = shallowRef(false)
const isReviewActionDisabled = computed(
  () => isSaving.value || isLoading.value || needsReviewConfirmation.value,
)

onMounted(() => fetchOne(applicationId))

function canReviewApplication(app: AdminApplication | null): boolean {
  if (!app) {
    return false
  }
  return (
    app.status === 'PendingReview' ||
    app.status === 'Suspended' ||
    (app.status === 'Active' && app.fieldChangeStatus === 'PendingReview')
  )
}

async function reloadOnConflict(onReloaded: () => void) {
  const err = error.value
  const isStale = err?.status === 409 && err.type?.endsWith('/stale-review-version')
  const isConflict = err?.status === 409 && !err.type?.endsWith('/owner-suspended') && !isStale
  if (!isStale && !isConflict) {
    return
  }

  const message = isStale
    ? '內容已更新，請重新確認後再審核'
    : (err?.title || '內容已變更，請重新確認')
  await fetchOne(applicationId)
  if (!error.value) {
    reviewNotice.value = message
    needsReviewConfirmation.value = canReviewApplication(application.value)
    onReloaded()
  }
}

async function submitReview(
  action: () => Promise<boolean>,
  onSuccess?: () => void,
  onConflict?: (statusBefore: ApplicationStatus | undefined) => void,
) {
  reviewNotice.value = ''
  fieldChangeNotice.value = ''
  needsReviewConfirmation.value = false
  const statusBefore = application.value?.status
  if (await action()) {
    onSuccess?.()
    await fetchOne(applicationId)
    return
  }
  await reloadOnConflict(() => onConflict?.(statusBefore))
}

function clearReasonIfStatusChanged(statusBefore: ApplicationStatus | undefined) {
  if (application.value?.status !== statusBefore) {
    reason.value = ''
  }
}

function suspend() {
  return submitReview(
    () => changeStatus(applicationId, 'Suspended', reason.value),
    () => { reason.value = '' },
    clearReasonIfStatusChanged,
  )
}

function activate() {
  return submitReview(
    () => changeStatus(applicationId, 'Active', reason.value, application.value?.reviewVersion),
    () => { reason.value = '' },
    clearReasonIfStatusChanged,
  )
}

function reject() {
  return submitReview(
    () => changeStatus(applicationId, 'Rejected', reason.value, application.value?.reviewVersion),
    () => { reason.value = '' },
    clearReasonIfStatusChanged,
  )
}

function reviewField(decision: FieldChangeDecision, noticeText: string) {
  return submitReview(
    () => reviewFieldChanges(applicationId, decision, fieldChangeReason.value, application.value?.reviewVersion ?? ''),
    () => {
      fieldChangeReason.value = ''
      fieldChangeNotice.value = noticeText
    },
    () => {
      if (application.value?.status !== 'Active' || application.value?.fieldChangeStatus !== 'PendingReview') {
        fieldChangeReason.value = ''
      }
    },
  )
}
</script>

<template>
  <main class="mx-auto max-w-2xl space-y-6 px-4 py-8">
    <RouterLink to="/applications" class="text-sm text-muted-foreground hover:underline">← 返回應用程式列表</RouterLink>

    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <ErrorNotice :error="error" />
    <div
      v-if="reviewNotice"
      role="alert"
      class="flex flex-wrap items-center justify-between gap-3 rounded-md border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900"
    >
      <p>{{ reviewNotice }}</p>
      <Button
        v-if="needsReviewConfirmation"
        type="button"
        variant="outline"
        size="sm"
        @click="needsReviewConfirmation = false"
      >
        我已確認最新內容
      </Button>
    </div>

    <template v-if="application">
      <div class="space-y-3">
        <div class="flex items-center gap-3">
          <h1 class="text-2xl font-semibold text-foreground">{{ application.name }}</h1>
          <StatusBadge :status="application.status" />
          <span v-if="application.ownerStatus === 'Suspended'" class="rounded bg-rose-100 px-2 py-0.5 text-xs font-medium text-rose-700">
            擁有者已停權
          </span>
        </div>
        <p class="text-sm text-muted-foreground">{{ application.description }}</p>

        <div class="rounded-lg border bg-card p-4 text-sm">
          <h2 class="mb-2 font-medium text-card-foreground">申請單詳情與技術規格</h2>
          <dl class="grid grid-cols-[9rem_1fr] gap-x-3 gap-y-2">
            <dt class="text-muted-foreground">所屬團隊／公司</dt>
            <dd>{{ application.organizationName || '（未填寫）' }}</dd>

            <dt class="text-muted-foreground">申請用途／業務說明</dt>
            <dd class="whitespace-pre-line">{{ application.purpose || '（未填寫）' }}</dd>

            <dt class="text-muted-foreground">官網首頁</dt>
            <dd>
              <a
                v-if="application.homepageUrl"
                :href="application.homepageUrl"
                target="_blank"
                rel="noreferrer"
                class="underline"
              >
                {{ application.homepageUrl }}
              </a>
              <span v-else class="text-muted-foreground">（未填寫）</span>
            </dd>

            <dt class="text-muted-foreground">Logo 網址</dt>
            <dd class="break-all">
              <span v-if="application.logoUrl">{{ application.logoUrl }}</span>
              <span v-else class="text-muted-foreground">（未填寫）</span>
            </dd>

            <dt class="text-muted-foreground">Client ID</dt>
            <dd><code>{{ application.clientId }}</code></dd>

            <dt class="text-muted-foreground">客戶端類型</dt>
            <dd>{{ application.clientType ? (application.clientType === 'Public' ? '公用客戶端 (Public - 原生 App / SPA)' : '機密客戶端 (Confidential - 後端服務)') : '尚未設定' }}</dd>

            <dt class="text-muted-foreground">Redirect URIs</dt>
            <dd>
              <ul v-if="application.redirectUris.length > 0" class="space-y-0.5 font-mono text-xs">
                <li v-for="uri in application.redirectUris" :key="uri">{{ uri }}</li>
              </ul>
              <span v-else class="text-muted-foreground">（尚未設定）</span>
            </dd>

            <dt class="text-muted-foreground">Post-Logout URIs</dt>
            <dd>
              <ul v-if="application.postLogoutRedirectUris.length > 0" class="space-y-0.5 font-mono text-xs">
                <li v-for="uri in application.postLogoutRedirectUris" :key="uri">{{ uri }}</li>
              </ul>
              <span v-else class="text-muted-foreground">（無）</span>
            </dd>

            <dt class="text-muted-foreground">申請 Scopes</dt>
            <dd>
              <div v-if="application.scopes.length > 0" class="flex flex-wrap gap-1.5">
                <span v-for="scope in application.scopes" :key="scope" class="rounded bg-muted px-2 py-0.5 font-mono text-xs">
                  {{ scope }}
                </span>
              </div>
              <span v-else class="text-muted-foreground">（無）</span>
            </dd>

            <dt class="text-muted-foreground">擁有者</dt>
            <dd><code>{{ application.ownerMemberId }}</code></dd>

            <dt class="text-muted-foreground">聯絡窗口</dt>
            <dd>{{ application.contactEmail }}</dd>

            <template v-if="application.reviewedAt || application.reviewComment">
              <dt class="text-muted-foreground">上次審核</dt>
              <dd class="space-y-0.5">
                <p v-if="application.reviewComment">{{ application.reviewComment }}</p>
                <p v-if="application.reviewedAt" class="text-xs text-muted-foreground">
                  {{ new Date(application.reviewedAt).toLocaleString() }}
                </p>
              </dd>
            </template>
          </dl>
        </div>
      </div>

      <ApplicationFieldConsentsPanel
        v-model:reason="fieldChangeReason"
        :application="application"
        :review-disabled="isReviewActionDisabled"
        :notice="fieldChangeNotice"
        @approve="reviewField('Approve', '已核准欄位變更')"
        @reject="reviewField('Reject', '已退件欄位變更')"
      />

      <section class="space-y-3 rounded-lg border p-4">
        <h2 class="text-lg font-semibold text-foreground">審核與緊急斷路</h2>

        <template v-if="application.status === 'Rejected'">
          <p class="text-sm text-rose-700">
            此申請單已退件，等待申請人修改後重新送出審核。
          </p>
          <p v-if="application.reviewComment" class="text-sm text-muted-foreground">
            退件原因：{{ application.reviewComment }}
          </p>
        </template>

        <template v-else>
          <div class="space-y-2">
            <Label for="reason">
              {{ application.status === 'PendingReview' ? '審核意見／退件原因（退件時必填，核准選填）' : '原因（停用時必填，會寫入稽核紀錄）' }}
            </Label>
            <Textarea id="reason" v-model="reason" maxlength="500" />
            <p v-if="error?.errors?.reason" class="text-sm text-destructive">{{ error.errors.reason[0] }}</p>
          </div>

          <p v-if="application.ownerStatus === 'Suspended'" class="text-sm text-rose-700">
            擁有者已停權，須先復權才能核准或取消停用。
          </p>

          <div v-if="application.status === 'PendingReview'" class="flex flex-wrap gap-2">
            <Button :disabled="isReviewActionDisabled || application.ownerStatus === 'Suspended'" @click="activate">核准上線</Button>
            <Button variant="destructive" :disabled="isReviewActionDisabled" @click="reject">退件申請</Button>
          </div>

          <div v-else class="flex flex-wrap gap-2">
            <AlertDialog v-if="application.status !== 'Suspended'">
              <AlertDialogTrigger as-child>
                <Button variant="outline" :disabled="isSaving">停用應用程式（緊急斷路）</Button>
              </AlertDialogTrigger>
              <AlertDialogContent>
                <AlertDialogHeader>
                  <AlertDialogTitle>確定要停用「{{ application.name }}」？</AlertDialogTitle>
                  <AlertDialogDescription>
                    停用後會立即作廢該應用程式所有的授權、Token 與 API Key，且此操作無法復原：之後取消停用，使用者需要重新授權，
                    開發者需要重新發行 API Key。此動作會記錄在稽核紀錄中。
                  </AlertDialogDescription>
                </AlertDialogHeader>
                <AlertDialogFooter>
                  <AlertDialogCancel>取消</AlertDialogCancel>
                  <AlertDialogAction @click="suspend">確定停用</AlertDialogAction>
                </AlertDialogFooter>
              </AlertDialogContent>
            </AlertDialog>

            <Button
              v-if="application.status === 'Suspended'"
              :disabled="isReviewActionDisabled || application.ownerStatus === 'Suspended'"
              @click="activate"
            >
              取消停用
            </Button>
          </div>
        </template>

        <p v-if="lastChange?.circuitBreaker" class="text-sm text-muted-foreground" role="status">
          已作廢 {{ lastChange.circuitBreaker.revokedApiKeys }} 把 API Key、
          {{ lastChange.circuitBreaker.revokedAuthorizations }} 筆授權、{{ lastChange.circuitBreaker.revokedTokens }} 個 Token。
        </p>
      </section>

      <RouterLink :to="`/audit-logs?targetId=${application.id}`" class="inline-block text-sm font-medium text-foreground underline">
        查看這個應用程式的稽核紀錄 →
      </RouterLink>
    </template>
  </main>
</template>

<style scoped></style>

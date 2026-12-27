<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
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
import { FIELD_CONSENT_LABELS } from '@/types/admin'

const applicationId = String(useRoute().params.applicationId)
const { isLoading, isSaving, error, application, lastChange, fetchOne, changeStatus, reviewFieldChanges } = useAdminApplications()
const reason = ref('')
const fieldChangeReason = ref('')
const fieldChangeNotice = ref('')

const displayFieldConsents = computed(() => {
  if (!application.value) return []
  return application.value.status === 'PendingReview' || application.value.status === 'Rejected'
    ? application.value.pendingFieldConsents
    : application.value.approvedFieldConsents
})

onMounted(() => fetchOne(applicationId))

async function suspend() {
  if (await changeStatus(applicationId, 'Suspended', reason.value)) {
    reason.value = ''
    await fetchOne(applicationId)
  }
}

async function activate() {
  if (await changeStatus(applicationId, 'Active', reason.value)) {
    reason.value = ''
    await fetchOne(applicationId)
  }
}

async function reject() {
  if (await changeStatus(applicationId, 'Rejected', reason.value)) {
    reason.value = ''
    await fetchOne(applicationId)
  }
}

async function approveFieldChanges() {
  fieldChangeNotice.value = ''
  if (await reviewFieldChanges(applicationId, 'Approve', fieldChangeReason.value)) {
    fieldChangeReason.value = ''
    fieldChangeNotice.value = '已核准欄位變更'
  }
}

async function rejectFieldChanges() {
  fieldChangeNotice.value = ''
  if (await reviewFieldChanges(applicationId, 'Reject', fieldChangeReason.value)) {
    fieldChangeReason.value = ''
    fieldChangeNotice.value = '已退件欄位變更'
  }
}
</script>

<template>
  <main class="mx-auto max-w-2xl space-y-6 px-4 py-8">
    <RouterLink to="/applications" class="text-sm text-muted-foreground hover:underline">← 返回應用程式列表</RouterLink>

    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <ErrorNotice :error="error" />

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

      <section aria-label="申請的會員資料欄位" class="space-y-3 rounded-lg border bg-card p-4 text-sm">
        <h2 class="font-medium text-card-foreground">
          {{ application.status === 'PendingReview' || application.status === 'Rejected' ? '申請的會員資料欄位' : '目前生效的會員資料欄位' }}
        </h2>
        <p v-if="displayFieldConsents.length === 0" class="text-muted-foreground">（未申請會員資料欄位）</p>
        <ul v-else class="space-y-2">
          <li
            v-for="item in displayFieldConsents"
            :key="item.field"
            class="flex flex-wrap items-center justify-between gap-2 rounded border p-2.5"
          >
            <div class="flex items-center gap-2">
              <span class="font-medium">{{ FIELD_CONSENT_LABELS[item.field] ?? item.field }}</span>
              <span
                class="rounded px-1.5 py-0.5 text-xs"
                :class="item.required ? 'bg-rose-100 text-rose-800' : 'bg-muted text-muted-foreground'"
              >
                {{ item.required ? '必要' : '選填' }}
              </span>
            </div>
            <span class="text-muted-foreground">{{ item.purpose }}</span>
          </li>
        </ul>
      </section>

      <p v-if="fieldChangeNotice" class="text-sm text-emerald-700">{{ fieldChangeNotice }}</p>

      <section
        v-if="application.status === 'Active' && application.fieldChangeStatus === 'PendingReview'"
        aria-label="待審欄位變更"
        class="space-y-4 rounded-lg border border-amber-300 bg-amber-50/50 p-4 text-sm"
      >
        <h2 class="text-base font-semibold text-foreground">待審欄位變更（變更前後對比）</h2>

        <div class="grid gap-4 sm:grid-cols-2">
          <div class="space-y-2 rounded border bg-card p-3">
            <p class="font-medium text-muted-foreground">變更前（生效中）</p>
            <p v-if="application.approvedFieldConsents.length === 0" class="text-xs text-muted-foreground">（無）</p>
            <ul v-else class="space-y-1.5 text-xs">
              <li v-for="item in application.approvedFieldConsents" :key="`before-${item.field}`">
                <span class="font-medium">{{ FIELD_CONSENT_LABELS[item.field] ?? item.field }}</span>
                （{{ item.required ? '必要' : '選填' }}）：{{ item.purpose }}
              </li>
            </ul>
          </div>

          <div class="space-y-2 rounded border bg-card p-3">
            <p class="font-medium text-amber-900">變更後（待審申請）</p>
            <p v-if="application.pendingFieldConsents.length === 0" class="text-xs text-muted-foreground">（無）</p>
            <ul v-else class="space-y-1.5 text-xs">
              <li v-for="item in application.pendingFieldConsents" :key="`after-${item.field}`">
                <span class="font-medium">{{ FIELD_CONSENT_LABELS[item.field] ?? item.field }}</span>
                （{{ item.required ? '必要' : '選填' }}）：{{ item.purpose }}
              </li>
            </ul>
          </div>
        </div>

        <div class="space-y-2">
          <Label for="fieldChangeReason">欄位變更審核意見（退件必填，核准選填）</Label>
          <Textarea id="fieldChangeReason" v-model="fieldChangeReason" maxlength="500" />
        </div>

        <div class="flex flex-wrap gap-2">
          <Button type="button" :disabled="isSaving" @click="approveFieldChanges">核准欄位變更</Button>
          <Button type="button" variant="destructive" :disabled="isSaving" @click="rejectFieldChanges">退件欄位變更</Button>
        </div>
      </section>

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
            <Button :disabled="isSaving || application.ownerStatus === 'Suspended'" @click="activate">核准上線</Button>
            <Button variant="destructive" :disabled="isSaving" @click="reject">退件申請</Button>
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
              :disabled="isSaving || application.ownerStatus === 'Suspended'"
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

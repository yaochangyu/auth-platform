<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { ArrowLeft, ExternalLink, Inbox, LogIn, LogOut, RefreshCw, ShieldCheck } from '@lucide/vue'
import InboxDrawer from '@/components/InboxDrawer.vue'
import OAuthInspector from '@/components/OAuthInspector.vue'
import { useDemoHub } from '@/composables/useDemoHub'
import { useSiteDemo } from '@/composables/useSiteDemo'

const ALL_SCOPES = ['openid', 'profile', 'email', 'offline_access']

const route = useRoute()
const slug = computed(() => String(route.params.slug ?? ''))

const { config, applicationStatuses, refreshAll, fetchApplicationStatus, issueSiteSecret } = useDemoHub()
const {
  session,
  isLoading,
  isActing,
  error,
  loadSession,
  startSsoLogin,
  callUserInfo,
  refreshToken,
  revokeToken,
  logoutSite,
} = useSiteDemo(() => slug.value)

const selectedScopes = ref<string[]>(['openid', 'profile', 'email', 'offline_access'])
const inboxOpen = ref(false)
const actionError = ref<string | null>(null)
const isProvisionActing = ref(false)

const appStatus = computed(() => applicationStatuses.value[slug.value] ?? null)

watch(
  () => session.value?.site.defaultScopes,
  (defaults) => {
    if (defaults && defaults.length > 0) {
      selectedScopes.value = [...defaults]
    }
  },
  { immediate: true },
)

watch(slug, () => {
  loadSession()
})

onMounted(() => {
  refreshAll()
  loadSession()
})

function toggleScope(scope: string) {
  if (scope === 'openid') return
  const index = selectedScopes.value.indexOf(scope)
  if (index >= 0) {
    selectedScopes.value.splice(index, 1)
  } else {
    selectedScopes.value.push(scope)
  }
}

async function handleCheckStatus() {
  actionError.value = null
  isProvisionActing.value = true
  try {
    await fetchApplicationStatus(slug.value)
  } catch (err) {
    actionError.value = err instanceof Error ? err.message : '查詢失敗'
  } finally {
    isProvisionActing.value = false
  }
}

async function handleIssueSecret() {
  actionError.value = null
  isProvisionActing.value = true
  try {
    await issueSiteSecret(slug.value)
    await loadSession()
  } catch (err) {
    actionError.value = err instanceof Error ? err.message : '發行失敗'
  } finally {
    isProvisionActing.value = false
  }
}
</script>

<template>
  <div class="min-h-screen bg-slate-50">
    <div class="h-2" :style="{ backgroundColor: session?.site.accentColor ?? '#0f766e' }" />

    <header class="border-b border-slate-200 bg-white">
      <div class="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-4 px-6 py-4">
        <div class="flex items-center gap-3">
          <RouterLink
            to="/"
            class="inline-flex items-center gap-1 rounded-md border border-slate-300 px-2.5 py-1.5 text-xs font-medium text-slate-700 hover:bg-slate-50"
          >
            <ArrowLeft class="size-3.5" />
            返回 Hub
          </RouterLink>
          <div>
            <h1 class="text-lg font-bold text-slate-900">{{ session?.site.name ?? slug }}</h1>
            <p class="text-xs text-slate-500">{{ session?.site.description }}</p>
          </div>
        </div>

        <button
          type="button"
          class="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white px-3 py-1.5 text-xs font-medium text-slate-700 hover:bg-slate-50"
          @click="inboxOpen = true"
        >
          <Inbox class="size-4 text-teal-600" />
          驗證信 / OTP 捷徑
        </button>
      </div>
    </header>

    <main class="mx-auto max-w-5xl space-y-6 px-6 py-6">
      <p v-if="isLoading" class="text-sm text-slate-500">載入站台狀態中...</p>
      <p v-if="error" class="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-700">{{ error }}</p>
      <p v-if="actionError" class="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-700">{{ actionError }}</p>

      <template v-if="session">
        <p v-if="session.lastError" class="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-700">
          {{ session.lastError }}
        </p>

        <section
          v-if="!session.site.hasSecret"
          class="space-y-3 rounded-xl border border-amber-300 bg-amber-50 p-6 text-sm text-amber-950"
        >
          <h2 class="text-base font-semibold">此站台尚未完成審核或尚未發行 Client Secret</h2>
          <p class="text-xs text-amber-900">
            <template v-if="appStatus?.status === 'Rejected'">
              申請單已被退件（原因：{{ appStatus.reviewComment ?? '無' }}），請前往開發者後台修改資料後重新送出審核。
            </template>
            <template v-else-if="appStatus?.status === 'Active'">
              此申請單已通過管理員審核！請點選下方「發行 Secret 並啟用」取得憑證後即可測試 SSO 登入。
            </template>
            <template v-else>
              新建立的申請單須先由管理員在管理後台核准（本機預設管理員：<code class="font-mono">admin@demo.local</code> / <code class="font-mono">AdminDemo123!</code>），核准後再發行 Client Secret。
            </template>
          </p>

          <div class="flex flex-wrap gap-2 pt-1">
            <a
              v-if="config && session.site.developerApplicationId"
              :href="`${config.adminWebPublicBaseUrl}/applications/${session.site.developerApplicationId}`"
              target="_blank"
              rel="noreferrer"
              class="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white px-3 py-2 text-xs font-medium text-slate-800 hover:bg-slate-50"
            >
              <ShieldCheck class="size-4 text-teal-600" />
              前往管理後台審核
              <ExternalLink class="size-3" />
            </a>
            <a
              v-if="config && session.site.developerApplicationId && appStatus?.status === 'Rejected'"
              :href="`${config.developerWebPublicBaseUrl}/apps/${session.site.developerApplicationId}`"
              target="_blank"
              rel="noreferrer"
              class="inline-flex items-center gap-1.5 rounded-md border border-rose-300 bg-white px-3 py-2 text-xs font-medium text-rose-800 hover:bg-rose-50"
            >
              前往開發者後台修改重送
              <ExternalLink class="size-3" />
            </a>
            <button
              v-if="session.site.developerApplicationId"
              type="button"
              :disabled="isProvisionActing || !config?.developer.connected"
              class="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white px-3 py-2 text-xs font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50"
              @click="handleCheckStatus"
            >
              <RefreshCw class="size-3.5" />
              檢查審核狀態
            </button>
            <button
              v-if="session.site.developerApplicationId"
              type="button"
              :disabled="isProvisionActing || !config?.developer.connected"
              class="inline-flex items-center gap-1.5 rounded-md bg-teal-600 px-3.5 py-2 text-xs font-medium text-white hover:bg-teal-700 disabled:opacity-50"
              @click="handleIssueSecret"
            >
              發行 Secret 並啟用
            </button>
          </div>
        </section>

        <section v-else class="rounded-xl border border-slate-200 bg-white p-6 shadow-xs">
          <template v-if="session.authenticated">
            <div class="flex flex-wrap items-start justify-between gap-4">
              <div>
                <span class="inline-flex rounded-full bg-emerald-100 px-2.5 py-0.5 text-xs font-medium text-emerald-800">
                  已透過平台 SSO 登入本站
                </span>
                <h2 class="mt-2 text-xl font-semibold text-slate-900">
                  歡迎回來，{{ session.userInfo?.nickname ?? session.userInfo?.email ?? session.userInfo?.sub ?? '會員' }}
                </h2>
                <p class="mt-1 text-xs text-slate-500">
                  本站僅儲存「{{ session.site.name }}」獨立的本地 Session（<code class="font-mono">demo_site_{{ session.site.slug }}</code>）
                </p>
              </div>
              <button
                type="button"
                :disabled="isActing"
                class="inline-flex items-center gap-1.5 rounded-md border border-slate-300 px-3.5 py-2 text-xs font-medium text-slate-700 hover:bg-slate-50"
                @click="logoutSite"
              >
                <LogOut class="size-4" />
                登出本站（不影響其他站）
              </button>
            </div>

            <div class="mt-5 grid grid-cols-1 gap-4 rounded-lg bg-slate-50 p-4 text-sm sm:grid-cols-3">
              <div>
                <p class="text-xs text-slate-500">Email（UserInfo）</p>
                <p class="mt-0.5 font-medium text-slate-900">{{ session.userInfo?.email ?? '（未授權或未回傳）' }}</p>
              </div>
              <div>
                <p class="text-xs text-slate-500">暱稱</p>
                <p class="mt-0.5 font-medium text-slate-900">{{ session.userInfo?.nickname ?? '（未授權或未回傳）' }}</p>
              </div>
              <div>
                <p class="text-xs text-slate-500">會員唯一識別 (sub)</p>
                <p class="mt-0.5 truncate font-mono text-xs text-slate-700">{{ session.userInfo?.sub ?? '—' }}</p>
              </div>
            </div>
          </template>

          <template v-else>
            <div class="space-y-4">
              <div>
                <span class="inline-flex rounded-full bg-slate-100 px-2.5 py-0.5 text-xs font-medium text-slate-700">
                  尚未登入本站
                </span>
                <h2 class="mt-2 text-lg font-semibold text-slate-900">模擬外部應用程式「{{ session.site.name }}」登入頁</h2>
                <p class="mt-1 text-xs text-slate-500">
                  點選下方登入後，瀏覽器將透過 OAuth 2.1 Authorization Code + PKCE 導向 SSO 登入／註冊並跳出授權同意頁。
                </p>
              </div>

              <div>
                <p class="mb-2 text-xs font-medium text-slate-700">本次登入請求的 Scope：</p>
                <div class="flex flex-wrap gap-2">
                  <label
                    v-for="scope in ALL_SCOPES"
                    :key="scope"
                    class="inline-flex items-center gap-1.5 rounded-md border border-slate-200 px-3 py-1.5 text-xs"
                    :class="scope === 'openid' ? 'bg-slate-100 text-slate-500' : 'cursor-pointer hover:bg-slate-50'"
                  >
                    <input
                      type="checkbox"
                      :checked="selectedScopes.includes(scope)"
                      :disabled="scope === 'openid'"
                      @change="toggleScope(scope)"
                    />
                    <span class="font-mono">{{ scope }}</span>
                  </label>
                </div>
              </div>

              <button
                type="button"
                class="inline-flex items-center gap-2 rounded-md px-5 py-2.5 text-sm font-medium text-white shadow-xs"
                :style="{ backgroundColor: session.site.accentColor }"
                @click="startSsoLogin(selectedScopes)"
              >
                <LogIn class="size-4" />
                使用 Auth Platform SSO 登入
              </button>
            </div>
          </template>
        </section>

        <OAuthInspector
          :session="session"
          :is-acting="isActing"
          @call-user-info="callUserInfo"
          @refresh-token="refreshToken"
          @revoke-token="revokeToken"
        />
      </template>
    </main>

    <InboxDrawer
      :open="inboxOpen"
      :mailpit-url="config?.mailpitPublicUrl ?? 'http://localhost:8025'"
      :smspit-url="config?.smspitPublicUrl ?? 'http://localhost:8026'"
      @close="inboxOpen = false"
    />
  </div>
</template>

<style scoped></style>

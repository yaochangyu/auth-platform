<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { ArrowLeft, ExternalLink, Inbox, LogIn, LogOut, RefreshCw, ShieldCheck } from '@lucide/vue'
import InboxDrawer from '@/components/InboxDrawer.vue'
import OAuthInspector from '@/components/OAuthInspector.vue'
import RoleBadge from '@/components/RoleBadge.vue'
import ThemeToggle from '@/components/ThemeToggle.vue'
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

const memberDisplayName = computed(() => {
  const info = session.value?.userInfo
  if (!info) return '會員'
  const candidate = info.nickname ?? info.email ?? info.sub
  return typeof candidate === 'string' && candidate.trim().length > 0 ? candidate : '會員'
})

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
  <div class="min-h-screen bg-[var(--bg)] text-[var(--ink)]">
    <header class="border-b border-[var(--rule)] bg-[var(--surface)]">
      <div class="mx-auto flex max-w-[1120px] flex-wrap items-center justify-between gap-4 px-6 py-3.5">
        <div class="flex flex-wrap items-center gap-3">
          <RouterLink to="/" class="ui-btn-secondary">
            <ArrowLeft class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
            <span>返回工作台</span>
          </RouterLink>
          <div class="flex items-center gap-2">
            <span
              class="size-2.5 shrink-0 rounded-[2px]"
              :style="{ backgroundColor: session?.site.accentColor ?? 'var(--accent)' }"
              aria-hidden="true"
            />
            <div>
              <h1 class="text-base font-semibold leading-snug text-[var(--ink)]">
                {{ session?.site.name ?? slug }}
              </h1>
              <p v-if="session?.site.description" class="text-xs text-[var(--ink-2)]">
                {{ session.site.description }}
              </p>
            </div>
          </div>
        </div>

        <div class="flex flex-wrap items-center gap-2.5">
          <ThemeToggle />
          <button type="button" class="ui-btn-secondary" @click="inboxOpen = true">
            <Inbox class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
            <span>驗證信／OTP</span>
          </button>
        </div>
      </div>
    </header>

    <main class="mx-auto max-w-[1120px] space-y-6 px-6 py-7">
      <p v-if="isLoading" class="text-sm text-[var(--muted)]">載入站台狀態中</p>
      <p
        v-if="error"
        class="rounded-[10px] border border-[var(--danger)]/30 bg-[var(--danger-tint)] px-4 py-3 text-sm text-[var(--danger)]"
      >
        {{ error }}
      </p>
      <p
        v-if="actionError"
        class="rounded-[10px] border border-[var(--danger)]/30 bg-[var(--danger-tint)] px-4 py-3 text-sm text-[var(--danger)]"
      >
        {{ actionError }}
      </p>

      <template v-if="session">
        <!-- 視角橫幅 -->
        <div
          v-if="!session.site.hasSecret"
          class="flex flex-wrap items-center justify-between gap-3 rounded-[10px] border border-[var(--rule)] border-l-2 bg-[var(--surface)] px-4 py-3 text-xs"
          style="border-left-color: var(--warn)"
        >
          <div class="flex flex-wrap items-center gap-2.5">
            <RoleBadge role="admin" />
            <RoleBadge role="developer" />
            <span class="text-[var(--ink-2)]">
              <strong class="font-medium text-[var(--ink)]">目前視角：站台上架籌備中</strong>（尚未對外開放會員登入）— 請先依序完成：1. 管理員核准 → 2. 開發者發行 Secret → 3. 切換一般會員測試登入。
            </span>
          </div>
        </div>
        <div
          v-else
          class="flex flex-wrap items-center justify-between gap-3 rounded-[10px] border border-[var(--rule)] border-l-2 bg-[var(--surface)] px-4 py-3 text-xs"
          style="border-left-color: var(--accent)"
        >
          <div class="flex flex-wrap items-center gap-2.5">
            <RoleBadge role="member" label="目前扮演：一般會員" size="sm" />
            <span class="text-[var(--ink-2)]">
              正在瀏覽模擬外部網站「<strong class="font-medium text-[var(--ink)]">{{ session.site.name }}</strong>」（非 Auth Platform 本身）。點登入會導向 Auth Platform 驗證並詢問資料授權。
            </span>
          </div>
          <div class="flex flex-wrap items-center gap-2">
            <a
              v-if="config"
              :href="config.memberWebPublicBaseUrl"
              target="_blank"
              rel="noreferrer"
              class="ui-btn-secondary"
            >
              <span>開啟會員中心</span>
              <ExternalLink class="size-3.5 opacity-70" :stroke-width="1.5" />
            </a>
            <button type="button" class="ui-btn-secondary" @click="inboxOpen = true">
              <Inbox class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
              <span>驗證信捷徑</span>
            </button>
          </div>
        </div>

        <p
          v-if="session.lastError"
          class="rounded-[10px] border border-[var(--danger)]/30 bg-[var(--danger-tint)] px-4 py-3 text-sm text-[var(--danger)]"
        >
          {{ session.lastError }}
        </p>

        <!-- 未審核／未發證卡片 -->
        <section
          v-if="!session.site.hasSecret"
          class="ui-card space-y-4 p-6"
        >
          <div>
            <h2 class="text-base font-semibold text-[var(--ink)]">
              此站台尚未完成審核或尚未發行 Client Secret
            </h2>
            <p class="mt-1.5 text-xs leading-relaxed text-[var(--ink-2)]">
              <template v-if="appStatus?.status === 'Rejected'">
                申請單已退件（原因：{{ appStatus.reviewComment ?? '無' }}），請前往開發者後台修改資料後重新送出審核。
              </template>
              <template v-else-if="appStatus?.status === 'Active'">
                此申請單已通過管理員審核，請由開發者點選下方「發行 Secret 並啟用」取得憑證。
              </template>
              <template v-else>
                新建立的申請單須先由管理員在管理後台核准（本機預設管理員：<code class="font-mono">admin@demo.local</code> / <code class="font-mono">AdminDemo123!</code>），核准後再發行 Client Secret。
              </template>
            </p>
          </div>

          <div class="space-y-2.5 border-t border-[var(--rule)] pt-4">
            <div class="flex flex-wrap items-center gap-2.5">
              <RoleBadge role="admin" label="管理員操作" />
              <a
                v-if="config && session.site.developerApplicationId"
                :href="`${config.adminWebPublicBaseUrl}/applications/${session.site.developerApplicationId}`"
                target="_blank"
                rel="noreferrer"
                class="ui-btn-secondary"
              >
                <ShieldCheck class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
                <span>前往管理後台審核</span>
                <ExternalLink class="size-3.5 opacity-70" :stroke-width="1.5" />
              </a>
            </div>

            <div class="flex flex-wrap items-center gap-2.5">
              <RoleBadge role="developer" label="開發者操作" />
              <a
                v-if="config && session.site.developerApplicationId && appStatus?.status === 'Rejected'"
                :href="`${config.developerWebPublicBaseUrl}/apps/${session.site.developerApplicationId}`"
                target="_blank"
                rel="noreferrer"
                class="ui-btn-secondary"
              >
                <span>前往開發者後台修改重送</span>
                <ExternalLink class="size-3.5 opacity-70" :stroke-width="1.5" />
              </a>
              <button
                v-if="session.site.developerApplicationId"
                type="button"
                :disabled="isProvisionActing || !config?.developer.connected"
                class="ui-btn-secondary"
                @click="handleCheckStatus"
              >
                <RefreshCw class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
                <span>檢查審核狀態</span>
              </button>
              <button
                v-if="session.site.developerApplicationId"
                type="button"
                :disabled="isProvisionActing || !config?.developer.connected"
                class="ui-btn-primary"
                @click="handleIssueSecret"
              >
                發行 Secret 並啟用
              </button>
            </div>
          </div>
        </section>

        <!-- 模擬站台會員頁面 -->
        <section v-else class="ui-card p-6">
          <template v-if="session.authenticated">
            <div class="flex flex-wrap items-start justify-between gap-4">
              <div>
                <div class="flex items-center gap-2 text-xs font-medium text-[var(--ok)]">
                  <span class="size-1.5 rounded-full bg-[var(--ok)]" />
                  <span>已透過 Auth Platform SSO 登入</span>
                </div>
                <h2 class="mt-2 text-lg font-semibold text-[var(--ink)]">
                  已登入：{{ memberDisplayName }}
                </h2>
                <p class="mt-1 text-xs text-[var(--ink-2)]">
                  本站僅儲存「{{ session.site.name }}」獨立的本地工作階段（<code class="font-mono">demo_site_{{ session.site.slug }}</code>）。
                </p>
              </div>
              <button
                type="button"
                :disabled="isActing"
                class="ui-btn-secondary"
                @click="logoutSite"
              >
                <LogOut class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
                <span>登出本站（不影響其他站）</span>
              </button>
            </div>

            <div class="ui-code mt-5 grid grid-cols-1 gap-4 p-4 text-sm sm:grid-cols-3">
              <div>
                <p class="text-xs text-[var(--muted)]">Email（UserInfo）</p>
                <p class="mt-0.5 font-medium text-[var(--ink)]">
                  {{ session.userInfo?.email ?? '（未授權或未回傳）' }}
                </p>
              </div>
              <div>
                <p class="text-xs text-[var(--muted)]">暱稱</p>
                <p class="mt-0.5 font-medium text-[var(--ink)]">
                  {{ session.userInfo?.nickname ?? '（未授權或未回傳）' }}
                </p>
              </div>
              <div>
                <p class="text-xs text-[var(--muted)]">會員唯一識別（sub）</p>
                <p class="mt-0.5 truncate font-mono text-xs text-[var(--ink-2)]">
                  {{ session.userInfo?.sub ?? '—' }}
                </p>
              </div>
            </div>
          </template>

          <template v-else>
            <div class="space-y-4">
              <div>
                <div class="flex items-center gap-2 text-xs text-[var(--muted)]">
                  <span class="size-1.5 rounded-full bg-[var(--muted)]" />
                  <span>尚未登入本站</span>
                </div>
                <h2 class="mt-2 text-lg font-semibold text-[var(--ink)]">
                  模擬外部應用程式「{{ session.site.name }}」登入頁
                </h2>
                <p class="mt-1 text-xs text-[var(--ink-2)]">
                  點選下方登入後，瀏覽器將透過 OAuth 2.1 Authorization Code + PKCE 導向 SSO 登入／註冊並進入授權同意頁。
                </p>
              </div>

              <div>
                <p class="mb-2 text-xs font-medium text-[var(--ink-2)]">本次登入請求的 Scope</p>
                <div class="flex flex-wrap gap-2">
                  <label
                    v-for="scope in ALL_SCOPES"
                    :key="scope"
                    class="inline-flex items-center gap-1.5 rounded-[6px] border px-3 py-1.5 text-xs transition-colors duration-150"
                    :class="
                      scope === 'openid'
                        ? 'border-[var(--rule)] bg-[var(--raised)] text-[var(--muted)]'
                        : 'cursor-pointer border-[var(--rule-strong)] bg-[var(--surface)] text-[var(--ink)] hover:bg-[var(--raised)]'
                    "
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
                class="ui-btn-primary px-4 py-2.5 text-[13px]"
                @click="startSsoLogin(selectedScopes)"
              >
                <LogIn class="size-4" :stroke-width="1.5" />
                <span>使用 Auth Platform SSO 登入</span>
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

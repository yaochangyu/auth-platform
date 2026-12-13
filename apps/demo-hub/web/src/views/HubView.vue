<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import {
  ExternalLink,
  Inbox,
  KeyRound,
  Pencil,
  Plus,
  RefreshCw,
  ShieldCheck,
  Trash2,
  Unlink,
} from '@lucide/vue'
import InboxDrawer from '@/components/InboxDrawer.vue'
import RoleBadge from '@/components/RoleBadge.vue'
import RoleGuidePanel from '@/components/RoleGuidePanel.vue'
import SiteFormModal from '@/components/SiteFormModal.vue'
import ThemeToggle from '@/components/ThemeToggle.vue'
import { useDemoHub } from '@/composables/useDemoHub'
import type {
  CreateSitePayload,
  DemoSite,
  ProvisionSitePayload,
  UpdateSitePayload,
} from '@/types/demo'

const route = useRoute()
const {
  config,
  sites,
  applicationStatuses,
  siteAuthStates,
  siteAuthUsers,
  isLoading,
  error,
  refreshAll,
  linkDeveloperAccount,
  unlinkDeveloperAccount,
  createSite,
  provisionSite,
  fetchApplicationStatus,
  issueSiteSecret,
  updateSite,
  deleteSite,
} = useDemoHub()

const modalOpen = ref(false)
const inboxOpen = ref(false)
const editingSite = ref<DemoSite | null>(null)
const actingSlug = ref<string | null>(null)
const modalRef = ref<InstanceType<typeof SiteFormModal> | null>(null)

onMounted(refreshAll)

function openCreateModal() {
  editingSite.value = null
  modalOpen.value = true
}

function openEditModal(site: DemoSite) {
  editingSite.value = site
  modalOpen.value = true
}

async function handleCreateManual(payload: CreateSitePayload) {
  modalRef.value?.setSubmitting(true)
  modalRef.value?.setError(null)
  try {
    await createSite(payload)
    modalOpen.value = false
  } catch (err) {
    modalRef.value?.setError(err instanceof Error ? err.message : '建立失敗')
  } finally {
    modalRef.value?.setSubmitting(false)
  }
}

async function handleProvisionAuto(payload: ProvisionSitePayload) {
  modalRef.value?.setSubmitting(true)
  modalRef.value?.setError(null)
  try {
    await provisionSite(payload)
    modalOpen.value = false
  } catch (err) {
    modalRef.value?.setError(err instanceof Error ? err.message : '申請失敗')
  } finally {
    modalRef.value?.setSubmitting(false)
  }
}

async function handleUpdateSite(slug: string, payload: UpdateSitePayload) {
  modalRef.value?.setSubmitting(true)
  modalRef.value?.setError(null)
  try {
    await updateSite(slug, payload)
    modalOpen.value = false
  } catch (err) {
    modalRef.value?.setError(err instanceof Error ? err.message : '更新失敗')
  } finally {
    modalRef.value?.setSubmitting(false)
  }
}

async function handleCheckStatus(slug: string) {
  actingSlug.value = slug
  try {
    await fetchApplicationStatus(slug)
  } finally {
    actingSlug.value = null
  }
}

async function handleIssueSecret(slug: string) {
  actingSlug.value = slug
  try {
    await issueSiteSecret(slug)
  } finally {
    actingSlug.value = null
  }
}

async function handleDelete(site: DemoSite) {
  if (!window.confirm(`確定要刪除 Demo 站台「${site.name}」嗎？`)) return
  await deleteSite(site.slug)
}
</script>

<template>
  <div class="min-h-screen bg-[var(--bg)] text-[var(--ink)]">
    <header class="border-b border-[var(--rule)] bg-[var(--surface)]">
      <div class="mx-auto flex max-w-[1240px] flex-wrap items-center justify-between gap-4 px-6 py-3.5">
        <div class="flex flex-wrap items-baseline gap-2">
          <h1 class="text-[15px] font-semibold text-[var(--ink)]">Auth Platform</h1>
          <span class="text-xs text-[var(--muted)]" aria-hidden="true">/</span>
          <span class="text-sm text-[var(--ink-2)]">SSO 演示工作台</span>
        </div>

        <div class="flex flex-wrap items-center gap-2.5">
          <ThemeToggle />
          <button type="button" class="ui-btn-secondary" @click="inboxOpen = true">
            <Inbox class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
            <span>驗證信／OTP</span>
          </button>
          <button type="button" class="ui-btn-primary" @click="openCreateModal">
            <Plus class="size-4" :stroke-width="1.5" />
            <span>新增站台</span>
          </button>
        </div>
      </div>
    </header>

    <main class="mx-auto max-w-[1240px] space-y-7 px-6 py-7">
      <p
        v-if="typeof route.query.dev_error === 'string'"
        class="rounded-[10px] border border-[var(--danger)]/30 bg-[var(--danger-tint)] px-4 py-3 text-sm text-[var(--danger)]"
      >
        開發者帳號連結失敗：{{ route.query.dev_error }}
      </p>
      <p
        v-if="error"
        class="rounded-[10px] border border-[var(--danger)]/30 bg-[var(--danger-tint)] px-4 py-3 text-sm text-[var(--danger)]"
      >
        {{ error }}
      </p>

      <RoleGuidePanel
        :config="config"
        :sites="sites"
        :site-auth-states="siteAuthStates"
        :application-statuses="applicationStatuses"
        :acting-slug="actingSlug"
        @open-inbox="inboxOpen = true"
        @open-create-modal="openCreateModal"
        @link-developer="linkDeveloperAccount"
        @check-status="handleCheckStatus"
        @issue-secret="handleIssueSecret"
      />

      <section class="space-y-3.5">
        <div class="flex flex-wrap items-center justify-between gap-2">
          <div class="flex flex-wrap items-center gap-2.5">
            <h2 class="text-[15px] font-semibold text-[var(--ink)]">模擬外部網站</h2>
            <span class="font-mono text-xs text-[var(--muted)]">{{ sites.length }}</span>
            <RoleBadge role="member" label="一般會員體驗" size="sm" />
          </div>
          <span v-if="isLoading" class="text-xs text-[var(--muted)]">載入中</span>
        </div>

        <div class="grid grid-cols-1 gap-5 md:grid-cols-2">
          <article
            v-for="site in sites"
            :key="site.id"
            class="ui-card flex flex-col justify-between gap-4 p-5"
          >
            <div class="space-y-3.5">
              <div class="flex items-start justify-between gap-3">
                <div class="min-w-0">
                  <div class="flex flex-wrap items-center gap-2">
                    <span
                      class="size-2 shrink-0 rounded-[2px]"
                      :style="{ backgroundColor: site.accentColor }"
                      aria-hidden="true"
                    />
                    <h3 class="text-[15px] font-semibold text-[var(--ink)]">{{ site.name }}</h3>
                    <span class="font-mono text-xs text-[var(--muted)]">/sites/{{ site.slug }}</span>
                  </div>
                  <p class="mt-1 text-xs leading-relaxed text-[var(--ink-2)]">
                    {{ site.description || '模擬外部第三方網站串接平台 SSO 登入。' }}
                  </p>
                </div>

                <div class="flex shrink-0 items-center gap-1">
                  <button
                    type="button"
                    class="rounded-[6px] p-1.5 text-[var(--muted)] transition-colors duration-150 hover:bg-[var(--raised)] hover:text-[var(--ink)]"
                    title="編輯設定（開發者）"
                    @click="openEditModal(site)"
                  >
                    <Pencil class="size-4" :stroke-width="1.5" />
                  </button>
                  <button
                    type="button"
                    class="rounded-[6px] p-1.5 text-[var(--muted)] transition-colors duration-150 hover:bg-[var(--danger-tint)] hover:text-[var(--danger)]"
                    title="刪除站台"
                    @click="handleDelete(site)"
                  >
                    <Trash2 class="size-4" :stroke-width="1.5" />
                  </button>
                </div>
              </div>

              <!-- 即時狀態 -->
              <div class="flex items-center gap-2 text-xs">
                <template v-if="!site.hasSecret">
                  <span
                    class="size-1.5 rounded-full"
                    :style="{
                      backgroundColor:
                        applicationStatuses[site.slug]?.status === 'Rejected'
                          ? 'var(--danger)'
                          : applicationStatuses[site.slug]?.status === 'Active'
                            ? 'var(--ok)'
                            : 'var(--warn)',
                    }"
                  />
                  <span
                    class="font-medium"
                    :style="{
                      color:
                        applicationStatuses[site.slug]?.status === 'Rejected'
                          ? 'var(--danger)'
                          : applicationStatuses[site.slug]?.status === 'Active'
                            ? 'var(--ok)'
                            : 'var(--warn)',
                    }"
                  >
                    <template v-if="applicationStatuses[site.slug]?.status === 'Rejected'">申請單已退件</template>
                    <template v-else-if="applicationStatuses[site.slug]?.status === 'Active'">已核准待發行 Secret</template>
                    <template v-else>待管理員審核／未發行 Secret</template>
                  </span>
                </template>
                <template v-else-if="siteAuthStates[site.slug]">
                  <span class="size-1.5 rounded-full bg-[var(--ok)]" />
                  <span class="truncate font-medium text-[var(--ok)]" :title="siteAuthUsers[site.slug] ?? '會員已登入'">
                    已登入 · {{ siteAuthUsers[site.slug] ?? '會員' }}
                  </span>
                </template>
                <template v-else>
                  <span class="size-1.5 rounded-full bg-[var(--muted)]" />
                  <span class="text-[var(--muted)]">就緒・尚未登入</span>
                </template>
              </div>

              <div class="ui-code space-y-1 px-3.5 py-2.5 font-mono text-[11px]">
                <p class="truncate">
                  <span class="text-[var(--muted)]">Client ID:</span>
                  <span class="ml-1.5 text-[var(--ink)]">{{ site.clientId }}</span>
                </p>
                <p class="truncate">
                  <span class="text-[var(--muted)]">Redirect URI:</span>
                  <span class="ml-1.5">{{ site.redirectUri }}</span>
                </p>
                <p class="truncate">
                  <span class="text-[var(--muted)]">Scopes:</span>
                  <span class="ml-1.5">{{ site.defaultScopes.join(' ') }}</span>
                </p>
              </div>

              <div
                v-if="!site.hasSecret && site.developerApplicationId"
                class="space-y-2.5 rounded-[8px] border border-[var(--rule)] border-l-2 px-3.5 py-3 text-xs"
                :style="{
                  borderLeftColor:
                    applicationStatuses[site.slug]?.status === 'Rejected'
                      ? 'var(--danger)'
                      : applicationStatuses[site.slug]?.status === 'Active'
                        ? 'var(--ok)'
                        : 'var(--warn)',
                  backgroundColor:
                    applicationStatuses[site.slug]?.status === 'Rejected'
                      ? 'var(--danger-tint)'
                      : applicationStatuses[site.slug]?.status === 'Active'
                        ? 'var(--ok-tint)'
                        : 'var(--warn-tint)',
                }"
              >
                <p class="font-medium text-[var(--ink)]">
                  <template v-if="applicationStatuses[site.slug]?.status === 'Rejected'">
                    申請單已退件：{{ applicationStatuses[site.slug]?.reviewComment ?? '請至開發者後台查看' }}
                  </template>
                  <template v-else-if="applicationStatuses[site.slug]?.status === 'Active'">
                    已核准上線，請由開發者發行 Secret 並啟用
                  </template>
                  <template v-else>
                    等待平台管理員核准，並於核准後發行 Client Secret
                  </template>
                </p>

                <div class="space-y-2">
                  <div class="flex flex-wrap items-center gap-2">
                    <RoleBadge role="admin" />
                    <a
                      v-if="config"
                      :href="`${config.adminWebPublicBaseUrl}/applications/${site.developerApplicationId}`"
                      target="_blank"
                      rel="noreferrer"
                      class="ui-btn-secondary"
                    >
                      <ShieldCheck class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
                      <span>前往管理後台審核</span>
                    </a>
                  </div>

                  <div class="flex flex-wrap items-center gap-2">
                    <RoleBadge role="developer" />
                    <a
                      v-if="config && applicationStatuses[site.slug]?.status === 'Rejected'"
                      :href="`${config.developerWebPublicBaseUrl}/apps/${site.developerApplicationId}`"
                      target="_blank"
                      rel="noreferrer"
                      class="ui-btn-secondary"
                    >
                      <span>開發者後台修改重送</span>
                      <ExternalLink class="size-4 opacity-70" :stroke-width="1.5" />
                    </a>
                    <button
                      type="button"
                      :disabled="actingSlug === site.slug || !config?.developer.connected"
                      class="ui-btn-secondary"
                      @click="handleCheckStatus(site.slug)"
                    >
                      <RefreshCw class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
                      <span>檢查審核狀態</span>
                    </button>
                    <button
                      type="button"
                      :disabled="actingSlug === site.slug || !config?.developer.connected"
                      class="ui-btn-primary"
                      @click="handleIssueSecret(site.slug)"
                    >
                      發行 Secret 並啟用
                    </button>
                  </div>
                </div>
              </div>
            </div>

            <div class="flex flex-wrap items-center justify-between gap-2 border-t border-[var(--rule)] pt-3.5">
              <RouterLink :to="`/sites/${site.slug}`" class="ui-btn-primary">
                {{ site.hasSecret ? '以會員身分進入' : '檢視上架進度' }}
              </RouterLink>
              <a
                :href="`/sites/${site.slug}`"
                target="_blank"
                rel="noreferrer"
                class="ui-btn-secondary"
              >
                <span>新分頁測跨站 SSO</span>
                <ExternalLink class="size-4 opacity-70" :stroke-width="1.5" />
              </a>
            </div>
          </article>
        </div>
      </section>

      <section v-if="config" class="grid grid-cols-1 gap-5 lg:grid-cols-12">
        <div class="ui-card flex flex-col justify-between gap-4 p-5 lg:col-span-7">
          <div class="flex flex-wrap items-start justify-between gap-3">
            <div>
              <div class="flex flex-wrap items-center gap-2.5">
                <h2 class="text-sm font-semibold text-[var(--ink)]">開發者後台一鍵授權</h2>
                <RoleBadge role="developer" />
              </div>
              <p class="mt-1.5 text-xs leading-relaxed text-[var(--ink-2)]">
                連結開發者帳號後，新增站台可直接向 <code class="font-mono">developer-api</code> 提交申請單，待管理後台核准後發行 Secret。
              </p>
            </div>
          </div>

          <div class="flex flex-wrap items-center justify-between gap-3 border-t border-[var(--rule)] pt-3.5">
            <template v-if="config.developer.connected">
              <div class="flex items-center gap-2 text-xs">
                <span class="size-1.5 rounded-full bg-[var(--ok)]" />
                <span class="font-medium text-[var(--ink)]">
                  已連結 · <span class="font-mono">{{ config.developer.email ?? config.developer.sub }}</span>
                </span>
              </div>
              <button type="button" class="ui-btn-secondary" @click="unlinkDeveloperAccount">
                <Unlink class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
                <span>解除連結</span>
              </button>
            </template>
            <template v-else>
              <div class="flex items-center gap-2 text-xs text-[var(--muted)]">
                <span class="size-1.5 rounded-full bg-[var(--muted)]" />
                <span>尚未連結開發者帳號</span>
              </div>
              <button type="button" class="ui-btn-secondary" @click="linkDeveloperAccount">
                <KeyRound class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
                <span>連結開發者帳號</span>
              </button>
            </template>
          </div>
        </div>

        <div class="ui-card p-5 lg:col-span-5">
          <h2 class="text-sm font-semibold text-[var(--ink)]">平台服務入口</h2>
          <div class="mt-2.5 divide-y divide-[var(--rule)] text-xs">
            <a
              :href="config.memberWebPublicBaseUrl"
              target="_blank"
              rel="noreferrer"
              class="flex items-center justify-between py-2.5 text-[var(--ink)] transition-colors duration-150 hover:text-[var(--accent)]"
            >
              <span class="inline-flex items-center gap-1.5 font-medium">
                <span>會員中心</span>
                <ExternalLink class="size-3.5 text-[var(--muted)]" :stroke-width="1.5" />
              </span>
              <RoleBadge role="member" label="會員" />
            </a>
            <a
              :href="config.developerWebPublicBaseUrl"
              target="_blank"
              rel="noreferrer"
              class="flex items-center justify-between py-2.5 text-[var(--ink)] transition-colors duration-150 hover:text-[var(--accent)]"
            >
              <span class="inline-flex items-center gap-1.5 font-medium">
                <span>開發者後台</span>
                <ExternalLink class="size-3.5 text-[var(--muted)]" :stroke-width="1.5" />
              </span>
              <RoleBadge role="developer" label="開發者" />
            </a>
            <a
              :href="config.adminWebPublicBaseUrl"
              target="_blank"
              rel="noreferrer"
              class="flex items-center justify-between py-2.5 text-[var(--ink)] transition-colors duration-150 hover:text-[var(--accent)]"
            >
              <span class="inline-flex items-center gap-1.5 font-medium">
                <span>管理後台</span>
                <ExternalLink class="size-3.5 text-[var(--muted)]" :stroke-width="1.5" />
              </span>
              <RoleBadge role="admin" label="管理員" />
            </a>
            <div class="flex items-center justify-between pt-2.5">
              <div class="flex items-center gap-3">
                <a
                  :href="config.mailpitPublicUrl"
                  target="_blank"
                  rel="noreferrer"
                  class="inline-flex items-center gap-1 text-[var(--ink-2)] transition-colors duration-150 hover:text-[var(--accent)]"
                >
                  <span>Mailpit</span>
                  <ExternalLink class="size-3.5 text-[var(--muted)]" :stroke-width="1.5" />
                </a>
                <span class="text-[var(--rule-strong)]">/</span>
                <a
                  :href="config.smspitPublicUrl"
                  target="_blank"
                  rel="noreferrer"
                  class="inline-flex items-center gap-1 text-[var(--ink-2)] transition-colors duration-150 hover:text-[var(--accent)]"
                >
                  <span>Smspit</span>
                  <ExternalLink class="size-3.5 text-[var(--muted)]" :stroke-width="1.5" />
                </a>
              </div>
              <RoleBadge role="tool" label="除錯工具" />
            </div>
          </div>
        </div>
      </section>
    </main>

    <SiteFormModal
      ref="modalRef"
      :open="modalOpen"
      :editing-site="editingSite"
      :public-base-url="config?.publicBaseUrl ?? ''"
      :developer-web-url="config?.developerWebPublicBaseUrl ?? ''"
      :developer-connected="config?.developer.connected ?? false"
      :developer-email="config?.developer.email ?? null"
      @close="modalOpen = false"
      @create-manual="handleCreateManual"
      @provision-auto="handleProvisionAuto"
      @update-site="handleUpdateSite"
      @link-developer="linkDeveloperAccount"
    />

    <InboxDrawer
      :open="inboxOpen"
      :mailpit-url="config?.mailpitPublicUrl ?? 'http://localhost:8025'"
      :smspit-url="config?.smspitPublicUrl ?? 'http://localhost:8026'"
      @close="inboxOpen = false"
    />
  </div>
</template>

<style scoped></style>

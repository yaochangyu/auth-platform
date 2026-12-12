<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { ExternalLink, Inbox, KeyRound, Pencil, Plus, Trash2, Unlink } from '@lucide/vue'
import InboxDrawer from '@/components/InboxDrawer.vue'
import SiteFormModal from '@/components/SiteFormModal.vue'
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
  isLoading,
  error,
  refreshAll,
  linkDeveloperAccount,
  unlinkDeveloperAccount,
  createSite,
  provisionSite,
  updateSite,
  deleteSite,
} = useDemoHub()

const modalOpen = ref(false)
const inboxOpen = ref(false)
const editingSite = ref<DemoSite | null>(null)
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

async function handleDelete(site: DemoSite) {
  if (!window.confirm(`確定要刪除 Demo 站台「${site.name}」嗎？`)) return
  await deleteSite(site.slug)
}
</script>

<template>
  <div class="min-h-screen bg-slate-50">
    <header class="border-b border-slate-200 bg-white">
      <div class="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-4 px-6 py-4">
        <div>
          <h1 class="text-xl font-bold text-slate-900">Auth Platform — 第三方 SSO 演示管理中心</h1>
          <p class="text-xs text-slate-500">管理模擬的外部應用站台、串接開發者申請流程與即時追蹤 OAuth 2.1 / OIDC</p>
        </div>
        <div class="flex flex-wrap items-center gap-2">
          <button
            type="button"
            class="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white px-3 py-2 text-xs font-medium text-slate-700 hover:bg-slate-50"
            @click="inboxOpen = true"
          >
            <Inbox class="size-4 text-teal-600" />
            驗證信 / OTP 捷徑
          </button>
          <button
            type="button"
            class="inline-flex items-center gap-1.5 rounded-md bg-slate-900 px-3.5 py-2 text-xs font-medium text-white hover:bg-slate-800"
            @click="openCreateModal"
          >
            <Plus class="size-4" />
            新增 Demo 站台
          </button>
        </div>
      </div>
    </header>

    <main class="mx-auto max-w-6xl space-y-6 px-6 py-6">
      <p v-if="typeof route.query.dev_error === 'string'" class="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-700">
        開發者帳號連結失敗：{{ route.query.dev_error }}
      </p>
      <p v-if="error" class="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-700">
        {{ error }}
      </p>

      <section v-if="config" class="grid grid-cols-1 gap-4 lg:grid-cols-3">
        <div class="rounded-xl border border-slate-200 bg-white p-5 shadow-xs lg:col-span-2">
          <div class="flex flex-wrap items-center justify-between gap-3">
            <div>
              <h2 class="text-sm font-semibold text-slate-900">開發者後台一鍵授權狀態</h2>
              <p class="mt-0.5 text-xs text-slate-500">
                連結開發者帳號後，新增站台可直接向 <code class="font-mono">developer-api</code> 自動建立 App 與發行 Client Secret
              </p>
            </div>
            <div v-if="config.developer.connected" class="flex items-center gap-2">
              <span class="rounded-full bg-emerald-100 px-3 py-1 text-xs font-medium text-emerald-800">
                已連結：{{ config.developer.email ?? config.developer.sub }}
              </span>
              <button
                type="button"
                class="inline-flex items-center gap-1 rounded-md border border-slate-300 px-2.5 py-1.5 text-xs text-slate-700 hover:bg-slate-50"
                @click="unlinkDeveloperAccount"
              >
                <Unlink class="size-3.5" />
                解除
              </button>
            </div>
            <button
              v-else
              type="button"
              class="inline-flex items-center gap-1.5 rounded-md bg-teal-600 px-3.5 py-2 text-xs font-medium text-white hover:bg-teal-700"
              @click="linkDeveloperAccount"
            >
              <KeyRound class="size-3.5" />
              連結開發者帳號 (SSO)
            </button>
          </div>
        </div>

        <div class="rounded-xl border border-slate-200 bg-white p-5 shadow-xs">
          <h2 class="text-sm font-semibold text-slate-900">平台服務入口</h2>
          <div class="mt-2.5 flex flex-wrap gap-2 text-xs">
            <a :href="config.memberWebPublicBaseUrl" target="_blank" rel="noreferrer" class="inline-flex items-center gap-1 rounded border border-slate-200 px-2.5 py-1 text-slate-700 hover:bg-slate-50">
              會員中心 <ExternalLink class="size-3" />
            </a>
            <a :href="config.developerWebPublicBaseUrl" target="_blank" rel="noreferrer" class="inline-flex items-center gap-1 rounded border border-slate-200 px-2.5 py-1 text-slate-700 hover:bg-slate-50">
              開發者後台 <ExternalLink class="size-3" />
            </a>
            <a :href="config.adminWebPublicBaseUrl" target="_blank" rel="noreferrer" class="inline-flex items-center gap-1 rounded border border-slate-200 px-2.5 py-1 text-slate-700 hover:bg-slate-50">
              管理後台 <ExternalLink class="size-3" />
            </a>
            <a :href="config.mailpitPublicUrl" target="_blank" rel="noreferrer" class="inline-flex items-center gap-1 rounded border border-slate-200 px-2.5 py-1 text-slate-700 hover:bg-slate-50">
              Mailpit <ExternalLink class="size-3" />
            </a>
            <a :href="config.smspitPublicUrl" target="_blank" rel="noreferrer" class="inline-flex items-center gap-1 rounded border border-slate-200 px-2.5 py-1 text-slate-700 hover:bg-slate-50">
              Smspit <ExternalLink class="size-3" />
            </a>
          </div>
        </div>
      </section>

      <section class="space-y-3">
        <div class="flex items-center justify-between">
          <h2 class="text-base font-semibold text-slate-900">模擬第三方應用程式站台 ({{ sites.length }})</h2>
          <span v-if="isLoading" class="text-xs text-slate-500">載入中...</span>
        </div>

        <div class="grid grid-cols-1 gap-4 md:grid-cols-2">
          <article
            v-for="site in sites"
            :key="site.id"
            class="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-xs"
          >
            <div class="h-1.5" :style="{ backgroundColor: site.accentColor }" />
            <div class="space-y-3 p-5">
              <div class="flex items-start justify-between gap-3">
                <div>
                  <div class="flex items-center gap-2">
                    <h3 class="text-base font-semibold text-slate-900">{{ site.name }}</h3>
                    <span class="rounded bg-slate-100 px-2 py-0.5 font-mono text-[11px] text-slate-600">/sites/{{ site.slug }}</span>
                  </div>
                  <p class="mt-1 text-xs text-slate-600">{{ site.description || '模擬外部第三方網站串接 SSO' }}</p>
                </div>
                <div class="flex items-center gap-1">
                  <button type="button" class="rounded p-1.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700" title="編輯設定" @click="openEditModal(site)">
                    <Pencil class="size-4" />
                  </button>
                  <button type="button" class="rounded p-1.5 text-slate-400 hover:bg-rose-50 hover:text-rose-600" title="刪除站台" @click="handleDelete(site)">
                    <Trash2 class="size-4" />
                  </button>
                </div>
              </div>

              <div class="space-y-1 rounded-lg bg-slate-50 p-3 font-mono text-[11px] text-slate-600">
                <p class="truncate"><strong>Client ID:</strong> {{ site.clientId }}</p>
                <p class="truncate"><strong>Redirect URI:</strong> {{ site.redirectUri }}</p>
                <p class="truncate"><strong>Scopes:</strong> {{ site.defaultScopes.join(' ') }}</p>
              </div>

              <div class="flex flex-wrap items-center justify-between gap-2 pt-1">
                <RouterLink
                  :to="`/sites/${site.slug}`"
                  class="inline-flex items-center gap-1.5 rounded-md px-3.5 py-2 text-xs font-medium text-white"
                  :style="{ backgroundColor: site.accentColor }"
                >
                  進入站台演示
                </RouterLink>
                <a
                  :href="`/sites/${site.slug}`"
                  target="_blank"
                  rel="noreferrer"
                  class="inline-flex items-center gap-1 rounded-md border border-slate-300 px-3 py-2 text-xs font-medium text-slate-700 hover:bg-slate-50"
                >
                  開新分頁測試跨站 SSO
                  <ExternalLink class="size-3.5" />
                </a>
              </div>
            </div>
          </article>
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

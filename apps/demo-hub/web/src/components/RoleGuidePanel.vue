<script setup lang="ts">
import { computed, ref } from 'vue'
import {
  Check,
  ChevronDown,
  ChevronUp,
  Copy,
  ExternalLink,
  Inbox,
  KeyRound,
  Plus,
  RefreshCw,
  ShieldCheck,
} from '@lucide/vue'
import RoleBadge from '@/components/RoleBadge.vue'
import type {
  DemoHubConfig,
  DemoSite,
  DeveloperApplicationStatus,
} from '@/types/demo'

const GUIDE_COLLAPSED_STORAGE_KEY = 'demo_hub_guide_collapsed'

const props = defineProps<{
  config: DemoHubConfig | null
  sites: DemoSite[]
  siteAuthStates: Record<string, boolean>
  applicationStatuses: Record<string, DeveloperApplicationStatus>
  actingSlug: string | null
}>()

const emit = defineEmits<{
  openInbox: []
  openCreateModal: []
  linkDeveloper: []
  checkStatus: [slug: string]
  issueSecret: [slug: string]
}>()

const collapsed = ref(localStorage.getItem(GUIDE_COLLAPSED_STORAGE_KEY) === '1')
const activeRoute = ref<'member' | 'lifecycle'>('member')
const copiedField = ref<string | null>(null)

function toggleCollapsed() {
  collapsed.value = !collapsed.value
  localStorage.setItem(GUIDE_COLLAPSED_STORAGE_KEY, collapsed.value ? '1' : '0')
}

async function copyCredential(field: string, value: string) {
  try {
    await navigator.clipboard.writeText(value)
    copiedField.value = field
    setTimeout(() => {
      if (copiedField.value === field) {
        copiedField.value = null
      }
    }, 1800)
  } catch {
    // 瀏覽器不允許剪貼簿時靜默忽略
  }
}

const shopSite = computed(
  () => props.sites.find((s) => s.slug === 'shop-a') ?? props.sites.find((s) => s.hasSecret) ?? null,
)

const forumSite = computed(
  () =>
    props.sites.find((s) => s.slug === 'forum-b') ??
    props.sites.find((s) => s.hasSecret && s.slug !== shopSite.value?.slug) ??
    null,
)

const authenticatedReadyCount = computed(
  () => props.sites.filter((s) => s.hasSecret && Boolean(props.siteAuthStates[s.slug])).length,
)

const route1Done = computed(() => {
  const step1 = shopSite.value ? Boolean(props.siteAuthStates[shopSite.value.slug]) : authenticatedReadyCount.value >= 1
  const step2 = authenticatedReadyCount.value >= 2
  return { step1, step2 }
})

const route1CompletedCount = computed(
  () => (route1Done.value.step1 ? 1 : 0) + (route1Done.value.step2 ? 1 : 0),
)

const route1CurrentStep = computed(() => {
  if (!route1Done.value.step1) return 1
  if (!route1Done.value.step2) return 2
  return 3
})

const customProvisionedSites = computed(() =>
  props.sites
    .filter((s) => !s.isSeeded && Boolean(s.developerApplicationId))
    .slice()
    .sort((a, b) => new Date(b.createdAt).getTime() - new Date(a.createdAt).getTime()),
)

const latestCustomSite = computed(() => customProvisionedSites.value[0] ?? null)

const latestCustomStatus = computed(() =>
  latestCustomSite.value ? props.applicationStatuses[latestCustomSite.value.slug] ?? null : null,
)

const route2Done = computed(() => {
  const step1 = Boolean(props.config?.developer.connected)
  const step2 = customProvisionedSites.value.length > 0
  const step3 = customProvisionedSites.value.some(
    (s) => s.hasSecret || props.applicationStatuses[s.slug]?.status === 'Active',
  )
  const step4 = customProvisionedSites.value.some(
    (s) => s.hasSecret && Boolean(props.siteAuthStates[s.slug]),
  )
  return { step1, step2, step3, step4 }
})

const route2CompletedCount = computed(
  () =>
    (route2Done.value.step1 ? 1 : 0) +
    (route2Done.value.step2 ? 1 : 0) +
    (route2Done.value.step3 ? 1 : 0) +
    (route2Done.value.step4 ? 1 : 0),
)

const route2CurrentStep = computed(() => {
  if (!route2Done.value.step1) return 1
  if (!route2Done.value.step2) return 2
  if (!route2Done.value.step3) return 3
  if (!route2Done.value.step4) return 4
  return 0
})
</script>

<template>
  <section class="ui-card overflow-hidden">
    <div
      class="flex flex-wrap items-center justify-between gap-3 px-5 py-3.5"
      :class="{ 'border-b border-[var(--rule)]': !collapsed }"
    >
      <div class="flex flex-wrap items-center gap-3">
        <h2 class="text-sm font-semibold text-[var(--ink)]">操作路線與角色視角</h2>
        <div class="inline-flex flex-wrap items-center rounded-[8px] border border-[var(--rule)] bg-[var(--bg)] p-0.5">
          <button
            type="button"
            class="inline-flex items-center gap-2 rounded-[6px] border px-2.5 py-1 text-xs transition-[color,background-color,border-color] duration-150"
            :class="
              activeRoute === 'member'
                ? 'border-[var(--rule)] bg-[var(--surface)] font-medium text-[var(--ink)]'
                : 'border-transparent text-[var(--muted)] hover:text-[var(--ink)]'
            "
            @click="activeRoute = 'member'"
          >
            <span>路線 1 · 會員跨站 SSO</span>
            <span class="font-mono text-[11px] text-[var(--muted)]">{{ route1CompletedCount }}/3</span>
          </button>
          <button
            type="button"
            class="inline-flex items-center gap-2 rounded-[6px] border px-2.5 py-1 text-xs transition-[color,background-color,border-color] duration-150"
            :class="
              activeRoute === 'lifecycle'
                ? 'border-[var(--rule)] bg-[var(--surface)] font-medium text-[var(--ink)]'
                : 'border-transparent text-[var(--muted)] hover:text-[var(--ink)]'
            "
            @click="activeRoute = 'lifecycle'"
          >
            <span>路線 2 · 開發者送審與核准</span>
            <span class="font-mono text-[11px] text-[var(--muted)]">{{ route2CompletedCount }}/4</span>
          </button>
        </div>
      </div>

      <button type="button" class="ui-btn-ghost" @click="toggleCollapsed">
        <component :is="collapsed ? ChevronDown : ChevronUp" class="size-4" :stroke-width="1.5" />
        <span>{{ collapsed ? '展開' : '收合' }}</span>
      </button>
    </div>

    <div v-if="!collapsed" class="grid grid-cols-1 lg:grid-cols-12">
      <!-- 左欄：編號步驟軌道 -->
      <div v-if="activeRoute === 'member'" class="divide-y divide-[var(--rule)] lg:col-span-8">
        <!-- Step 01 -->
        <div
          class="flex flex-col justify-between gap-3 px-5 py-3.5 sm:flex-row sm:items-center"
          :class="
            route1CurrentStep === 1 && !route1Done.step1
              ? 'border-l-2 border-l-[var(--accent)] bg-[var(--accent-tint)]'
              : ''
          "
        >
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex w-6 shrink-0 items-center justify-center font-mono text-xs text-[var(--muted)]">
              <Check v-if="route1Done.step1" class="size-4 text-[var(--ok)]" :stroke-width="1.75" />
              <template v-else>01</template>
            </span>
            <div>
              <div class="flex flex-wrap items-center gap-2">
                <span class="text-[13px] font-medium text-[var(--ink)]">以會員身分登入「A 購物網」</span>
                <RoleBadge role="member" />
              </div>
              <p class="mt-0.5 text-xs text-[var(--ink-2)]">
                進入站台並按 SSO 登入；新會員可在登入頁註冊後，於「驗證信／OTP」收信啟用。
              </p>
            </div>
          </div>
          <div class="flex shrink-0 flex-wrap items-center gap-2 pl-9 sm:pl-0">
            <RouterLink
              v-if="shopSite"
              :to="`/sites/${shopSite.slug}`"
              :class="route1CurrentStep === 1 && !route1Done.step1 ? 'ui-btn-primary' : 'ui-btn-secondary'"
            >
              前往 {{ shopSite.name }}
            </RouterLink>
            <button type="button" class="ui-btn-secondary" @click="emit('openInbox')">
              <Inbox class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
              <span>驗證信捷徑</span>
            </button>
          </div>
        </div>

        <!-- Step 02 -->
        <div
          class="flex flex-col justify-between gap-3 px-5 py-3.5 sm:flex-row sm:items-center"
          :class="
            route1CurrentStep === 2 && !route1Done.step2
              ? 'border-l-2 border-l-[var(--accent)] bg-[var(--accent-tint)]'
              : ''
          "
        >
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex w-6 shrink-0 items-center justify-center font-mono text-xs text-[var(--muted)]">
              <Check v-if="route1Done.step2" class="size-4 text-[var(--ok)]" :stroke-width="1.75" />
              <template v-else>02</template>
            </span>
            <div>
              <div class="flex flex-wrap items-center gap-2">
                <span class="text-[13px] font-medium text-[var(--ink)]">開啟「B 論壇」驗證跨站免密</span>
                <RoleBadge role="member" />
              </div>
              <p class="mt-0.5 text-xs text-[var(--ink-2)]">
                A 站登入後另開分頁登入 B 論壇，SSO 會沿用平台工作階段，只需確認授權同意。
              </p>
            </div>
          </div>
          <div class="flex shrink-0 flex-wrap items-center gap-2 pl-9 sm:pl-0">
            <a
              v-if="forumSite"
              :href="`/sites/${forumSite.slug}`"
              target="_blank"
              rel="noreferrer"
              :class="route1CurrentStep === 2 && !route1Done.step2 ? 'ui-btn-primary' : 'ui-btn-secondary'"
            >
              <span>開啟 {{ forumSite.name }}</span>
              <ExternalLink class="size-4 opacity-70" :stroke-width="1.5" />
            </a>
          </div>
        </div>

        <!-- Step 03 -->
        <div
          class="flex flex-col justify-between gap-3 px-5 py-3.5 sm:flex-row sm:items-center"
          :class="route1CurrentStep === 3 ? 'border-l-2 border-l-[var(--accent)] bg-[var(--accent-tint)]' : ''"
        >
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex w-6 shrink-0 items-center justify-center font-mono text-xs text-[var(--muted)]">
              03
            </span>
            <div>
              <div class="flex flex-wrap items-center gap-2">
                <span class="text-[13px] font-medium text-[var(--ink)]">比較單站登出、撤銷授權與 Inspector</span>
                <RoleBadge role="member" />
                <RoleBadge role="tool" label="Inspector" />
              </div>
              <p class="mt-0.5 text-xs text-[var(--ink-2)]">
                A 站登出不影響 B 站；前往會員中心可管理授權或全站登出，站台內可觀察 Token 與 UserInfo。
              </p>
            </div>
          </div>
          <div class="flex shrink-0 flex-wrap items-center gap-2 pl-9 sm:pl-0">
            <a
              v-if="config"
              :href="config.memberWebPublicBaseUrl"
              target="_blank"
              rel="noreferrer"
              :class="route1CurrentStep === 3 ? 'ui-btn-primary' : 'ui-btn-secondary'"
            >
              <span>開啟會員中心</span>
              <ExternalLink class="size-4 opacity-70" :stroke-width="1.5" />
            </a>
          </div>
        </div>
      </div>

      <!-- Route 2 Steps -->
      <div v-else class="divide-y divide-[var(--rule)] lg:col-span-8">
        <!-- Step 01 -->
        <div
          class="flex flex-col justify-between gap-3 px-5 py-3.5 sm:flex-row sm:items-center"
          :class="
            route2CurrentStep === 1 && !route2Done.step1
              ? 'border-l-2 border-l-[var(--accent)] bg-[var(--accent-tint)]'
              : ''
          "
        >
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex w-6 shrink-0 items-center justify-center font-mono text-xs text-[var(--muted)]">
              <Check v-if="route2Done.step1" class="size-4 text-[var(--ok)]" :stroke-width="1.75" />
              <template v-else>01</template>
            </span>
            <div>
              <div class="flex flex-wrap items-center gap-2">
                <span class="text-[13px] font-medium text-[var(--ink)]">連結開發者帳號</span>
                <RoleBadge role="developer" />
              </div>
              <p class="mt-0.5 text-xs text-[var(--ink-2)]">
                授權工作台代表呼叫 <code class="font-mono">developer-api</code> 提交應用申請單。
              </p>
            </div>
          </div>
          <div class="flex shrink-0 flex-wrap items-center gap-2 pl-9 sm:pl-0">
            <span v-if="config?.developer.connected" class="font-mono text-xs text-[var(--ok)]">
              已連結 · {{ config.developer.email ?? config.developer.sub }}
            </span>
            <button
              v-else
              type="button"
              :class="route2CurrentStep === 1 ? 'ui-btn-primary' : 'ui-btn-secondary'"
              @click="emit('linkDeveloper')"
            >
              <KeyRound class="size-4" :stroke-width="1.5" />
              <span>連結開發者帳號</span>
            </button>
          </div>
        </div>

        <!-- Step 02 -->
        <div
          class="flex flex-col justify-between gap-3 px-5 py-3.5 sm:flex-row sm:items-center"
          :class="
            route2CurrentStep === 2 && !route2Done.step2
              ? 'border-l-2 border-l-[var(--accent)] bg-[var(--accent-tint)]'
              : ''
          "
        >
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex w-6 shrink-0 items-center justify-center font-mono text-xs text-[var(--muted)]">
              <Check v-if="route2Done.step2" class="size-4 text-[var(--ok)]" :stroke-width="1.75" />
              <template v-else>02</template>
            </span>
            <div>
              <div class="flex flex-wrap items-center gap-2">
                <span class="text-[13px] font-medium text-[var(--ink)]">新增站台並送出審核單</span>
                <RoleBadge role="developer" />
              </div>
              <p class="mt-0.5 text-xs text-[var(--ink-2)]">
                選一鍵申請模式填寫站台名稱與用途，同步建立待審核的 OAuth Client。
              </p>
            </div>
          </div>
          <div class="flex shrink-0 flex-wrap items-center gap-2 pl-9 sm:pl-0">
            <button
              type="button"
              :class="route2CurrentStep === 2 ? 'ui-btn-primary' : 'ui-btn-secondary'"
              @click="emit('openCreateModal')"
            >
              <Plus class="size-4" :stroke-width="1.5" />
              <span>開啟新增表單</span>
            </button>
          </div>
        </div>

        <!-- Step 03 -->
        <div
          class="flex flex-col justify-between gap-3 px-5 py-3.5 sm:flex-row sm:items-center"
          :class="
            route2CurrentStep === 3 && !route2Done.step3
              ? 'border-l-2 border-l-[var(--accent)] bg-[var(--accent-tint)]'
              : ''
          "
        >
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex w-6 shrink-0 items-center justify-center font-mono text-xs text-[var(--muted)]">
              <Check v-if="route2Done.step3" class="size-4 text-[var(--ok)]" :stroke-width="1.75" />
              <template v-else>03</template>
            </span>
            <div>
              <div class="flex flex-wrap items-center gap-2">
                <span class="text-[13px] font-medium text-[var(--ink)]">切換管理員核准申請單</span>
                <RoleBadge role="admin" />
              </div>
              <p class="mt-0.5 text-xs text-[var(--ink-2)]">
                以右欄管理員帳號登入管理後台審核申請，完成後再按「檢查狀態」。
              </p>
            </div>
          </div>
          <div class="flex shrink-0 flex-wrap items-center gap-2 pl-9 sm:pl-0">
            <a
              v-if="config"
              :href="
                latestCustomSite?.developerApplicationId
                  ? `${config.adminWebPublicBaseUrl}/applications/${latestCustomSite.developerApplicationId}`
                  : config.adminWebPublicBaseUrl
              "
              target="_blank"
              rel="noreferrer"
              :class="route2CurrentStep === 3 ? 'ui-btn-primary' : 'ui-btn-secondary'"
            >
              <ShieldCheck class="size-4" :stroke-width="1.5" />
              <span>管理後台審核</span>
            </a>
            <button
              v-if="latestCustomSite && !latestCustomSite.hasSecret"
              type="button"
              :disabled="actingSlug === latestCustomSite.slug || !config?.developer.connected"
              class="ui-btn-secondary"
              @click="emit('checkStatus', latestCustomSite.slug)"
            >
              <RefreshCw class="size-4" :stroke-width="1.5" />
              <span>檢查狀態</span>
            </button>
          </div>
        </div>

        <!-- Step 04 -->
        <div
          class="flex flex-col justify-between gap-3 px-5 py-3.5 sm:flex-row sm:items-center"
          :class="
            route2CurrentStep === 4 && !route2Done.step4
              ? 'border-l-2 border-l-[var(--accent)] bg-[var(--accent-tint)]'
              : ''
          "
        >
          <div class="flex items-start gap-3">
            <span class="mt-0.5 flex w-6 shrink-0 items-center justify-center font-mono text-xs text-[var(--muted)]">
              <Check v-if="route2Done.step4" class="size-4 text-[var(--ok)]" :stroke-width="1.75" />
              <template v-else>04</template>
            </span>
            <div>
              <div class="flex flex-wrap items-center gap-2">
                <span class="text-[13px] font-medium text-[var(--ink)]">發行 Client Secret 並以會員測試</span>
                <RoleBadge role="developer" label="開發者 → 會員" />
              </div>
              <p class="mt-0.5 text-xs text-[var(--ink-2)]">
                核准後發行 Secret 啟用站台，即可進入新站以會員視角實測登入。
              </p>
            </div>
          </div>
          <div class="flex shrink-0 flex-wrap items-center gap-2 pl-9 sm:pl-0">
            <button
              v-if="latestCustomSite && !latestCustomSite.hasSecret"
              type="button"
              :disabled="
                actingSlug === latestCustomSite.slug ||
                !config?.developer.connected ||
                latestCustomStatus?.status === 'Rejected'
              "
              :class="route2CurrentStep === 4 ? 'ui-btn-primary' : 'ui-btn-secondary'"
              @click="emit('issueSecret', latestCustomSite.slug)"
            >
              發行 Secret 並啟用
            </button>
            <RouterLink
              v-if="latestCustomSite?.hasSecret"
              :to="`/sites/${latestCustomSite.slug}`"
              :class="route2CurrentStep === 4 ? 'ui-btn-primary' : 'ui-btn-secondary'"
            >
              進入「{{ latestCustomSite.name }}」
            </RouterLink>
          </div>
        </div>
      </div>

      <!-- 右欄：精簡角色視角對照 -->
      <aside class="border-t border-[var(--rule)] bg-[var(--raised)]/45 p-5 lg:col-span-4 lg:border-t-0 lg:border-l">
        <p class="text-xs font-medium text-[var(--muted)]">角色視角對照</p>
        <div class="mt-2.5 divide-y divide-[var(--rule)]">
          <div class="py-2.5 first:pt-0">
            <div class="flex items-center justify-between gap-2">
              <RoleBadge role="member" />
              <span class="font-mono text-[11px] text-[var(--muted)]">模擬站台 / 會員中心</span>
            </div>
            <p class="mt-1 text-xs text-[var(--ink-2)]">
              造訪外部網站的使用者，進行註冊、登入授權與撤銷管理。
            </p>
          </div>

          <div class="py-2.5">
            <div class="flex items-center justify-between gap-2">
              <RoleBadge role="developer" />
              <span class="font-mono text-[11px] text-[var(--muted)]">新增站台 / 開發者後台</span>
            </div>
            <p class="mt-1 text-xs text-[var(--ink-2)]">
              接入平台 SSO 的團隊，提交申請單並發行 Client Secret。
            </p>
          </div>

          <div class="py-2.5 last:pb-0">
            <div class="flex items-center justify-between gap-2">
              <RoleBadge role="admin" />
              <span class="font-mono text-[11px] text-[var(--muted)]">管理後台</span>
            </div>
            <p class="mt-1 text-xs text-[var(--ink-2)]">
              審核第三方應用申請（核准、退件或停用）。本機測試帳號：
            </p>
            <div class="mt-2 flex flex-wrap gap-1.5">
              <button
                type="button"
                class="inline-flex items-center gap-1 rounded-[6px] border border-[var(--rule-strong)] bg-[var(--surface)] px-2 py-0.5 font-mono text-[11px] text-[var(--ink)] transition-colors duration-150 hover:bg-[var(--raised)]"
                title="點擊複製管理員帳號"
                @click="copyCredential('email', 'admin@demo.local')"
              >
                <component
                  :is="copiedField === 'email' ? Check : Copy"
                  class="size-3 text-[var(--muted)]"
                  :stroke-width="1.5"
                />
                <span>admin@demo.local</span>
              </button>
              <button
                type="button"
                class="inline-flex items-center gap-1 rounded-[6px] border border-[var(--rule-strong)] bg-[var(--surface)] px-2 py-0.5 font-mono text-[11px] text-[var(--ink)] transition-colors duration-150 hover:bg-[var(--raised)]"
                title="點擊複製管理員密碼"
                @click="copyCredential('password', 'AdminDemo123!')"
              >
                <component
                  :is="copiedField === 'password' ? Check : Copy"
                  class="size-3 text-[var(--muted)]"
                  :stroke-width="1.5"
                />
                <span>AdminDemo123!</span>
              </button>
            </div>
          </div>
        </div>
      </aside>
    </div>
  </section>
</template>

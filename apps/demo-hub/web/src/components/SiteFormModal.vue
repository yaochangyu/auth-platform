<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { Copy, ExternalLink, Send, X } from '@lucide/vue'
import RoleBadge from '@/components/RoleBadge.vue'
import type {
  CreateSitePayload,
  DemoSite,
  ProvisionSitePayload,
  UpdateSitePayload,
} from '@/types/demo'

const props = defineProps<{
  open: boolean
  editingSite: DemoSite | null
  publicBaseUrl: string
  developerWebUrl: string
  developerConnected: boolean
  developerEmail: string | null
}>()

const emit = defineEmits<{
  close: []
  createManual: [payload: CreateSitePayload]
  provisionAuto: [payload: ProvisionSitePayload]
  updateSite: [slug: string, payload: UpdateSitePayload]
  linkDeveloper: []
}>()

const ALL_SCOPES = ['openid', 'profile', 'email', 'offline_access']
const COLOR_PRESETS = ['#2c5270', '#1f6d4c', '#945d12', '#8f3448', '#564982']

const mode = ref<'provision' | 'manual'>('provision')
const isSubmitting = ref(false)
const formError = ref<string | null>(null)
const copiedUri = ref(false)

const form = reactive({
  slug: '',
  name: '',
  description: '',
  purpose: 'Demo Hub 模擬第三方網站串接平台 SSO 登入演示',
  organizationName: '',
  accentColor: '#2c5270',
  clientId: '',
  clientSecret: '',
  scopes: ['openid', 'profile', 'email', 'offline_access'] as string[],
})

const isEdit = computed(() => props.editingSite !== null)

const previewRedirectUri = computed(() => {
  const cleanSlug = form.slug.trim().toLowerCase() || '<slug>'
  return `${props.publicBaseUrl.replace(/\/$/, '')}/sites/${cleanSlug}/callback`
})

watch(
  () => [props.open, props.editingSite] as const,
  ([isOpen, site]) => {
    if (!isOpen) return
    formError.value = null
    copiedUri.value = false
    if (site) {
      mode.value = 'manual'
      form.slug = site.slug
      form.name = site.name
      form.description = site.description
      form.accentColor = site.accentColor
      form.clientId = site.clientId
      form.clientSecret = ''
      form.scopes = [...site.defaultScopes]
    } else {
      mode.value = props.developerConnected ? 'provision' : 'manual'
      form.slug = ''
      form.name = ''
      form.description = ''
      form.purpose = 'Demo Hub 模擬第三方網站串接平台 SSO 登入演示'
      form.organizationName = ''
      form.accentColor = '#2c5270'
      form.clientId = ''
      form.clientSecret = ''
      form.scopes = ['openid', 'profile', 'email', 'offline_access']
    }
  },
  { immediate: true },
)

function toggleScope(scope: string) {
  if (scope === 'openid') return
  const index = form.scopes.indexOf(scope)
  if (index >= 0) {
    form.scopes.splice(index, 1)
  } else {
    form.scopes.push(scope)
  }
}

async function copyRedirectUri() {
  try {
    await navigator.clipboard.writeText(previewRedirectUri.value)
    copiedUri.value = true
    setTimeout(() => {
      copiedUri.value = false
    }, 1800)
  } catch {
    // 瀏覽器不允許剪貼簿時靜默忽略
  }
}

function submit() {
  formError.value = null
  const normalizedScopes = Array.from(new Set(['openid', ...form.scopes]))
  if (isEdit.value && props.editingSite) {
    emit('updateSite', props.editingSite.slug, {
      name: form.name,
      description: form.description,
      accentColor: form.accentColor,
      clientId: form.clientId,
      clientSecret: form.clientSecret.trim() ? form.clientSecret.trim() : null,
      defaultScopes: normalizedScopes,
    })
    return
  }

  if (mode.value === 'provision') {
    emit('provisionAuto', {
      slug: form.slug.trim().toLowerCase(),
      name: form.name,
      description: form.description,
      purpose: form.purpose,
      organizationName: form.organizationName.trim() ? form.organizationName.trim() : null,
      accentColor: form.accentColor,
      defaultScopes: normalizedScopes,
    })
  } else {
    emit('createManual', {
      slug: form.slug.trim().toLowerCase(),
      name: form.name,
      description: form.description,
      accentColor: form.accentColor,
      clientId: form.clientId,
      clientSecret: form.clientSecret,
      defaultScopes: normalizedScopes,
    })
  }
}

defineExpose({
  setSubmitting(value: boolean) {
    isSubmitting.value = value
  },
  setError(message: string | null) {
    formError.value = message
  },
})
</script>

<template>
  <div v-if="open" class="fixed inset-0 z-50 flex items-center justify-center bg-black/45 p-4">
    <div
      class="max-h-[90vh] w-full max-w-xl overflow-y-auto rounded-[16px] border border-[var(--rule-strong)] bg-[var(--surface)] text-[var(--ink)]"
      style="box-shadow: var(--shadow-float)"
    >
      <div class="flex items-center justify-between border-b border-[var(--rule)] px-6 py-4">
        <div class="flex flex-wrap items-center gap-2.5">
          <h2 class="text-base font-semibold text-[var(--ink)]">
            {{ isEdit ? `編輯站台：${editingSite?.name}` : '新增 Demo 站台' }}
          </h2>
          <RoleBadge role="developer" label="第三方開發者視角" size="sm" />
        </div>
        <button
          type="button"
          class="rounded-[6px] p-1 text-[var(--muted)] transition-colors duration-150 hover:bg-[var(--raised)] hover:text-[var(--ink)]"
          @click="emit('close')"
        >
          <X class="size-4" :stroke-width="1.5" />
        </button>
      </div>

      <form class="space-y-4 p-6" @submit.prevent="submit">
        <div
          v-if="!isEdit"
          class="grid grid-cols-2 gap-1 rounded-[10px] border border-[var(--rule)] bg-[var(--bg)] p-1 text-xs"
        >
          <button
            type="button"
            class="flex items-center justify-center gap-1.5 rounded-[7px] border px-3 py-2 font-medium transition-[color,background-color,border-color] duration-150"
            :class="
              mode === 'provision'
                ? 'border-[var(--rule)] bg-[var(--surface)] text-[var(--ink)]'
                : 'border-transparent text-[var(--muted)] hover:text-[var(--ink)]'
            "
            @click="mode = 'provision'"
          >
            <Send class="size-3.5" :stroke-width="1.5" />
            <span>一鍵向 developer-api 申請</span>
          </button>
          <button
            type="button"
            class="rounded-[7px] border px-3 py-2 font-medium transition-[color,background-color,border-color] duration-150"
            :class="
              mode === 'manual'
                ? 'border-[var(--rule)] bg-[var(--surface)] text-[var(--ink)]'
                : 'border-transparent text-[var(--muted)] hover:text-[var(--ink)]'
            "
            @click="mode = 'manual'"
          >
            手動貼入 Client ID / Secret
          </button>
        </div>

        <div
          v-if="!isEdit && mode === 'provision' && !developerConnected"
          class="rounded-[10px] border border-[var(--rule)] border-l-2 bg-[var(--warn-tint)] p-4 text-xs text-[var(--ink)]"
          style="border-left-color: var(--warn)"
        >
          <p class="font-medium">尚未連結開發者帳號</p>
          <p class="mt-1 text-[var(--ink-2)]">
            一鍵申請會用您真實的 SSO 身分（<code class="font-mono">developer_api</code> 權限）呼叫 developer-api 提交應用申請單。
          </p>
          <button type="button" class="ui-btn-primary mt-3" @click="emit('linkDeveloper')">
            前往連結開發者帳號
          </button>
        </div>

        <div
          v-else-if="!isEdit && mode === 'provision' && developerConnected"
          class="rounded-[10px] border border-[var(--rule)] border-l-2 bg-[var(--ok-tint)] px-4 py-2.5 text-xs text-[var(--ink-2)]"
          style="border-left-color: var(--ok)"
        >
          將以已連結的開發者帳號 <strong class="font-medium text-[var(--ink)]">{{ developerEmail ?? '已登入' }}</strong> 送出完整申請單（狀態為待審核），待管理後台核准後即可發行 Client Secret。
        </div>

        <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
          <div>
            <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">站台代碼 (slug)</label>
            <input
              v-model="form.slug"
              type="text"
              required
              :disabled="isEdit"
              placeholder="例如 shop-c"
              class="ui-input font-mono text-xs"
            />
          </div>
          <div>
            <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">站台名稱</label>
            <input
              v-model="form.name"
              type="text"
              required
              placeholder="例如 C 線上書店"
              class="ui-input"
            />
          </div>
        </div>

        <div>
          <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">站台說明</label>
          <input
            v-model="form.description"
            type="text"
            placeholder="簡述此站台用途或要演示的授權情境"
            class="ui-input"
          />
        </div>

        <template v-if="!isEdit && mode === 'provision'">
          <div>
            <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">申請用途／業務說明（送審必填）</label>
            <textarea
              v-model="form.purpose"
              rows="2"
              required
              maxlength="1000"
              class="ui-input"
            />
          </div>
          <div>
            <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">所屬團隊／公司名稱（選填）</label>
            <input
              v-model="form.organizationName"
              type="text"
              maxlength="100"
              placeholder="例如：Demo 測試團隊"
              class="ui-input"
            />
          </div>
        </template>

        <div>
          <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">自動產生的 Redirect URI</label>
          <div class="flex items-center gap-2">
            <code class="ui-code flex-1 truncate px-3 py-2 text-xs">
              {{ previewRedirectUri }}
            </code>
            <button type="button" class="ui-btn-secondary" @click="copyRedirectUri">
              <Copy class="size-3.5 text-[var(--muted)]" :stroke-width="1.5" />
              <span>{{ copiedUri ? '已複製' : '複製' }}</span>
            </button>
            <a
              :href="developerWebUrl"
              target="_blank"
              rel="noreferrer"
              class="ui-btn-secondary"
            >
              <ExternalLink class="size-3.5 text-[var(--muted)]" :stroke-width="1.5" />
              <span>開發者後台</span>
            </a>
          </div>
        </div>

        <template v-if="isEdit || mode === 'manual'">
          <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <div>
              <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">Client ID</label>
              <input
                v-model="form.clientId"
                type="text"
                required
                class="ui-input font-mono text-xs"
              />
            </div>
            <div>
              <label class="mb-1 block text-xs font-medium text-[var(--ink-2)]">
                Client Secret {{ isEdit ? '（留空代表不變更）' : '' }}
              </label>
              <input
                v-model="form.clientSecret"
                type="password"
                :required="!isEdit"
                placeholder="貼上開發者後台發行的 Secret"
                class="ui-input font-mono text-xs"
              />
            </div>
          </div>
        </template>

        <div>
          <label class="mb-1.5 block text-xs font-medium text-[var(--ink-2)]">預設請求權限範疇 (Scopes)</label>
          <div class="flex flex-wrap gap-2">
            <label
              v-for="scope in ALL_SCOPES"
              :key="scope"
              class="inline-flex items-center gap-1.5 rounded-[6px] border px-2.5 py-1.5 text-xs transition-colors duration-150"
              :class="
                scope === 'openid'
                  ? 'border-[var(--rule)] bg-[var(--raised)] text-[var(--muted)]'
                  : 'cursor-pointer border-[var(--rule-strong)] bg-[var(--surface)] text-[var(--ink)] hover:bg-[var(--raised)]'
              "
            >
              <input
                type="checkbox"
                :checked="form.scopes.includes(scope)"
                :disabled="scope === 'openid'"
                @change="toggleScope(scope)"
              />
              <span class="font-mono">{{ scope }}</span>
            </label>
          </div>
        </div>

        <div>
          <label class="mb-1.5 block text-xs font-medium text-[var(--ink-2)]">識別色點</label>
          <div class="flex items-center gap-2.5">
            <button
              v-for="color in COLOR_PRESETS"
              :key="color"
              type="button"
              class="size-6 rounded-[6px] border transition-[border-color,opacity] duration-150"
              :style="{ backgroundColor: color }"
              :class="
                form.accentColor === color
                  ? 'border-[var(--ink)] ring-2 ring-[var(--ink)] ring-offset-2 ring-offset-[var(--surface)]'
                  : 'border-transparent opacity-80 hover:opacity-100'
              "
              @click="form.accentColor = color"
            />
          </div>
        </div>

        <p
          v-if="formError"
          class="rounded-[8px] border border-[var(--danger)]/30 bg-[var(--danger-tint)] px-3 py-2 text-xs text-[var(--danger)]"
        >
          {{ formError }}
        </p>

        <div class="flex justify-end gap-2 border-t border-[var(--rule)] pt-4">
          <button type="button" class="ui-btn-secondary px-4 py-2" @click="emit('close')">
            取消
          </button>
          <button
            type="submit"
            :disabled="isSubmitting || (!isEdit && mode === 'provision' && !developerConnected)"
            class="ui-btn-primary px-4 py-2"
          >
            {{ isSubmitting ? '處理中' : isEdit ? '儲存變更' : mode === 'provision' ? '送出審核申請' : '建立站台' }}
          </button>
        </div>
      </form>
    </div>
  </div>
</template>

<style scoped></style>

<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { Copy, ExternalLink, Sparkles, X } from '@lucide/vue'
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
const COLOR_PRESETS = ['#0f766e', '#1d4ed8', '#b45309', '#be123c', '#6d28d9']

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
  accentColor: '#0f766e',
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
      form.accentColor = '#0f766e'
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
  <div v-if="open" class="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/50 p-4">
    <div class="max-h-[90vh] w-full max-w-xl overflow-y-auto rounded-xl bg-white shadow-xl">
      <div class="flex items-center justify-between border-b border-slate-200 px-6 py-4">
        <h2 class="text-lg font-semibold text-slate-900">
          {{ isEdit ? `編輯站台：${editingSite?.name}` : '新增 Demo 站台' }}
        </h2>
        <button type="button" class="rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-600" @click="emit('close')">
          <X class="size-5" />
        </button>
      </div>

      <form class="space-y-4 p-6" @submit.prevent="submit">
        <div v-if="!isEdit" class="grid grid-cols-2 gap-2 rounded-lg bg-slate-100 p-1 text-sm">
          <button
            type="button"
            class="flex items-center justify-center gap-1.5 rounded-md px-3 py-2 font-medium transition"
            :class="mode === 'provision' ? 'bg-white text-slate-900 shadow-xs' : 'text-slate-600 hover:text-slate-900'"
            @click="mode = 'provision'"
          >
            <Sparkles class="size-4 text-teal-600" />
            一鍵向 developer-api 申請
          </button>
          <button
            type="button"
            class="rounded-md px-3 py-2 font-medium transition"
            :class="mode === 'manual' ? 'bg-white text-slate-900 shadow-xs' : 'text-slate-600 hover:text-slate-900'"
            @click="mode = 'manual'"
          >
            手動貼入 Client ID / Secret
          </button>
        </div>

        <div
          v-if="!isEdit && mode === 'provision' && !developerConnected"
          class="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900"
        >
          <p class="font-medium">尚未連結開發者帳號</p>
          <p class="mt-1 text-amber-800">
            一鍵申請會用您真實的 SSO 身分（<code class="font-mono">developer_api</code> 權限）自動呼叫 developer-api 建立應用與 Secret。
          </p>
          <button
            type="button"
            class="mt-3 rounded-md bg-amber-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-amber-700"
            @click="emit('linkDeveloper')"
          >
            前往連結開發者帳號
          </button>
        </div>

        <div
          v-else-if="!isEdit && mode === 'provision' && developerConnected"
          class="rounded-lg border border-teal-200 bg-teal-50 px-4 py-2.5 text-xs text-teal-900"
        >
          將以已連結的開發者帳號 <strong>{{ developerEmail ?? '已登入' }}</strong> 送出完整申請單（狀態為「待審核」）；請於管理後台核准後再回來發行 Client Secret。
        </div>

        <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
          <div>
            <label class="mb-1 block text-sm font-medium text-slate-700">站台代碼 (slug)</label>
            <input
              v-model="form.slug"
              type="text"
              required
              :disabled="isEdit"
              placeholder="例如 shop-c"
              class="w-full rounded-md border border-slate-300 px-3 py-2 text-sm disabled:bg-slate-100"
            />
          </div>
          <div>
            <label class="mb-1 block text-sm font-medium text-slate-700">站台名稱</label>
            <input
              v-model="form.name"
              type="text"
              required
              placeholder="例如 C 線上書店"
              class="w-full rounded-md border border-slate-300 px-3 py-2 text-sm"
            />
          </div>
        </div>

        <div>
          <label class="mb-1 block text-sm font-medium text-slate-700">站台說明</label>
          <input
            v-model="form.description"
            type="text"
            placeholder="簡述此站台用途或要演示的授權情境"
            class="w-full rounded-md border border-slate-300 px-3 py-2 text-sm"
          />
        </div>

        <template v-if="!isEdit && mode === 'provision'">
          <div>
            <label class="mb-1 block text-sm font-medium text-slate-700">申請用途／業務說明（送審必填）</label>
            <textarea
              v-model="form.purpose"
              rows="2"
              required
              maxlength="1000"
              class="w-full rounded-md border border-slate-300 px-3 py-2 text-sm"
            />
          </div>
          <div>
            <label class="mb-1 block text-sm font-medium text-slate-700">所屬團隊／公司名稱（選填）</label>
            <input
              v-model="form.organizationName"
              type="text"
              maxlength="100"
              placeholder="例如：Demo 測試團隊"
              class="w-full rounded-md border border-slate-300 px-3 py-2 text-sm"
            />
          </div>
        </template>

        <div>
          <label class="mb-1 block text-sm font-medium text-slate-700">自動產生的 Redirect URI</label>
          <div class="flex items-center gap-2">
            <code class="flex-1 truncate rounded-md border border-slate-200 bg-slate-50 px-3 py-2 text-xs text-slate-700">
              {{ previewRedirectUri }}
            </code>
            <button
              type="button"
              class="inline-flex items-center gap-1 rounded-md border border-slate-300 px-2.5 py-2 text-xs font-medium text-slate-700 hover:bg-slate-50"
              @click="copyRedirectUri"
            >
              <Copy class="size-3.5" />
              {{ copiedUri ? '已複製' : '複製' }}
            </button>
            <a
              :href="developerWebUrl"
              target="_blank"
              rel="noreferrer"
              class="inline-flex items-center gap-1 rounded-md border border-slate-300 px-2.5 py-2 text-xs font-medium text-slate-700 hover:bg-slate-50"
            >
              <ExternalLink class="size-3.5" />
              開發者後台
            </a>
          </div>
        </div>

        <template v-if="isEdit || mode === 'manual'">
          <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <div>
              <label class="mb-1 block text-sm font-medium text-slate-700">Client ID</label>
              <input
                v-model="form.clientId"
                type="text"
                required
                class="w-full rounded-md border border-slate-300 px-3 py-2 font-mono text-xs"
              />
            </div>
            <div>
              <label class="mb-1 block text-sm font-medium text-slate-700">
                Client Secret {{ isEdit ? '（留空代表不變更）' : '' }}
              </label>
              <input
                v-model="form.clientSecret"
                type="password"
                :required="!isEdit"
                placeholder="貼上開發者後台發行的 Secret"
                class="w-full rounded-md border border-slate-300 px-3 py-2 font-mono text-xs"
              />
            </div>
          </div>
        </template>

        <div>
          <label class="mb-1.5 block text-sm font-medium text-slate-700">預設請求權限範疇 (Scopes)</label>
          <div class="flex flex-wrap gap-2">
            <label
              v-for="scope in ALL_SCOPES"
              :key="scope"
              class="inline-flex items-center gap-1.5 rounded-md border border-slate-200 px-2.5 py-1.5 text-xs"
              :class="scope === 'openid' ? 'bg-slate-100 text-slate-500' : 'cursor-pointer hover:bg-slate-50'"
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
          <label class="mb-1.5 block text-sm font-medium text-slate-700">識別色條</label>
          <div class="flex items-center gap-2">
            <button
              v-for="color in COLOR_PRESETS"
              :key="color"
              type="button"
              class="size-7 rounded-full border-2 transition"
              :style="{ backgroundColor: color }"
              :class="form.accentColor === color ? 'border-slate-900 scale-110' : 'border-transparent'"
              @click="form.accentColor = color"
            />
          </div>
        </div>

        <p v-if="formError" class="rounded-md bg-rose-50 px-3 py-2 text-sm text-rose-700">{{ formError }}</p>

        <div class="flex justify-end gap-2 border-t border-slate-200 pt-4">
          <button
            type="button"
            class="rounded-md border border-slate-300 px-4 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50"
            @click="emit('close')"
          >
            取消
          </button>
          <button
            type="submit"
            :disabled="isSubmitting || (!isEdit && mode === 'provision' && !developerConnected)"
            class="rounded-md bg-slate-900 px-4 py-2 text-sm font-medium text-white hover:bg-slate-800 disabled:opacity-50"
          >
            {{ isSubmitting ? '處理中...' : isEdit ? '儲存變更' : mode === 'provision' ? '一鍵送出審核申請' : '建立站台' }}
          </button>
        </div>
      </form>
    </div>
  </div>
</template>

<style scoped></style>

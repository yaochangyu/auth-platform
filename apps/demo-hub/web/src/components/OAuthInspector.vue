<script setup lang="ts">
import { ref } from 'vue'
import { ChevronDown, ChevronRight, RefreshCw, ShieldAlert, ShieldCheck } from '@lucide/vue'
import RoleBadge from '@/components/RoleBadge.vue'
import type { SiteSessionResponse } from '@/types/demo'

defineProps<{
  session: SiteSessionResponse
  isActing: boolean
}>()

const emit = defineEmits<{
  callUserInfo: []
  refreshToken: []
  revokeToken: []
}>()

const expanded = ref(true)

function escapeHtml(text: string): string {
  return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
}

function highlightJson(value: unknown): string {
  const raw = JSON.stringify(value ?? null, null, 2) ?? 'null'
  const escaped = escapeHtml(raw)
  return escaped.replace(
    /("(\\u[a-zA-Z0-9]{4}|\\[^u]|[^\\"])*"(\s*:)?|\b(true|false|null)\b|-?\d+(?:\.\d*)?(?:[eE][+-]?\d+)?|[{}\[\],:])/g,
    (match) => {
      if (match.startsWith('"')) {
        if (match.endsWith(':')) {
          const key = match.slice(0, -1)
          return `<span class="tok-key">${key}</span><span class="tok-punct">:</span>`
        }
        return `<span class="tok-str">${match}</span>`
      }
      if (match === 'true' || match === 'false') {
        return `<span class="tok-bool">${match}</span>`
      }
      if (match === 'null') {
        return `<span class="tok-null">${match}</span>`
      }
      if (/^[{}\[\],:]$/.test(match)) {
        return `<span class="tok-punct">${match}</span>`
      }
      return `<span class="tok-num">${match}</span>`
    },
  )
}
</script>

<template>
  <section class="ui-card overflow-hidden">
    <button
      type="button"
      class="flex w-full items-center justify-between px-6 py-4 text-left transition-colors duration-150 hover:bg-[var(--raised)]/40"
      @click="expanded = !expanded"
    >
      <div class="flex flex-wrap items-center gap-2.5">
        <component
          :is="expanded ? ChevronDown : ChevronRight"
          class="size-4 text-[var(--muted)]"
          :stroke-width="1.5"
        />
        <span class="text-sm font-semibold text-[var(--ink)]">OAuth 2.1 / OIDC 流程追蹤面板</span>
        <RoleBadge role="tool" label="工程師／除錯視角" />
      </div>
      <span class="font-mono text-xs text-[var(--muted)]">{{ session.trace.length }} 步</span>
    </button>

    <div v-if="expanded" class="space-y-5 border-t border-[var(--rule)] p-6">
      <p class="rounded-[8px] border border-[var(--rule)] bg-[var(--raised)]/60 px-3.5 py-2 text-xs text-[var(--ink-2)]">
        此區為演示除錯工具，真實外部網站不會顯示給終端會員，用來觀察 PKCE、Token 交換與 /connect/userinfo 回應。
      </p>

      <div v-if="session.authenticated" class="flex flex-wrap gap-2">
        <button
          type="button"
          :disabled="isActing"
          class="ui-btn-secondary"
          @click="emit('callUserInfo')"
        >
          <ShieldCheck class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
          <span>重新呼叫 /connect/userinfo</span>
        </button>
        <button
          type="button"
          :disabled="isActing || !session.tokens?.hasRefreshToken"
          class="ui-btn-secondary"
          @click="emit('refreshToken')"
        >
          <RefreshCw class="size-4 text-[var(--muted)]" :stroke-width="1.5" />
          <span>使用 Refresh Token 續期 (RTR)</span>
        </button>
        <button
          type="button"
          :disabled="isActing"
          class="ui-btn-secondary text-[var(--danger)]"
          style="border-color: rgba(166, 52, 52, 0.35); background-color: var(--danger-tint)"
          @click="emit('revokeToken')"
        >
          <ShieldAlert class="size-4" :stroke-width="1.5" />
          <span>撤銷權杖 (/connect/revocation)</span>
        </button>
      </div>

      <div v-if="session.lastAuthorizeUrl" class="ui-code space-y-2 p-4 text-xs">
        <p class="font-medium text-[var(--ink)]">最近一次 PKCE 與授權請求</p>
        <div class="grid gap-1.5 font-mono text-[11px] text-[var(--ink-2)]">
          <p class="break-all">
            <span class="text-[var(--muted)]">code_verifier:</span> {{ session.lastCodeVerifier }}
          </p>
          <p class="break-all">
            <span class="text-[var(--muted)]">code_challenge (S256):</span> {{ session.lastCodeChallenge }}
          </p>
          <p class="break-all">
            <span class="text-[var(--muted)]">authorize URL:</span> {{ session.lastAuthorizeUrl }}
          </p>
        </div>
      </div>

      <div v-if="session.trace.length > 0" class="space-y-3">
        <p class="text-xs font-medium text-[var(--muted)]">HTTP 互動時間軸</p>
        <div class="space-y-2.5">
          <div
            v-for="(item, idx) in session.trace"
            :key="`${idx}-${item.timestamp}`"
            class="rounded-[10px] border border-[var(--rule)] bg-[var(--bg)]/50 p-3.5 text-xs"
          >
            <div class="flex flex-wrap items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span class="rounded-[4px] border border-[var(--rule-strong)] bg-[var(--surface)] px-1.5 py-0.5 font-mono text-[11px] font-medium text-[var(--ink)]">
                  {{ item.method }}
                </span>
                <span class="font-medium text-[var(--ink)]">{{ item.step }}</span>
              </div>
              <div class="flex items-center gap-2.5">
                <span
                  v-if="item.statusCode !== null"
                  class="font-mono text-[11px] font-medium"
                  :style="{ color: item.statusCode < 400 ? 'var(--ok)' : 'var(--danger)' }"
                >
                  HTTP {{ item.statusCode }}
                </span>
                <span class="font-mono text-[11px] text-[var(--muted)]">
                  {{ new Date(item.timestamp).toLocaleTimeString() }}
                </span>
              </div>
            </div>
            <p class="mt-1.5 font-mono text-[11px] text-[var(--muted)]">{{ item.endpoint }}</p>
            <pre
              class="ui-code mt-2 overflow-x-auto p-3 text-[11px] leading-relaxed"
              v-html="highlightJson(item.detail)"
            />
          </div>
        </div>
      </div>

      <div v-if="session.tokens" class="grid grid-cols-1 gap-4 lg:grid-cols-2">
        <div class="rounded-[10px] border border-[var(--rule)] p-4">
          <p class="mb-2 text-xs font-medium text-[var(--ink-2)]">ID Token Payload（解碼檢視）</p>
          <pre
            class="ui-code max-h-72 overflow-auto p-3 text-[11px] leading-relaxed"
            v-html="highlightJson(session.tokens.idTokenDecoded?.payload ?? null)"
          />
        </div>
        <div class="rounded-[10px] border border-[var(--rule)] p-4">
          <p class="mb-2 text-xs font-medium text-[var(--ink-2)]">Access Token Payload（解碼檢視）</p>
          <pre
            class="ui-code max-h-72 overflow-auto p-3 text-[11px] leading-relaxed"
            v-html="highlightJson(session.tokens.accessTokenDecoded?.payload ?? null)"
          />
        </div>
      </div>

      <div v-if="session.userInfo" class="rounded-[10px] border border-[var(--rule)] p-4">
        <p class="mb-2 text-xs font-medium text-[var(--ink-2)]">/connect/userinfo 原始回應</p>
        <pre
          class="ui-code overflow-x-auto p-3 text-[11px] leading-relaxed"
          v-html="highlightJson(session.userInfo)"
        />
      </div>
    </div>
  </section>
</template>

<style scoped></style>

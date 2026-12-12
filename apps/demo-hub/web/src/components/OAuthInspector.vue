<script setup lang="ts">
import { ref } from 'vue'
import { ChevronDown, ChevronRight, RefreshCw, ShieldAlert, ShieldCheck } from '@lucide/vue'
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
</script>

<template>
  <section class="rounded-xl border border-slate-200 bg-white shadow-xs">
    <button
      type="button"
      class="flex w-full items-center justify-between px-6 py-4 text-left"
      @click="expanded = !expanded"
    >
      <div class="flex items-center gap-2">
        <component :is="expanded ? ChevronDown : ChevronRight" class="size-4 text-slate-500" />
        <span class="font-semibold text-slate-900">OAuth 2.1 / OIDC 流程追蹤面板 (Inspector)</span>
      </div>
      <span class="text-xs text-slate-500">步驟數：{{ session.trace.length }}</span>
    </button>

    <div v-if="expanded" class="space-y-6 border-t border-slate-200 p-6">
      <div v-if="session.authenticated" class="flex flex-wrap gap-2">
        <button
          type="button"
          :disabled="isActing"
          class="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white px-3 py-1.5 text-xs font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50"
          @click="emit('callUserInfo')"
        >
          <ShieldCheck class="size-3.5 text-teal-600" />
          重新呼叫 /connect/userinfo
        </button>
        <button
          type="button"
          :disabled="isActing || !session.tokens?.hasRefreshToken"
          class="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white px-3 py-1.5 text-xs font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50"
          @click="emit('refreshToken')"
        >
          <RefreshCw class="size-3.5 text-blue-600" />
          使用 Refresh Token 續期 (RTR)
        </button>
        <button
          type="button"
          :disabled="isActing"
          class="inline-flex items-center gap-1.5 rounded-md border border-rose-200 bg-rose-50 px-3 py-1.5 text-xs font-medium text-rose-700 hover:bg-rose-100 disabled:opacity-50"
          @click="emit('revokeToken')"
        >
          <ShieldAlert class="size-3.5" />
          呼叫 /connect/revocation 撤銷權杖
        </button>
      </div>

      <div v-if="session.lastAuthorizeUrl" class="space-y-2 rounded-lg bg-slate-50 p-4 text-xs">
        <p class="font-semibold text-slate-700">最近一次 PKCE 與授權請求</p>
        <div class="grid gap-1.5 font-mono text-[11px] text-slate-600">
          <p class="break-all"><strong>code_verifier:</strong> {{ session.lastCodeVerifier }}</p>
          <p class="break-all"><strong>code_challenge (S256):</strong> {{ session.lastCodeChallenge }}</p>
          <p class="break-all"><strong>authorize URL:</strong> {{ session.lastAuthorizeUrl }}</p>
        </div>
      </div>

      <div v-if="session.trace.length > 0" class="space-y-3">
        <p class="text-xs font-semibold uppercase tracking-wide text-slate-500">HTTP 互動時間軸</p>
        <div class="space-y-2">
          <div
            v-for="(item, idx) in session.trace"
            :key="`${idx}-${item.timestamp}`"
            class="rounded-lg border border-slate-200 p-3 text-xs"
          >
            <div class="flex flex-wrap items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span class="rounded bg-slate-900 px-1.5 py-0.5 font-mono text-[11px] text-white">{{ item.method }}</span>
                <span class="font-medium text-slate-900">{{ item.step }}</span>
              </div>
              <div class="flex items-center gap-2">
                <span
                  v-if="item.statusCode !== null"
                  class="rounded px-1.5 py-0.5 font-mono text-[11px]"
                  :class="item.statusCode < 400 ? 'bg-emerald-100 text-emerald-800' : 'bg-rose-100 text-rose-800'"
                >
                  HTTP {{ item.statusCode }}
                </span>
                <span class="text-[11px] text-slate-400">{{ new Date(item.timestamp).toLocaleTimeString() }}</span>
              </div>
            </div>
            <p class="mt-1 font-mono text-[11px] text-slate-500">{{ item.endpoint }}</p>
            <pre class="mt-2 overflow-x-auto rounded bg-slate-950 p-2.5 text-[11px] text-slate-100">{{ JSON.stringify(item.detail, null, 2) }}</pre>
          </div>
        </div>
      </div>

      <div v-if="session.tokens" class="grid grid-cols-1 gap-4 lg:grid-cols-2">
        <div class="rounded-lg border border-slate-200 p-4">
          <p class="mb-2 text-xs font-semibold text-slate-700">ID Token Payload（解碼檢視）</p>
          <pre class="max-h-72 overflow-auto rounded bg-slate-950 p-3 text-[11px] text-emerald-300">{{ JSON.stringify(session.tokens.idTokenDecoded?.payload ?? null, null, 2) }}</pre>
        </div>
        <div class="rounded-lg border border-slate-200 p-4">
          <p class="mb-2 text-xs font-semibold text-slate-700">Access Token Payload（解碼檢視）</p>
          <pre class="max-h-72 overflow-auto rounded bg-slate-950 p-3 text-[11px] text-sky-300">{{ JSON.stringify(session.tokens.accessTokenDecoded?.payload ?? null, null, 2) }}</pre>
        </div>
      </div>

      <div v-if="session.userInfo" class="rounded-lg border border-slate-200 p-4">
        <p class="mb-2 text-xs font-semibold text-slate-700">/connect/userinfo 原始回應</p>
        <pre class="overflow-x-auto rounded bg-slate-950 p-3 text-[11px] text-amber-200">{{ JSON.stringify(session.userInfo, null, 2) }}</pre>
      </div>
    </div>
  </section>
</template>

<style scoped></style>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { Button } from '@/components/ui/button'
import { useClipboard } from '@/composables/useClipboard'
import {
  buildHmacSnippet,
  buildPkceSnippet,
  SNIPPET_LANGUAGES,
  type SnippetLanguage,
} from '@/lib/quickstartSnippets'
import type { OAuthClientDto } from '@/types/oauthClient'

const props = defineProps<{
  clientId: string
  client: OAuthClientDto | null
  isClientLoading: boolean
}>()

const COPY_FAILED_MESSAGE = '無法自動複製，請手動選取內容複製。'
const authBaseUrl = (import.meta.env.VITE_AUTH_SERVER_URL ?? 'http://localhost:5102').replace(/\/$/, '')
const developerBaseUrl = typeof window !== 'undefined' ? window.location.origin : 'http://localhost:5103'

const selectedLang = ref<SnippetLanguage>('cURL')
const { copiedKey, failedKey, copy } = useClipboard()

const endpoints = computed(() => [
  { key: 'discovery', label: 'Discovery', url: `${authBaseUrl}/.well-known/openid-configuration` },
  { key: 'jwks', label: 'JWKS', url: `${authBaseUrl}/.well-known/jwks.json` },
  { key: 'authorize', label: 'Authorize', url: `${authBaseUrl}/connect/authorize` },
  { key: 'token', label: 'Token', url: `${authBaseUrl}/connect/token` },
  { key: 'userinfo', label: 'UserInfo', url: `${authBaseUrl}/connect/userinfo` },
])

// 沒有實際的 OAuth 設定就不產生 PKCE 範例，避免帶入假的類型或回調網址。
const pkceSnippet = computed(() => {
  const redirectUri = props.client?.redirectUris[0]
  if (!props.client || !redirectUri) return null
  return buildPkceSnippet(selectedLang.value, {
    authBaseUrl,
    clientId: props.clientId,
    clientType: props.client.clientType,
    redirectUri,
    scope: props.client.scopes.join(' '),
  })
})
const pkceUnavailableReason = computed(() => {
  if (props.client) return '請先到 OAuth 設定頁填寫 Redirect URI。'
  return props.isClientLoading ? '載入中...' : '無法取得 OAuth 設定，請重新整理。'
})
const hmacSnippet = computed(() => buildHmacSnippet(selectedLang.value, developerBaseUrl))

async function copyText(key: string, value: string) {
  await copy(key, value)
  setTimeout(() => {
    if (copiedKey.value === key) {
      copiedKey.value = null
    }
  }, 1500)
}
</script>

<template>
  <section class="space-y-4 rounded-lg border bg-card p-5">
    <div class="space-y-1">
      <h2 class="text-base font-semibold text-card-foreground">OAuth 端點與串接範例碼</h2>
      <p class="text-xs text-muted-foreground">
        端點網址與範例碼僅帶入 Client ID 與公開設定，不含任何明文 Secret；執行時請透過環境變數注入密鑰。
      </p>
    </div>

    <ul class="space-y-2">
      <li
        v-for="ep in endpoints"
        :key="ep.key"
        class="flex flex-wrap items-center justify-between gap-2 rounded-md border bg-muted/40 px-3 py-2 text-xs"
      >
        <div class="min-w-0">
          <span class="font-medium text-foreground">{{ ep.label }}：</span>
          <code class="break-all text-muted-foreground">{{ ep.url }}</code>
        </div>
        <Button
          type="button"
          size="sm"
          variant="outline"
          :data-testid="`copy-endpoint-${ep.key}`"
          @click="copyText(ep.key, ep.url)"
        >
          {{ copiedKey === ep.key ? '已複製' : '複製' }}
        </Button>
        <p v-if="failedKey === ep.key" class="w-full text-destructive">{{ COPY_FAILED_MESSAGE }}</p>
      </li>
    </ul>

    <div class="space-y-3">
      <div role="tablist" aria-label="範例碼語言" class="flex flex-wrap gap-2 border-b pb-2">
        <button
          v-for="lang in SNIPPET_LANGUAGES"
          :key="lang"
          type="button"
          role="tab"
          :aria-selected="selectedLang === lang"
          class="rounded-md px-3 py-1.5 text-xs font-medium transition-colors"
          :class="
            selectedLang === lang
              ? 'bg-primary text-primary-foreground'
              : 'bg-muted text-muted-foreground hover:text-foreground'
          "
          @click="selectedLang = lang"
        >
          {{ lang }}
        </button>
      </div>

      <div class="space-y-2">
        <div class="flex items-center justify-between">
          <p class="text-xs font-medium text-foreground">OAuth 2.1 Authorization Code + PKCE 換票</p>
          <Button v-if="pkceSnippet" type="button" size="sm" variant="outline" @click="copyText('pkce', pkceSnippet)">
            {{ copiedKey === 'pkce' ? '已複製' : '複製' }}
          </Button>
        </div>
        <p v-if="failedKey === 'pkce'" class="text-xs text-destructive">{{ COPY_FAILED_MESSAGE }}</p>
        <pre
          v-if="pkceSnippet"
          data-testid="quickstart-pkce-code"
          class="overflow-x-auto rounded-md border bg-muted p-3 text-xs leading-relaxed text-foreground"
        >{{ pkceSnippet }}</pre>
        <p v-else class="text-xs text-muted-foreground">{{ pkceUnavailableReason }}</p>
      </div>

      <div class="space-y-2">
        <div class="flex items-center justify-between">
          <p class="text-xs font-medium text-foreground">M2M API Key + HMAC-SHA256 簽章呼叫</p>
          <Button type="button" size="sm" variant="outline" @click="copyText('hmac', hmacSnippet)">
            {{ copiedKey === 'hmac' ? '已複製' : '複製' }}
          </Button>
        </div>
        <p v-if="failedKey === 'hmac'" class="text-xs text-destructive">{{ COPY_FAILED_MESSAGE }}</p>
        <pre
          data-testid="quickstart-hmac-code"
          class="overflow-x-auto rounded-md border bg-muted p-3 text-xs leading-relaxed text-foreground"
        >{{ hmacSnippet }}</pre>
      </div>
    </div>
  </section>
</template>

<style scoped></style>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { Button } from '@/components/ui/button'
import {
  buildQuickstartSnippets,
  SNIPPET_LANGUAGES,
  type SnippetLanguage,
} from '@/lib/quickstartSnippets'
import type { OAuthClientDto } from '@/types/oauthClient'

const props = defineProps<{
  clientId: string
  client: OAuthClientDto | null
}>()

const authBaseUrl = (import.meta.env.VITE_AUTH_SERVER_URL ?? 'http://localhost:5102').replace(/\/$/, '')
const developerBaseUrl = typeof window !== 'undefined' ? window.location.origin : 'http://localhost:5103'

const selectedLang = ref<SnippetLanguage>('cURL')
const copiedKey = ref<string | null>(null)

const endpoints = computed(() => [
  { key: 'discovery', label: 'Discovery', url: `${authBaseUrl}/.well-known/openid-configuration` },
  { key: 'jwks', label: 'JWKS', url: `${authBaseUrl}/.well-known/jwks.json` },
  { key: 'authorize', label: 'Authorize', url: `${authBaseUrl}/connect/authorize` },
  { key: 'token', label: 'Token', url: `${authBaseUrl}/connect/token` },
  { key: 'userinfo', label: 'UserInfo', url: `${authBaseUrl}/connect/userinfo` },
])

const snippets = computed(() =>
  buildQuickstartSnippets(selectedLang.value, {
    authBaseUrl,
    developerBaseUrl,
    clientId: props.clientId,
    clientType: props.client?.clientType ?? 'Public',
    redirectUri: props.client?.redirectUris[0] ?? 'https://example.com/callback',
    scope: props.client?.scopes.join(' ') || 'openid profile',
  }),
)

async function copyText(key: string, value: string) {
  await navigator.clipboard.writeText(value)
  copiedKey.value = key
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
          <Button type="button" size="sm" variant="outline" @click="copyText('pkce', snippets.pkce)">
            {{ copiedKey === 'pkce' ? '已複製' : '複製' }}
          </Button>
        </div>
        <pre
          data-testid="quickstart-pkce-code"
          class="overflow-x-auto rounded-md border bg-muted p-3 text-xs leading-relaxed text-foreground"
        >{{ snippets.pkce }}</pre>
      </div>

      <div class="space-y-2">
        <div class="flex items-center justify-between">
          <p class="text-xs font-medium text-foreground">M2M API Key + HMAC-SHA256 簽章呼叫</p>
          <Button type="button" size="sm" variant="outline" @click="copyText('hmac', snippets.hmac)">
            {{ copiedKey === 'hmac' ? '已複製' : '複製' }}
          </Button>
        </div>
        <pre
          data-testid="quickstart-hmac-code"
          class="overflow-x-auto rounded-md border bg-muted p-3 text-xs leading-relaxed text-foreground"
        >{{ snippets.hmac }}</pre>
      </div>
    </div>
  </section>
</template>

<style scoped></style>

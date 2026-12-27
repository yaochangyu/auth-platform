<script setup lang="ts">
import { reactive } from 'vue'
import FieldConsentsEditor from '@/components/FieldConsentsEditor.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import type { ApplicationRequest, CreateApplicationRequest, FieldConsentItem } from '@/types/application'
import type { OAuthClientDto, OAuthClientType } from '@/types/oauthClient'

const SCOPES = {
  openid: '確認會員身分（OpenID Connect 登入）；呼叫 UserInfo 端點必須有此範疇。',
  profile: '讀取會員的基本個人資料（暱稱）。',
  email: '讀取會員的電子郵件。',
  offline_access: '取得 Refresh Token，使用者離線時仍可存取；最長到使用者登入後 30 天，登出即失效。',
}

const props = defineProps<{
  initialApp?: ApplicationRequest
  initialOAuth?: Pick<OAuthClientDto, 'clientType' | 'redirectUris' | 'postLogoutRedirectUris' | 'scopes'>
  initialFieldConsents?: FieldConsentItem[]
  submitLabel: string
  isSaving: boolean
  errors?: Record<string, string[]>
}>()

const emit = defineEmits<{
  submit: [value: CreateApplicationRequest]
}>()

const lines = (values?: string[]) => (values ?? []).join('\n')
const parseLines = (text: string) => text.split('\n').map((line) => line.trim()).filter(Boolean)

const form = reactive({
  name: props.initialApp?.name ?? '',
  organizationName: props.initialApp?.organizationName ?? '',
  description: props.initialApp?.description ?? '',
  purpose: props.initialApp?.purpose ?? '',
  contactEmail: props.initialApp?.contactEmail ?? '',
  logoUrl: props.initialApp?.logoUrl ?? '',
  homepageUrl: props.initialApp?.homepageUrl ?? '',
  clientType: (props.initialOAuth?.clientType ?? 'Confidential') as OAuthClientType,
  redirectUris: lines(props.initialOAuth?.redirectUris),
  postLogoutRedirectUris: lines(props.initialOAuth?.postLogoutRedirectUris),
  scopes: props.initialOAuth?.scopes ? [...props.initialOAuth.scopes] : ['openid', 'profile', 'email'],
  fieldConsents: props.initialFieldConsents ? [...props.initialFieldConsents] : ([] as FieldConsentItem[]),
})

function fieldErrors(...fields: string[]): string[] {
  if (!props.errors) return []
  return Object.entries(props.errors)
    .filter(([key]) =>
      fields.some((field) => {
        const lowerKey = key.charAt(0).toLowerCase() + key.slice(1)
        return (
          lowerKey === field ||
          lowerKey.startsWith(`${field}[`) ||
          key === field ||
          key.startsWith(`${field}[`)
        )
      }),
    )
    .flatMap(([, messages]) => messages)
}

function onSubmit() {
  emit('submit', {
    name: form.name,
    description: form.description,
    contactEmail: form.contactEmail,
    logoUrl: form.logoUrl || null,
    homepageUrl: form.homepageUrl || null,
    purpose: form.purpose,
    organizationName: form.organizationName || null,
    oauthClient: {
      clientType: form.clientType,
      redirectUris: parseLines(form.redirectUris),
      postLogoutRedirectUris: parseLines(form.postLogoutRedirectUris),
      scopes: form.scopes,
    },
    fieldConsents: form.fieldConsents,
  })
}
</script>

<template>
  <form class="space-y-6" @submit.prevent="onSubmit">
    <section class="space-y-4 rounded-lg border bg-card p-5">
      <h2 class="text-base font-semibold text-card-foreground">1. 基本資料與申請說明</h2>

      <div class="space-y-2">
        <Label for="name">應用程式名稱</Label>
        <Input id="name" aria-describedby="name-hint" placeholder="例如：會員點數查詢系統" v-model="form.name" maxlength="100" required />
        <p id="name-hint" class="text-xs text-muted-foreground">必填，最多 100 字。會員授權時辨識應用程式用的名稱。</p>
        <p v-for="msg in fieldErrors('name')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="organizationName">所屬團隊／公司名稱（選填）</Label>
        <Input id="organizationName" aria-describedby="organizationName-hint" v-model="form.organizationName" maxlength="100" placeholder="例如：XX 數位股份有限公司" />
        <p id="organizationName-hint" class="text-xs text-muted-foreground">最多 100 字。</p>
        <p v-for="msg in fieldErrors('organizationName')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="description">簡介</Label>
        <Textarea id="description" aria-describedby="description-hint" placeholder="例如：讓會員查詢點數餘額與兌換紀錄的網站" v-model="form.description" maxlength="500" required />
        <p id="description-hint" class="text-xs text-muted-foreground">必填，最多 500 字。簡述應用程式提供的功能。</p>
        <p v-for="msg in fieldErrors('description')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="purpose">申請用途／業務說明</Label>
        <Textarea
          id="purpose" aria-describedby="purpose-hint"
          v-model="form.purpose"
          maxlength="1000"
          placeholder="例如：讓會員在本站查詢點數，需要暱稱與 Email。"
          required
        />
        <p id="purpose-hint" class="text-xs text-muted-foreground">必填，最多 1000 字。請說明使用情境、整合範圍與申請資料範疇的用途，供管理員審核參考。</p>
        <p v-for="msg in fieldErrors('purpose')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="contactEmail">聯絡窗口 Email（審核結果將寄送至此信箱）</Label>
        <Input id="contactEmail" aria-describedby="contactEmail-hint" placeholder="例如：dev-team@example.com" v-model="form.contactEmail" type="email" required />
        <p id="contactEmail-hint" class="text-xs text-muted-foreground">必填，有效的 Email 格式，最多 254 字。</p>
        <p v-for="msg in fieldErrors('contactEmail')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
        <div class="space-y-2">
          <Label for="logoUrl">Logo 網址（選填）</Label>
          <Input id="logoUrl" aria-describedby="logoUrl-hint" v-model="form.logoUrl" type="url" placeholder="例如：https://www.example.com/logo.png" />
          <p id="logoUrl-hint" class="text-xs text-muted-foreground">http 或 https 的完整網址，最多 2048 字。</p>
          <p v-for="msg in fieldErrors('logoUrl')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
        </div>

        <div class="space-y-2">
          <Label for="homepageUrl">官網首頁（選填）</Label>
          <Input id="homepageUrl" aria-describedby="homepageUrl-hint" v-model="form.homepageUrl" type="url" placeholder="例如：https://www.example.com" />
          <p id="homepageUrl-hint" class="text-xs text-muted-foreground">http 或 https 的完整網址，最多 2048 字。</p>
          <p v-for="msg in fieldErrors('homepageUrl')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
        </div>
      </div>
    </section>

    <section class="space-y-4 rounded-lg border bg-card p-5">
      <h2 class="text-base font-semibold text-card-foreground">2. OAuth 2.1 串接設定</h2>

      <fieldset class="space-y-2">
        <legend class="text-sm font-medium">客戶端類型</legend>
        <p id="sub-type-hint" class="text-xs text-muted-foreground">有自己的後端可安全保管密鑰，選 Confidential；程式在瀏覽器或使用者裝置上執行，選 Public。</p>
        <div class="flex items-start gap-3">
          <input id="sub-type-confidential" aria-describedby="sub-type-hint" v-model="form.clientType" type="radio" value="Confidential" class="mt-1 size-4 accent-primary" />
          <Label for="sub-type-confidential">Confidential：具備安全後端的應用，核准後可發行 Client Secret</Label>
        </div>
        <div class="flex items-start gap-3">
          <input id="sub-type-public" aria-describedby="sub-type-hint" v-model="form.clientType" type="radio" value="Public" class="mt-1 size-4 accent-primary" />
          <Label for="sub-type-public">Public：純前端 SPA 或行動 App，強制 PKCE，不使用 Client Secret</Label>
        </div>
        <p v-for="msg in fieldErrors('oauthClient.clientType')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </fieldset>

      <div class="space-y-2">
        <Label for="sub-redirectUris">Redirect URIs（每行一個，必填，嚴格比對）</Label>
        <p id="sub-redirectUris-hint" class="text-xs text-muted-foreground">
          {{ form.clientType === 'Public' ? 'Public Client 僅允許 https:// 官方深層連結。' : 'Confidential Client 可用 https://，或本機開發用 http://localhost / http://127.0.0.1。' }}
          最多 10 個、不可重複；不可含萬用字元 *、# 片段或帳號密碼。
        </p>
        <Textarea
          id="sub-redirectUris"
          aria-describedby="sub-redirectUris-hint"
          v-model="form.redirectUris"
          placeholder="https://app.example.com/callback"
          required
        />
        <p v-for="msg in fieldErrors('oauthClient.redirectUris')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="sub-postLogoutUris">Post Logout Redirect URIs（每行一個，選填）</Label>
        <Textarea id="sub-postLogoutUris" aria-describedby="sub-postLogoutUris-hint" v-model="form.postLogoutRedirectUris" placeholder="https://app.example.com/signed-out" />
        <p id="sub-postLogoutUris-hint" class="text-xs text-muted-foreground">登出後導回的網址。最多 10 個、不可重複，網址規則與 Redirect URI 相同。</p>
        <p v-for="msg in fieldErrors('oauthClient.postLogoutRedirectUris')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <fieldset class="space-y-2">
        <legend class="text-sm font-medium">申請的存取範疇 (Scopes)</legend>
        <p class="text-xs text-muted-foreground">至少選擇一個。</p>
        <div v-for="(text, scope) in SCOPES" :key="scope" class="flex items-start gap-3">
          <input :id="`sub-scope-${scope}`" v-model="form.scopes" :aria-describedby="`sub-scope-${scope}-hint`" type="checkbox" :value="scope" class="mt-1 size-4 shrink-0 accent-primary" />
          <div class="space-y-1">
            <Label :for="`sub-scope-${scope}`">{{ scope }}</Label>
            <p :id="`sub-scope-${scope}-hint`" class="text-xs text-muted-foreground">{{ text }}</p>
          </div>
        </div>
        <p v-for="msg in fieldErrors('oauthClient.scopes')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </fieldset>
    </section>

    <FieldConsentsEditor v-model="form.fieldConsents" :errors="errors" />

    <Button type="submit" class="w-full" :disabled="isSaving">
      {{ isSaving ? '送出中...' : submitLabel }}
    </Button>
  </form>
</template>

<style scoped></style>

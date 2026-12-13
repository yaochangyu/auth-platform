<script setup lang="ts">
import { reactive } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import type { ApplicationRequest, CreateApplicationRequest } from '@/types/application'
import type { OAuthClientDto, OAuthClientType } from '@/types/oauthClient'

const ALLOWED_SCOPES = ['openid', 'profile', 'email', 'offline_access']

const props = defineProps<{
  initialApp?: ApplicationRequest
  initialOAuth?: Pick<OAuthClientDto, 'clientType' | 'redirectUris' | 'postLogoutRedirectUris' | 'scopes'>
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
  })
}
</script>

<template>
  <form class="space-y-6" @submit.prevent="onSubmit">
    <section class="space-y-4 rounded-lg border bg-card p-5">
      <h2 class="text-base font-semibold text-card-foreground">1. 基本資料與申請說明</h2>

      <div class="space-y-2">
        <Label for="name">應用程式名稱</Label>
        <Input id="name" v-model="form.name" maxlength="100" required />
        <p v-for="msg in fieldErrors('name')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="organizationName">所屬團隊／公司名稱（選填）</Label>
        <Input id="organizationName" v-model="form.organizationName" maxlength="100" placeholder="例如：XX 數位股份有限公司" />
        <p v-for="msg in fieldErrors('organizationName')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="description">簡介</Label>
        <Textarea id="description" v-model="form.description" maxlength="500" required />
        <p v-for="msg in fieldErrors('description')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="purpose">申請用途／業務說明</Label>
        <Textarea
          id="purpose"
          v-model="form.purpose"
          maxlength="1000"
          placeholder="請說明此應用程式的使用情境、整合範圍與申請資料範疇的用途，將提供管理員審核參考"
          required
        />
        <p v-for="msg in fieldErrors('purpose')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="contactEmail">聯絡窗口 Email（審核結果將寄送至此信箱）</Label>
        <Input id="contactEmail" v-model="form.contactEmail" type="email" required />
        <p v-for="msg in fieldErrors('contactEmail')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
        <div class="space-y-2">
          <Label for="logoUrl">Logo 網址（選填）</Label>
          <Input id="logoUrl" v-model="form.logoUrl" type="url" placeholder="https://" />
          <p v-for="msg in fieldErrors('logoUrl')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
        </div>

        <div class="space-y-2">
          <Label for="homepageUrl">官網首頁（選填）</Label>
          <Input id="homepageUrl" v-model="form.homepageUrl" type="url" placeholder="https://" />
          <p v-for="msg in fieldErrors('homepageUrl')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
        </div>
      </div>
    </section>

    <section class="space-y-4 rounded-lg border bg-card p-5">
      <h2 class="text-base font-semibold text-card-foreground">2. OAuth 2.1 串接設定</h2>

      <fieldset class="space-y-2">
        <legend class="text-sm font-medium">客戶端類型</legend>
        <div class="flex items-start gap-3">
          <input id="sub-type-confidential" v-model="form.clientType" type="radio" value="Confidential" class="mt-1 size-4 accent-primary" />
          <Label for="sub-type-confidential">Confidential：具備安全後端的應用，核准後可發行 Client Secret</Label>
        </div>
        <div class="flex items-start gap-3">
          <input id="sub-type-public" v-model="form.clientType" type="radio" value="Public" class="mt-1 size-4 accent-primary" />
          <Label for="sub-type-public">Public：純前端 SPA 或行動 App，強制 PKCE，不使用 Client Secret</Label>
        </div>
        <p v-for="msg in fieldErrors('oauthClient.clientType')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </fieldset>

      <div class="space-y-2">
        <Label for="sub-redirectUris">Redirect URIs（每行一個，必填，嚴格比對）</Label>
        <p class="text-xs text-muted-foreground">
          {{ form.clientType === 'Public' ? 'Public Client 僅允許 https:// 官方深層連結。' : 'Confidential Client 可用 https://，或本機開發用 http://localhost / http://127.0.0.1。' }}
        </p>
        <Textarea
          id="sub-redirectUris"
          v-model="form.redirectUris"
          placeholder="https://app.example.com/callback"
          required
        />
        <p v-for="msg in fieldErrors('oauthClient.redirectUris')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <div class="space-y-2">
        <Label for="sub-postLogoutUris">Post Logout Redirect URIs（每行一個，選填）</Label>
        <Textarea id="sub-postLogoutUris" v-model="form.postLogoutRedirectUris" placeholder="https://app.example.com/signed-out" />
        <p v-for="msg in fieldErrors('oauthClient.postLogoutRedirectUris')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </div>

      <fieldset class="space-y-2">
        <legend class="text-sm font-medium">申請的存取範疇 (Scopes)</legend>
        <div v-for="scope in ALLOWED_SCOPES" :key="scope" class="flex items-center gap-3">
          <input :id="`sub-scope-${scope}`" v-model="form.scopes" type="checkbox" :value="scope" class="size-4 accent-primary" />
          <Label :for="`sub-scope-${scope}`">{{ scope }}</Label>
        </div>
        <p v-for="msg in fieldErrors('oauthClient.scopes')" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
      </fieldset>
    </section>

    <Button type="submit" class="w-full" :disabled="isSaving">
      {{ isSaving ? '送出中...' : submitLabel }}
    </Button>
  </form>
</template>

<style scoped></style>

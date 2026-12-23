<script setup lang="ts">
import { reactive } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import type { ApplicationRequest } from '@/types/application'

const props = defineProps<{
  initial?: ApplicationRequest
  submitLabel: string
  isSaving: boolean
  disabled?: boolean
  errors?: Record<string, string[]>
}>()

const emit = defineEmits<{
  submit: [value: ApplicationRequest]
}>()

const form = reactive({
  name: props.initial?.name ?? '',
  description: props.initial?.description ?? '',
  contactEmail: props.initial?.contactEmail ?? '',
  logoUrl: props.initial?.logoUrl ?? '',
  homepageUrl: props.initial?.homepageUrl ?? '',
  purpose: props.initial?.purpose ?? '',
  organizationName: props.initial?.organizationName ?? '',
})

function onSubmit() {
  if (props.disabled) return
  emit('submit', {
    name: form.name,
    description: form.description,
    contactEmail: form.contactEmail,
    logoUrl: form.logoUrl || null,
    homepageUrl: form.homepageUrl || null,
    purpose: form.purpose,
    organizationName: form.organizationName || null,
  })
}
</script>

<template>
  <form class="space-y-4" @submit.prevent="onSubmit">
    <div class="space-y-2">
      <Label for="name">應用程式名稱</Label>
      <Input id="name" aria-describedby="name-hint" placeholder="例如：會員點數查詢系統" v-model="form.name" maxlength="100" :disabled="disabled" required />
      <p id="name-hint" class="text-xs text-muted-foreground">必填，最多 100 字。會員授權時辨識應用程式用的名稱。</p>
      <p v-if="errors?.name" class="text-sm text-destructive">{{ errors.name[0] }}</p>
    </div>

    <div class="space-y-2">
      <Label for="organizationName">所屬團隊／公司名稱（選填）</Label>
      <Input id="organizationName" aria-describedby="organizationName-hint" v-model="form.organizationName" maxlength="100" :disabled="disabled" placeholder="例如：XX 數位股份有限公司" />
      <p id="organizationName-hint" class="text-xs text-muted-foreground">最多 100 字。</p>
      <p v-if="errors?.organizationName" class="text-sm text-destructive">{{ errors.organizationName[0] }}</p>
    </div>

    <div class="space-y-2">
      <Label for="description">簡介</Label>
      <Textarea id="description" aria-describedby="description-hint" placeholder="例如：讓會員查詢點數餘額與兌換紀錄的網站" v-model="form.description" maxlength="500" :disabled="disabled" required />
      <p id="description-hint" class="text-xs text-muted-foreground">必填，最多 500 字。簡述應用程式提供的功能。</p>
      <p v-if="errors?.description" class="text-sm text-destructive">{{ errors.description[0] }}</p>
    </div>

    <div class="space-y-2">
      <Label for="purpose">申請用途／業務說明</Label>
      <Textarea
        id="purpose" aria-describedby="purpose-hint"
        v-model="form.purpose"
        maxlength="1000"
        :disabled="disabled"
        placeholder="例如：讓會員在本站查詢點數，需要暱稱與 Email。"
        required
      />
      <p id="purpose-hint" class="text-xs text-muted-foreground">必填，最多 1000 字。請說明使用情境、整合範圍與需要取得會員哪些資料的用途，供管理員審核參考。</p>
      <p v-if="errors?.purpose" class="text-sm text-destructive">{{ errors.purpose[0] }}</p>
    </div>

    <div class="space-y-2">
      <Label for="contactEmail">聯絡窗口 Email</Label>
      <Input id="contactEmail" aria-describedby="contactEmail-hint" placeholder="例如：dev-team@example.com" v-model="form.contactEmail" type="email" :disabled="disabled" required />
      <p id="contactEmail-hint" class="text-xs text-muted-foreground">必填，有效的 Email 格式，最多 254 字。</p>
      <p v-if="errors?.contactEmail" class="text-sm text-destructive">{{ errors.contactEmail[0] }}</p>
    </div>

    <div class="space-y-2">
      <Label for="logoUrl">Logo 網址（選填）</Label>
      <Input id="logoUrl" aria-describedby="logoUrl-hint" v-model="form.logoUrl" type="url" :disabled="disabled" placeholder="例如：https://www.example.com/logo.png" />
      <p id="logoUrl-hint" class="text-xs text-muted-foreground">http 或 https 的完整網址，最多 2048 字。</p>
      <p v-if="errors?.logoUrl" class="text-sm text-destructive">{{ errors.logoUrl[0] }}</p>
    </div>

    <div class="space-y-2">
      <Label for="homepageUrl">官網首頁（選填）</Label>
      <Input id="homepageUrl" aria-describedby="homepageUrl-hint" v-model="form.homepageUrl" type="url" :disabled="disabled" placeholder="例如：https://www.example.com" />
      <p id="homepageUrl-hint" class="text-xs text-muted-foreground">http 或 https 的完整網址，最多 2048 字。</p>
      <p v-if="errors?.homepageUrl" class="text-sm text-destructive">{{ errors.homepageUrl[0] }}</p>
    </div>

    <Button v-if="!disabled" type="submit" class="w-full" :disabled="isSaving">{{ isSaving ? '儲存中...' : submitLabel }}</Button>
  </form>
</template>

<style scoped></style>

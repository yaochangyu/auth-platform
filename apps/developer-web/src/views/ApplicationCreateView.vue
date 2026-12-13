<script setup lang="ts">
import { useRouter } from 'vue-router'
import ApplicationSubmissionForm from '@/components/ApplicationSubmissionForm.vue'
import { useApplications } from '@/composables/useApplications'
import type { CreateApplicationRequest } from '@/types/application'

const router = useRouter()
const { isSaving, error, create } = useApplications()

async function onSubmit(request: CreateApplicationRequest) {
  const created = await create(request)
  if (created) {
    await router.push(`/apps/${created.id}`)
  }
}
</script>

<template>
  <main class="mx-auto max-w-2xl space-y-6 px-4 py-8">
    <RouterLink to="/apps" class="text-sm text-muted-foreground hover:underline">← 返回應用程式列表</RouterLink>
    <div class="space-y-1">
      <h1 class="text-2xl font-semibold text-foreground">申請新應用程式</h1>
      <p class="text-sm text-muted-foreground">請完整填寫基本資料、申請用途與 OAuth 2.1 串接設定，送出後將由平台管理員進行審核。</p>
    </div>
    <p v-if="error && !error.errors" class="text-sm text-destructive">{{ error.title }}</p>
    <ApplicationSubmissionForm
      submit-label="送出審核申請"
      :is-saving="isSaving"
      :errors="error?.errors"
      @submit="onSubmit"
    />
  </main>
</template>

<style scoped></style>

<script setup lang="ts">
import { computed, onMounted } from 'vue'
import ErrorNotice from '@/components/ErrorNotice.vue'
import FailedEmailList from '@/components/FailedEmailList.vue'
import { Button } from '@/components/ui/button'
import { useFailedEmails } from '@/composables/useFailedEmails'

const { isLoading, error, emails, fetchEmails } = useFailedEmails()
const totalPages = computed(() => Math.max(1, Math.ceil(emails.value.total / emails.value.pageSize)))

onMounted(() => fetchEmails(1))
</script>

<template>
  <main class="mx-auto max-w-4xl space-y-6 px-4 py-8">
    <h1 class="text-2xl font-semibold text-foreground">寄送失敗的信件</h1>
    <p class="text-sm text-muted-foreground">列出寄送失敗、仍在重試或已放棄的信件。只能查詢，不提供重寄。</p>

    <ErrorNotice :error="error" />
    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <p v-else-if="!error && emails.items.length === 0" class="text-sm text-muted-foreground">
      {{ emails.total ? '這一頁沒有資料。' : '沒有寄送失敗的信件。' }}
    </p>
    <FailedEmailList v-else :emails="emails.items" />

    <div v-if="emails.total > emails.pageSize || emails.page > 1" class="flex items-center justify-between text-sm text-muted-foreground">
      <span>共 {{ emails.total }} 筆，第 {{ emails.page }} / {{ totalPages }} 頁</span>
      <div class="flex gap-2">
        <Button size="sm" variant="outline" :disabled="isLoading || emails.page <= 1" @click="fetchEmails(emails.page - 1)">上一頁</Button>
        <Button size="sm" variant="outline" :disabled="isLoading || emails.page >= totalPages" @click="fetchEmails(emails.page + 1)">下一頁</Button>
      </div>
    </div>
  </main>
</template>

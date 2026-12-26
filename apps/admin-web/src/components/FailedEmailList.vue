<script setup lang="ts">
import type { FailedEmail } from '@/types/admin'

defineProps<{ emails: FailedEmail[] }>()

const statusLabels: Record<FailedEmail['status'], string> = {
  Retrying: '重試中',
  Exhausted: '已放棄',
}

const format = (value: string | null) => (value ? new Date(value).toLocaleString() : '—')
</script>

<template>
  <ul class="space-y-3">
    <li v-for="email in emails" :key="email.id" class="space-y-1 rounded-lg border bg-card p-4">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <p class="min-w-0 break-all text-sm font-medium text-card-foreground">{{ email.toEmail }}</p>
        <span
          class="shrink-0 rounded-md border px-2 py-0.5 text-xs font-medium"
          :class="email.status === 'Exhausted' ? 'border-destructive/50 text-destructive' : 'border-amber-300 bg-amber-50 text-amber-800'"
        >
          {{ statusLabels[email.status] }}
        </span>
      </div>
      <p class="break-words text-sm text-card-foreground">{{ email.subject }}</p>
      <p class="text-xs text-muted-foreground">
        嘗試 {{ email.attemptCount }} / {{ email.maxRetries }} 次・建立 {{ format(email.createdAt) }}・最後嘗試 {{ format(email.lastAttemptAt) }}
      </p>
    </li>
  </ul>
</template>

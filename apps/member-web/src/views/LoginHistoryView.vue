<script setup lang="ts">
import { onMounted } from 'vue'
import {
  deviceText,
  failureReasonText,
  locationText,
  loginMethodText,
  useLoginHistory,
} from '@/composables/useLoginHistory'

const { isLoading, error, attempts, fetchAttempts } = useLoginHistory()

onMounted(fetchAttempts)
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-2xl space-y-6 rounded-lg border bg-card p-8 shadow-sm">
      <div>
        <h1 class="text-2xl font-semibold text-card-foreground">登入紀錄</h1>
        <p class="text-sm text-muted-foreground">近 90 天的登入嘗試（含失敗），僅您本人可見。</p>
      </div>

      <p v-if="error" class="text-sm text-destructive">{{ error.title }}</p>

      <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>

      <p v-else-if="attempts.length === 0 && error?.status !== 0" class="text-sm text-muted-foreground">
        近 90 天沒有登入紀錄。
      </p>

      <ul v-else class="space-y-3">
        <li
          v-for="attempt in attempts"
          :key="`${attempt.occurredAt}-${attempt.ipAddress}`"
          class="rounded-md border p-3"
        >
          <div class="flex items-center justify-between">
            <p
              class="font-medium"
              :class="attempt.succeeded ? 'text-card-foreground' : 'text-destructive'"
            >
              {{ attempt.succeeded ? '登入成功' : `登入失敗（${failureReasonText(attempt.failureReason)}）` }}
            </p>
            <p class="text-xs text-muted-foreground">
              {{ new Date(attempt.occurredAt).toLocaleString() }}
            </p>
          </div>
          <p class="text-sm text-muted-foreground">登入方式：{{ loginMethodText(attempt.method) }}</p>
          <p class="text-sm text-muted-foreground">IP：{{ attempt.ipAddress }}</p>
          <p class="text-sm text-muted-foreground">地點：{{ locationText(attempt) }}</p>
          <p class="text-sm text-muted-foreground">裝置：{{ deviceText(attempt) }}</p>
        </li>
      </ul>
    </div>
  </main>
</template>

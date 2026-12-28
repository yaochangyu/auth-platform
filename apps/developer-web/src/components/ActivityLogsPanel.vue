<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { Button } from '@/components/ui/button'
import { useActivityLogs } from '@/composables/useActivityLogs'
import type { DeveloperActivityAction } from '@/types/application'

const props = defineProps<{
  applicationId: string
}>()

const ACTION_LABELS: Record<DeveloperActivityAction, string> = {
  'application.secret_issue': '發行 Client Secret',
  'application.secret_revoke': '作廢 Client Secret',
  'application.api_key_issue': '發行 API Key',
  'application.api_key_revoke': '撤銷 API Key',
  'application.oauth_config_update': '變更 OAuth 設定',
  'application.suspend': '平台停用應用程式',
}

const { isLoading, error, logs, fetchLogs } = useActivityLogs(props.applicationId)
const totalPages = computed(() => Math.max(1, Math.ceil(logs.value.total / logs.value.pageSize)))

onMounted(() => fetchLogs(1, 20))

function go(targetPage: number) {
  fetchLogs(targetPage, logs.value.pageSize)
}
</script>

<template>
  <section data-testid="activity-logs-section" class="space-y-4 rounded-lg border bg-card p-5">
    <div class="space-y-1">
      <h2 class="text-base font-semibold text-card-foreground">憑據與設定變更歷史</h2>
      <p class="text-xs text-muted-foreground">
        紀錄 Client Secret、API Key 與 OAuth 設定變更，以及平台停用應用程式紀錄（不含明文密鑰與管理員個資）。
      </p>
    </div>

    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <p v-else-if="error" class="text-sm text-destructive">{{ error.title }}</p>
    <p v-else-if="logs.items.length === 0" class="text-sm text-muted-foreground">尚無變更紀錄。</p>

    <ul v-else class="space-y-2">
      <li v-for="item in logs.items" :key="item.id" class="space-y-1 rounded-md border bg-muted/30 p-3 text-sm">
        <div class="flex flex-wrap items-center justify-between gap-2">
          <span class="font-medium text-foreground">{{ ACTION_LABELS[item.action] ?? item.action }}</span>
          <span class="text-xs text-muted-foreground">
            {{ new Date(item.occurredAt).toLocaleString() }}・{{ item.actor }}
          </span>
        </div>
        <p class="text-xs text-muted-foreground">{{ item.summary }}</p>
      </li>
    </ul>

    <div v-if="logs.total > logs.pageSize" class="flex items-center justify-between text-xs text-muted-foreground">
      <span>共 {{ logs.total }} 筆，第 {{ logs.page }} / {{ totalPages }} 頁</span>
      <div class="flex gap-2">
        <Button type="button" size="sm" variant="outline" :disabled="logs.page <= 1 || isLoading" @click="go(logs.page - 1)">
          上一頁
        </Button>
        <Button
          type="button"
          size="sm"
          variant="outline"
          :disabled="logs.page >= totalPages || isLoading"
          @click="go(logs.page + 1)"
        >
          下一頁
        </Button>
      </div>
    </div>
  </section>
</template>

<style scoped></style>

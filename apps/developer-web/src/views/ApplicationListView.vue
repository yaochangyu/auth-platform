<script setup lang="ts">
import { onMounted } from 'vue'
import ApplicationStatusBadge from '@/components/ApplicationStatusBadge.vue'
import { Button } from '@/components/ui/button'
import { useApplications } from '@/composables/useApplications'

const { isLoading, error, applications, fetchList } = useApplications()

onMounted(fetchList)
</script>

<template>
  <main class="mx-auto max-w-3xl space-y-6 px-4 py-8">
    <div class="flex items-center justify-between">
      <h1 class="text-2xl font-semibold text-foreground">我的應用程式</h1>
      <Button as-child><RouterLink to="/apps/new">申請新應用</RouterLink></Button>
    </div>

    <p v-if="error" class="text-sm text-destructive">{{ error.title }}</p>
    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <p v-else-if="applications.length === 0 && error?.status !== 0" class="text-sm text-muted-foreground">
      目前沒有應用程式，點選「申請新應用」開始填寫申請單。
    </p>

    <ul v-else class="space-y-3">
      <li v-for="app in applications" :key="app.id">
        <RouterLink
          :to="`/apps/${app.id}`"
          class="flex items-center justify-between rounded-lg border bg-card p-4 shadow-sm hover:bg-accent"
        >
          <div class="min-w-0">
            <div class="flex items-center gap-2">
              <p class="truncate font-medium text-card-foreground">{{ app.name }}</p>
              <span v-if="app.organizationName" class="truncate text-xs text-muted-foreground">（{{ app.organizationName }}）</span>
            </div>
            <p class="truncate text-sm text-muted-foreground">{{ app.description }}</p>
          </div>
          <div class="ml-4 flex items-center gap-3">
            <span class="text-xs text-muted-foreground">授權會員：{{ app.activeMemberCount }}</span>
            <ApplicationStatusBadge :status="app.status" />
          </div>
        </RouterLink>
      </li>
    </ul>
  </main>
</template>

<style scoped></style>

<script setup lang="ts">
import { onMounted } from 'vue'
import ConnectedAppCard from '@/components/ConnectedAppCard.vue'
import { useConnectedApps } from '@/composables/useConnectedApps'

const { isLoading, isRevoking, error, apps, fetchApps, revokeApp, revokeField } = useConnectedApps()

onMounted(fetchApps)
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-md space-y-6 rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">已連結的應用程式</h1>

      <p v-if="error" class="text-sm text-destructive">{{ error.title }}</p>

      <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>

      <p v-else-if="apps.length === 0 && error?.status !== 0" class="text-sm text-muted-foreground">
        目前尚未授權任何第三方應用程式。
      </p>

      <ul v-else class="space-y-3">
        <ConnectedAppCard
          v-for="app in apps"
          :key="app.appId"
          :app="app"
          :is-revoking="isRevoking"
          @revoke-app="revokeApp"
          @revoke-field="revokeField"
        />
      </ul>
    </div>
  </main>
</template>

<style scoped></style>

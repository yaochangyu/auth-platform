<script setup lang="ts">
import { onMounted } from 'vue'
import LogoutAllDevices from '@/components/LogoutAllDevices.vue'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from '@/components/ui/alert-dialog'
import { Button } from '@/components/ui/button'
import { useDevices } from '@/composables/useDevices'
import { deviceText, locationText } from '@/composables/useLoginHistory'

const {
  isLoading,
  isRevoking,
  error,
  logoutAllError,
  logoutAllMessage,
  devices,
  fetchDevices,
  revokeDevice,
  logoutAllDevices,
  clearLogoutAllError,
} = useDevices()

onMounted(fetchDevices)
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-2xl space-y-6 rounded-lg border bg-card p-8 shadow-sm">
      <div>
        <h1 class="text-2xl font-semibold text-card-foreground">登入中的裝置</h1>
        <p class="text-sm text-muted-foreground">看到不認識的裝置，可以單獨將它登出。</p>
      </div>

      <p v-if="error" class="text-sm text-destructive">{{ error.title }}</p>

      <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>

      <ul v-else class="space-y-3">
        <li
          v-for="device in devices"
          :key="device.sessionId"
          class="flex items-center justify-between rounded-md border p-3"
        >
          <div>
            <p class="font-medium text-card-foreground">
              {{ deviceText(device) }}
              <span v-if="device.isCurrent" class="ml-2 text-xs text-muted-foreground">（目前這台）</span>
            </p>
            <p class="text-sm text-muted-foreground">地點：{{ locationText(device) }}</p>
            <p class="text-xs text-muted-foreground">
              最後活動：{{ new Date(device.lastSeenAt).toLocaleString() }}
            </p>
          </div>

          <AlertDialog v-if="!device.isCurrent">
            <AlertDialogTrigger as-child>
              <Button variant="outline" size="sm" :disabled="isRevoking">登出此裝置</Button>
            </AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>確定要登出這台裝置？</AlertDialogTitle>
                <AlertDialogDescription>
                  {{ deviceText(device) }}（{{ locationText(device) }}）將立即登出，需重新登入；由該次登入授權的應用程式也會一併中斷。
                </AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>取消</AlertDialogCancel>
                <AlertDialogAction @click="revokeDevice(device.sessionId)">確定登出</AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        </li>
      </ul>

      <LogoutAllDevices
        :is-revoking="isRevoking"
        :error="logoutAllError"
        :message="logoutAllMessage"
        :on-logout-all="logoutAllDevices"
        @clear-error="clearLogoutAllError"
      />
    </div>
  </main>
</template>

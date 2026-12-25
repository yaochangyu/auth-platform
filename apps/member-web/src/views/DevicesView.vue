<script setup lang="ts">
import { onMounted, ref } from 'vue'
import ProblemNotice from '@/components/ProblemNotice.vue'
import SetPasswordHint from '@/components/SetPasswordHint.vue'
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
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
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
} = useDevices()

const logoutAllOpen = ref(false)
const logoutAllPassword = ref('')
const waiting = ref(false)

async function onLogoutAll() {
  if (await logoutAllDevices(logoutAllPassword.value)) {
    logoutAllOpen.value = false
    logoutAllPassword.value = ''
  }
}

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

      <section class="space-y-3 border-t pt-6">
        <h2 class="text-lg font-semibold text-card-foreground">登出所有裝置</h2>
        <p class="text-sm text-muted-foreground">
          將會登出除目前這台以外的所有裝置，並撤銷已授權的第三方應用程式。
        </p>
        <SetPasswordHint />
        <p v-if="logoutAllMessage" class="text-sm text-muted-foreground">{{ logoutAllMessage }}</p>
        <AlertDialog v-model:open="logoutAllOpen">
          <AlertDialogTrigger as-child>
            <Button variant="destructive" :disabled="isRevoking">登出所有裝置</Button>
          </AlertDialogTrigger>
          <AlertDialogContent>
            <form class="space-y-4" @submit.prevent="onLogoutAll">
              <AlertDialogHeader>
                <AlertDialogTitle>確定要登出所有其他裝置？</AlertDialogTitle>
                <AlertDialogDescription>
                  請輸入目前密碼以確認操作；目前這台裝置會維持登入。
                </AlertDialogDescription>
              </AlertDialogHeader>
              <div class="space-y-2">
                <Label for="logoutAllPassword">目前密碼</Label>
                <Input id="logoutAllPassword" v-model="logoutAllPassword" type="password" required />
              </div>
              <ProblemNotice v-model:waiting="waiting" :error="logoutAllError" />
              <AlertDialogFooter>
                <AlertDialogCancel type="button">取消</AlertDialogCancel>
                <Button type="submit" variant="destructive" :disabled="isRevoking || waiting">確定登出</Button>
              </AlertDialogFooter>
            </form>
          </AlertDialogContent>
        </AlertDialog>
      </section>
    </div>
  </main>
</template>

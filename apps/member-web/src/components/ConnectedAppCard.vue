<script setup lang="ts">
import { computed } from 'vue'
import type { ConnectedAppDto } from '@/types/auth'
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

const props = defineProps<{
  app: ConnectedAppDto
  isRevoking: boolean
}>()

const emit = defineEmits<{
  revokeApp: [appId: string]
  revokeField: [appId: string, field: string]
}>()

const hasRequiredField = computed(() => props.app.consentedFields.some((f) => f.required))
</script>

<template>
  <li class="space-y-3 rounded-md border p-3">
    <div class="flex items-center justify-between gap-2">
      <div>
        <p class="font-medium text-card-foreground">{{ app.appName }}</p>
        <p class="text-xs text-muted-foreground">
          授權時間：{{ new Date(app.authorizedAt).toLocaleString() }}
        </p>
      </div>

      <AlertDialog>
        <AlertDialogTrigger as-child>
          <Button variant="outline" size="sm" :disabled="isRevoking">解除連結</Button>
        </AlertDialogTrigger>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>確定要解除連結「{{ app.appName }}」？</AlertDialogTitle>
            <AlertDialogDescription>
              解除後，此應用程式將無法再存取您的個人資料，此操作無法復原。
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>取消</AlertDialogCancel>
            <AlertDialogAction @click="emit('revokeApp', app.appId)">確定解除</AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>

    <div v-if="app.consentedFields.length > 0" class="space-y-2 border-t pt-2">
      <ul class="space-y-1.5">
        <li
          v-for="field in app.consentedFields"
          :key="field.field"
          class="flex items-center justify-between gap-2 text-xs"
        >
          <div>
            <span class="font-medium text-card-foreground">{{ field.label }}</span>
            <span class="ml-1.5 rounded bg-muted px-1 py-0.5 text-muted-foreground">
              {{ field.required ? '必要' : '選填' }}
            </span>
          </div>
          <Button
            v-if="!field.required"
            variant="ghost"
            size="sm"
            class="h-7 px-2 text-xs"
            :disabled="isRevoking"
            @click="emit('revokeField', app.appId, field.field)"
          >
            收回 {{ field.label }}
          </Button>
        </li>
      </ul>
      <p v-if="hasRequiredField" class="text-xs text-muted-foreground">
        必要欄位僅能透過解除整個應用程式連結來收回
      </p>
    </div>
  </li>
</template>

<style scoped></style>

<script setup lang="ts">
import { ref } from 'vue'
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

defineProps<{ label: string; title: string; description: string; disabled?: boolean; confirmDisabled?: boolean }>()
const emit = defineEmits<{ confirm: [password: string]; open: [value: boolean] }>()

const password = ref('')

function confirm() {
  emit('confirm', password.value)
}

function handleOpen(open: boolean) {
  password.value = ''
  emit('open', open)
}
</script>

<template>
  <AlertDialog @update:open="handleOpen">
    <AlertDialogTrigger as-child>
      <Button variant="outline" size="sm" :disabled="disabled">{{ label }}</Button>
    </AlertDialogTrigger>
    <AlertDialogContent>
      <AlertDialogHeader>
        <AlertDialogTitle>{{ title }}</AlertDialogTitle>
        <AlertDialogDescription>{{ description }}</AlertDialogDescription>
      </AlertDialogHeader>
      <slot />
      <div class="space-y-1">
        <Label for="currentPassword">請輸入您自己的密碼</Label>
        <Input id="currentPassword" v-model="password" type="password" autocomplete="current-password" />
      </div>
      <AlertDialogFooter>
        <AlertDialogCancel>取消</AlertDialogCancel>
        <AlertDialogAction :disabled="!password || confirmDisabled" @click="confirm">確定{{ label }}</AlertDialogAction>
      </AlertDialogFooter>
    </AlertDialogContent>
  </AlertDialog>
</template>

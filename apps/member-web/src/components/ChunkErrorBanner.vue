<script setup lang="ts">
import { Button } from '@/components/ui/button'

defineEmits<{
  reload: []
}>()
</script>

<template>
  <main class="flex min-h-[60vh] items-center justify-center px-4">
    <div class="w-full max-w-md space-y-4 rounded-md border border-destructive/40 bg-destructive/5 p-6 text-center" role="alert">
      <p class="text-sm text-destructive">頁面載入失敗，請重新載入。</p>
      <Button type="button" @click="$emit('reload')">重新載入</Button>
    </div>
  </main>
</template>

<style scoped></style>

<script setup lang="ts">
import { Button } from '@/components/ui/button'
import { CONNECTION_ERROR_MESSAGE } from '@/lib/connectionError'

defineEmits<{
  retry: []
}>()
</script>

<template>
  <div class="border-b border-destructive/40 bg-destructive/5 px-4 py-3" role="alert">
    <div class="mx-auto flex max-w-4xl items-center justify-between gap-4">
      <p class="text-sm text-destructive">{{ CONNECTION_ERROR_MESSAGE }}</p>
      <Button type="button" size="sm" variant="outline" @click="$emit('retry')">重試</Button>
    </div>
  </div>
</template>

<style scoped></style>

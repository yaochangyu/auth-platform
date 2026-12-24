<script setup lang="ts">
import { computed } from 'vue'
import { Button } from '@/components/ui/button'

const props = defineProps<{ expiresAt: string }>()
const emit = defineEmits<{ change: []; skip: [] }>()
const date = computed(() => new Date(props.expiresAt).toLocaleDateString('zh-TW'))
</script>

<template>
  <div class="space-y-4" role="alert">
    <p class="text-sm text-card-foreground">你的密碼將於 {{ date }} 到期，到期後須變更才能登入。</p>
    <div class="flex gap-3">
      <Button type="button" variant="outline" class="flex-1" @click="emit('skip')">稍後再說</Button>
      <Button type="button" class="flex-1" @click="emit('change')">立即變更</Button>
    </div>
  </div>
</template>

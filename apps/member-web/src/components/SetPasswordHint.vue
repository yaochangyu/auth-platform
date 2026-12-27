<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { fetchPasswordStatus } from '@/composables/usePasswordStatus'

const showHint = ref(false)

onMounted(async () => {
  const status = await fetchPasswordStatus()
  showHint.value = status !== 'connection-error' && status?.hasPassword === false
})
</script>

<template>
  <p v-if="showHint" class="rounded-md border p-3 text-sm text-muted-foreground" role="status">
    此操作需要目前密碼，請先設定密碼。
    <RouterLink to="/social-identities" class="font-medium text-primary underline">前往設定密碼</RouterLink>
  </p>
</template>

<style scoped></style>

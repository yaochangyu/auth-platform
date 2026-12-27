<script setup lang="ts">
import AppNavbar from '@/components/AppNavbar.vue'
import ChunkErrorBanner from '@/components/ChunkErrorBanner.vue'
import ConnectionErrorBanner from '@/components/ConnectionErrorBanner.vue'
import { useChunkRecovery } from '@/composables/useChunkRecovery'
import { useConnectionBanner } from '@/composables/useConnectionBanner'

const { failedTargetPath, reloadTarget } = useChunkRecovery()
const { hasConnectionError, retry } = useConnectionBanner()
</script>

<template>
  <AppNavbar />
  <ConnectionErrorBanner v-if="hasConnectionError" @retry="retry" />
  <ChunkErrorBanner v-if="!hasConnectionError && failedTargetPath" @reload="reloadTarget" />
  <RouterView v-if="!failedTargetPath" />
</template>

<style scoped></style>

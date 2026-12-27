<script setup lang="ts">
import AppHeader from '@/components/AppHeader.vue'
import ChunkErrorBanner from '@/components/ChunkErrorBanner.vue'
import { useChunkRecovery } from '@/lib/chunkRecovery'

const { failedTargetPath, reloadTarget } = useChunkRecovery()
</script>

<template>
  <AppHeader />
  <ChunkErrorBanner v-if="failedTargetPath" @reload="reloadTarget" />
  <RouterView v-else />
</template>

<style scoped></style>

<script setup lang="ts">
import AppNavbar from '@/components/AppNavbar.vue'
import ChunkErrorBanner from '@/components/ChunkErrorBanner.vue'
import { useChunkRecovery } from '@/composables/useChunkRecovery'

const { failedTargetPath, reloadTarget } = useChunkRecovery()
</script>

<template>
  <AppNavbar />
  <ChunkErrorBanner v-if="failedTargetPath" @reload="reloadTarget" />
  <RouterView v-else />
</template>

<style scoped></style>

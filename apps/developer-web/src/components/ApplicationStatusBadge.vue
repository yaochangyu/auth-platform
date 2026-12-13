<script setup lang="ts">
import type { ApplicationStatus } from '@/types/application'

defineProps<{ status: ApplicationStatus }>()

const labels: Record<ApplicationStatus, string> = {
  Active: '啟用中',
  PendingReview: '待審核',
  Rejected: '已退件',
  Suspended: '已停用',
}

const styles: Record<ApplicationStatus, string> = {
  Active: 'border-emerald-300 bg-emerald-50 text-emerald-800',
  PendingReview: 'border-amber-300 bg-amber-50 text-amber-800',
  Rejected: 'border-rose-300 bg-rose-50 text-rose-800',
  Suspended: 'border-destructive/50 bg-destructive/10 text-destructive',
}
</script>

<template>
  <span class="shrink-0 rounded-md border px-2 py-0.5 text-xs font-medium" :class="styles[status]">
    {{ labels[status] }}
  </span>
</template>

<style scoped></style>

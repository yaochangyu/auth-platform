<script setup lang="ts">
import CompleteRegistrationForm from '@/components/CompleteRegistrationForm.vue'
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4">
    <div class="w-full max-w-sm rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">完成註冊</h1>
      <div class="mt-6">
        <CompleteRegistrationForm />
      </div>
    </div>
  </main>
</template>

<style scoped></style>

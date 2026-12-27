<script setup lang="ts">
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import { Button } from '@/components/ui/button'
import { useAuthStore } from '@/stores/auth'

const auth = useAuthStore()
const route = useRoute()
const isOAuthCallback = computed(() => route.path === '/oauth/callback')
</script>

<template>
  <header class="border-b bg-card">
    <nav class="mx-auto flex max-w-3xl items-center justify-between px-4 py-3">
      <p v-if="isOAuthCallback" class="text-base font-semibold text-card-foreground">開發者後台</p>
      <RouterLink v-else to="/apps" class="text-base font-semibold text-card-foreground">開發者後台</RouterLink>

      <div v-if="auth.isAuthenticated" class="flex items-center gap-3">
        <span class="text-sm text-muted-foreground">{{ auth.displayIdentity }}</span>
        <Button variant="outline" size="sm" :disabled="auth.isLoggingOut" @click="auth.logout()">登出</Button>
      </div>
    </nav>
    <div v-if="auth.logoutError" role="alert" class="border-t border-destructive/40 bg-destructive/5 px-4 py-2">
      <p class="mx-auto max-w-3xl text-sm text-destructive">{{ auth.logoutError }}</p>
    </div>
  </header>
</template>

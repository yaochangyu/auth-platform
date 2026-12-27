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
    <nav class="mx-auto flex max-w-4xl items-center justify-between px-4 py-3">
      <div class="flex items-center gap-6">
        <span class="text-base font-semibold text-card-foreground">管理後台</span>
        <template v-if="!isOAuthCallback">
          <RouterLink to="/applications" class="text-sm text-muted-foreground hover:text-foreground">應用程式</RouterLink>
          <RouterLink to="/members" class="text-sm text-muted-foreground hover:text-foreground">會員</RouterLink>
          <RouterLink v-if="auth.isSuperAdmin" to="/administrators" class="text-sm text-muted-foreground hover:text-foreground">管理員</RouterLink>
          <RouterLink to="/audit-logs" class="text-sm text-muted-foreground hover:text-foreground">稽核紀錄</RouterLink>
          <RouterLink to="/failed-emails" class="text-sm text-muted-foreground hover:text-foreground">寄送失敗</RouterLink>
        </template>
      </div>

      <div v-if="auth.isAuthenticated" class="flex items-center gap-3">
        <span class="text-sm text-muted-foreground">{{ auth.displayIdentity }}</span>
        <Button variant="outline" size="sm" :disabled="auth.isLoggingOut" @click="auth.logout()">登出</Button>
      </div>
    </nav>
    <div v-if="auth.logoutError" role="alert" class="border-t border-destructive/40 bg-destructive/5 px-4 py-2">
      <p class="mx-auto max-w-4xl text-sm text-destructive">{{ auth.logoutError }}</p>
    </div>
  </header>
</template>

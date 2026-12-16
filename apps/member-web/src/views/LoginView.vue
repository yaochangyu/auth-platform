<script setup lang="ts">
import LoginForm from '@/components/LoginForm.vue'
import SocialLoginButtons from '@/components/SocialLoginButtons.vue'
import SocialLoginNotice from '@/components/SocialLoginNotice.vue'
import SocialSignupForm from '@/components/SocialSignupForm.vue'
import { useSocialLogin } from '@/composables/useSocialLogin'

const { providers, callback, startLogin } = useSocialLogin()
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4">
    <div class="w-full max-w-sm rounded-lg border bg-card p-8 shadow-sm">
      <h1 class="text-2xl font-semibold text-card-foreground">會員登入</h1>
      <div class="mt-6 space-y-4">
        <SocialSignupForm v-if="callback?.status === 'email-required' && callback.ticket" :ticket="callback.ticket" />
        <template v-else>
          <SocialLoginNotice v-if="callback" :state="callback" />
          <LoginForm />
          <SocialLoginButtons :providers="providers" @select="startLogin" />
        </template>
      </div>
    </div>
  </main>
</template>

<style scoped></style>

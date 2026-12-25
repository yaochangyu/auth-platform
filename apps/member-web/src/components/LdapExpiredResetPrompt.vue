<script setup lang="ts">
import { Button } from '@/components/ui/button'
import { usePasswordReset } from '@/composables/usePasswordReset'

const props = defineProps<{ email: string }>()

const { isSubmitting, error, forgotPasswordResult, forgotPassword } = usePasswordReset()

function sendResetEmail() {
  forgotPassword({ email: props.email })
}
</script>

<template>
  <div class="space-y-4">
    <p v-if="forgotPasswordResult" class="text-sm text-card-foreground">{{ forgotPasswordResult.message }}</p>
    <p v-if="error" class="text-sm text-destructive" role="alert">{{ error.title }}</p>
    <Button v-if="!forgotPasswordResult" type="button" class="w-full" :disabled="isSubmitting" @click="sendResetEmail">
      {{ isSubmitting ? '寄送中...' : '寄送重設信' }}
    </Button>
  </div>
</template>

<style scoped></style>

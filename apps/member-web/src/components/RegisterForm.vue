<script setup lang="ts">
import { computed, reactive, watch } from 'vue'
import { useRoute } from 'vue-router'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAuth } from '@/composables/useAuth'

const form = reactive({
  email: '',
})

const route = useRoute()
const returnUrl = computed(() => (typeof route.query.returnUrl === 'string' && route.query.returnUrl.length > 0 ? route.query.returnUrl : null))

const { isSubmitting, error, result, register } = useAuth()

watch(result, (value) => {
  if (value && returnUrl.value) {
    sessionStorage.setItem('member.pendingReturnUrl', returnUrl.value)
  }
})

function onSubmit() {
  register({ email: form.email })
}
</script>

<template>
  <form v-if="!result" class="space-y-4" @submit.prevent="onSubmit">
    <div class="space-y-2">
      <Label for="email">Email</Label>
      <Input id="email" v-model="form.email" type="email" required />
      <p v-if="error?.errors?.email" class="text-sm text-destructive">
        {{ error.errors.email[0] }}
      </p>
    </div>

    <p v-if="error && !error.errors" class="text-sm text-destructive">{{ error.title }}</p>

    <Button type="submit" class="w-full" :disabled="isSubmitting">
      {{ isSubmitting ? '送出中...' : '註冊' }}
    </Button>
  </form>

  <div v-else class="space-y-2">
    <p class="text-card-foreground">{{ result.message }}</p>
    <div class="pt-2 text-sm">
      <RouterLink
        :to="returnUrl ? { path: '/login', query: { returnUrl } } : '/login'"
        class="text-primary hover:underline"
      >
        已驗證完成？前往登入
      </RouterLink>
    </div>
  </div>
</template>

<style scoped></style>

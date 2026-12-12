<script setup lang="ts">
import { computed, reactive, watch } from 'vue'
import { useRoute } from 'vue-router'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAuth } from '@/composables/useAuth'

const form = reactive({
  email: '',
  password: '',
  confirmPassword: '',
  displayName: '',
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
  register({ ...form })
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

    <div class="space-y-2">
      <Label for="displayName">暱稱</Label>
      <Input id="displayName" v-model="form.displayName" type="text" required />
      <p v-if="error?.errors?.displayName" class="text-sm text-destructive">
        {{ error.errors.displayName[0] }}
      </p>
    </div>

    <div class="space-y-2">
      <Label for="password">密碼</Label>
      <Input id="password" v-model="form.password" type="password" required />
      <p v-if="error?.errors?.password" class="text-sm text-destructive">
        {{ error.errors.password[0] }}
      </p>
    </div>

    <div class="space-y-2">
      <Label for="confirmPassword">確認密碼</Label>
      <Input id="confirmPassword" v-model="form.confirmPassword" type="password" required />
      <p v-if="error?.errors?.confirmPassword" class="text-sm text-destructive">
        {{ error.errors.confirmPassword[0] }}
      </p>
    </div>

    <p v-if="error && !error.errors" class="text-sm text-destructive">{{ error.title }}</p>

    <Button type="submit" class="w-full" :disabled="isSubmitting">
      {{ isSubmitting ? '送出中...' : '註冊' }}
    </Button>
  </form>

  <div v-else class="space-y-2">
    <p class="text-card-foreground">{{ result.message }}</p>
    <p class="text-sm text-muted-foreground">會員狀態：{{ result.status }}</p>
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

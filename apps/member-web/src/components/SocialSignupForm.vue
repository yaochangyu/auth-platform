<script setup lang="ts">
import { computed, reactive, shallowRef } from 'vue'
import { useRoute } from 'vue-router'
import ProblemNotice from '@/components/ProblemNotice.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useSocialSignup } from '@/composables/useSocialSignup'

const INVALID_SIGNUP_TICKET_TYPE = 'https://auth.1111.com.tw/errors/invalid-signup-ticket'

const { ticket } = defineProps<{ ticket: string }>()
const route = useRoute()
const { isSubmitting, error, codeSent, lastSentEmail, sendCode, resetEmail, restoreCodeEntry, verify } = useSocialSignup(ticket)
const form = reactive({ email: '', code: '' })
const waiting = shallowRef(false)
const reloginTo = computed(() =>
  route.query.returnUrl
    ? { path: '/login', query: { returnUrl: String(route.query.returnUrl) } }
    : '/login',
)

function onSubmit() {
  return codeSent.value ? verify(form.email, form.code) : sendCode(form.email)
}

function onChangeEmail() {
  form.code = ''
  resetEmail()
}

function onRestoreCodeEntry() {
  const email = restoreCodeEntry()
  if (email !== null) {
    form.email = email
  }
}

async function onResend() {
  if (await sendCode(form.email)) {
    form.code = ''
  }
}
</script>

<template>
  <form class="space-y-4" @submit.prevent="onSubmit">
    <p class="text-sm text-muted-foreground">社群帳號沒有提供可用的 Email，請補填並驗證後完成註冊。</p>
    <div class="space-y-2">
      <Label for="social-email">Email</Label>
      <Input id="social-email" v-model="form.email" type="email" required :disabled="codeSent" />
    </div>
    <div v-if="codeSent" class="space-y-2">
      <p class="text-sm text-muted-foreground">請到信箱收信，依信中說明完成下一步。</p>
      <Label for="social-code">信箱收到的 6 碼驗證碼</Label>
      <Input id="social-code" v-model="form.code" inputmode="numeric" maxlength="6" required />
      <div class="flex justify-between text-sm text-muted-foreground">
        <button type="button" class="hover:underline disabled:opacity-50" :disabled="isSubmitting || waiting" @click="onResend">
          重新寄送驗證碼
        </button>
        <button type="button" class="hover:underline disabled:opacity-50" :disabled="isSubmitting" @click="onChangeEmail">
          改填 Email
        </button>
      </div>
    </div>
    <ProblemNotice v-model:waiting="waiting" :error="error">
      <RouterLink v-if="error?.type === INVALID_SIGNUP_TICKET_TYPE" :to="reloginTo" class="ml-1 underline">
        重新登入
      </RouterLink>
    </ProblemNotice>
    <Button type="submit" class="w-full" :disabled="isSubmitting || (!codeSent && waiting)">
      {{ codeSent ? '驗證並完成註冊' : '寄送驗證碼' }}
    </Button>
    <div v-if="!codeSent && lastSentEmail" class="text-center text-sm text-muted-foreground">
      <button type="button" class="hover:underline disabled:opacity-50" :disabled="isSubmitting" @click="onRestoreCodeEntry">
        返回輸入驗證碼
      </button>
    </div>
  </form>
</template>

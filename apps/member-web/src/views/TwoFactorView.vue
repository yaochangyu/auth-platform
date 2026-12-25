<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import ProblemNotice from '@/components/ProblemNotice.vue'
import SetPasswordHint from '@/components/SetPasswordHint.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useTwoFactor } from '@/composables/useTwoFactor'
import { safeReturnUrl } from '@/lib/safeReturnUrl'

const {
  isLoading,
  error,
  status,
  setup,
  recoveryCodes,
  fetchStatus,
  startSetup,
  enable,
  sendEmailCode,
  enableEmailOtp,
  disableEmailOtp,
  regenerate,
  disable,
} = useTwoFactor()

const form = reactive({ password: '', code: '', emailCode: '', recoveryCode: '' })
// Email 驗證碼已寄出（綁定用或驗證用），等待輸入。
const emailCodeSent = ref(false)
const waiting = ref(false)
// 管理操作用哪一種第二因子驗證。
const method = ref<'code' | 'emailCode' | 'recoveryCode'>('code')

watch(status, (s) => {
  if (!s?.enabled) return
  if (method.value === 'code' && !s.totpEnabled && s.emailOtpEnabled) {
    method.value = 'emailCode'
  } else if (method.value === 'emailCode' && !s.emailOtpEnabled && s.totpEnabled) {
    method.value = 'code'
  }
})

async function onSendEmailCode(purpose: 'enable' | 'verify') {
  const ok = await sendEmailCode(form.password, purpose)
  if (ok && purpose === 'enable') {
    emailCodeSent.value = true
  }
}

async function onEnableEmailOtp() {
  if (await enableEmailOtp(form.emailCode)) {
    emailCodeSent.value = false
    form.emailCode = ''
  }
}

async function runSecondFactorAction(action: () => Promise<boolean>) {
  if (await action()) {
    form.code = ''
    form.emailCode = ''
    form.recoveryCode = ''
  }
}

function secondFactor() {
  if (method.value === 'emailCode') return { emailCode: form.emailCode }
  if (method.value === 'recoveryCode') return { recoveryCode: form.recoveryCode.trim() }
  return { code: form.code }
}

const route = useRoute()
const returnUrl = computed(() =>
  typeof route.query.returnUrl === 'string' && route.query.returnUrl.length > 0
    ? safeReturnUrl(route.query.returnUrl)
    : null,
)

function continueToReturnUrl() {
  if (returnUrl.value) {
    window.location.assign(returnUrl.value)
  }
}

onMounted(fetchStatus)
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-md space-y-6 rounded-lg border bg-card p-8 shadow-sm">
      <div>
        <h1 class="text-2xl font-semibold text-card-foreground">二階段驗證</h1>
        <p class="text-sm text-muted-foreground">
          可使用 Authenticator App 或 Email 驗證碼當第二因子，兩者可並存；密碼外洩時帳號仍有第二道防線。
        </p>
      </div>

      <ProblemNotice v-model:waiting="waiting" :error="error" />
      <SetPasswordHint />

      <p v-if="error?.type?.endsWith('/password-not-set')" class="text-sm">
        <RouterLink to="/forgot-password" class="underline">前往忘記密碼設定密碼</RouterLink>
      </p>

      <p v-if="status?.emailOtpOnly" class="rounded-md border border-destructive p-3 text-sm text-destructive">
        目前只綁定 Email 驗證碼：若您的信箱被盜，攻擊者可以同時通過密碼重設與第二因子。建議同時綁定 Authenticator。
      </p>

      <section v-if="recoveryCodes.length" class="space-y-2 rounded-md border p-4">
        <h2 class="font-medium text-card-foreground">請立即抄下復原碼</h2>
        <p class="text-sm text-muted-foreground">
          手機或信箱無法使用時可用復原碼登入或重新設定；每組只能用一次，離開這個畫面就不會再顯示。
        </p>
        <ul class="grid grid-cols-2 gap-1 font-mono text-sm">
          <li v-for="code in recoveryCodes" :key="code">{{ code }}</li>
        </ul>
        <Button v-if="returnUrl" type="button" class="w-full" @click="continueToReturnUrl">繼續</Button>
      </section>

      <div v-if="status" class="space-y-2">
        <Label for="password">目前密碼</Label>
        <Input id="password" v-model="form.password" type="password" />
      </div>

      <section v-if="status && !status.totpEnabled" class="space-y-3">
        <h2 class="font-medium text-card-foreground">Authenticator</h2>
        <Button v-if="!setup" type="button" :disabled="isLoading || waiting" @click="startSetup(form.password)">開始綁定</Button>
        <form v-else class="space-y-3" @submit.prevent="enable(form.code)">
          <p class="text-sm text-card-foreground">
            請在 Authenticator App 新增帳號，密鑰：
            <span class="break-all font-mono">{{ setup.secret }}</span>
          </p>
          <p class="break-all text-xs text-muted-foreground">{{ setup.otpauthUri }}</p>
          <Label for="enableCode">Authenticator 目前顯示的 6 碼</Label>
          <Input id="enableCode" v-model="form.code" inputmode="numeric" maxlength="6" required />
          <Button type="submit" :disabled="isLoading || waiting">啟用</Button>
        </form>
      </section>

      <section v-if="status && !status.emailOtpEnabled" class="space-y-3">
        <h2 class="font-medium text-card-foreground">Email 驗證碼</h2>
        <p v-if="!status.totpEnabled" class="text-sm text-muted-foreground">
          提醒：只綁定 Email 驗證碼時，若您的信箱被盜，攻擊者可以同時通過密碼重設與第二因子；建議同時綁定 Authenticator。
        </p>
        <Button v-if="!emailCodeSent" type="button" :disabled="isLoading || waiting" @click="onSendEmailCode('enable')">
          寄出驗證碼到我的信箱
        </Button>
        <form v-else class="space-y-3" @submit.prevent="onEnableEmailOtp">
          <Label for="enableEmailCode">信箱收到的 6 碼（10 分鐘內有效）</Label>
          <Input id="enableEmailCode" v-model="form.emailCode" inputmode="numeric" maxlength="6" required />
          <Button type="submit" :disabled="isLoading || waiting">綁定</Button>
        </form>
      </section>

      <section v-if="status?.enabled" class="space-y-4">
        <p class="text-sm text-card-foreground">
          已啟用（Authenticator：{{ status.totpEnabled ? '是' : '否' }}、Email 驗證碼：{{ status.emailOtpEnabled ? '是' : '否' }}），
          尚有 {{ status.recoveryCodesRemaining }} 組可用的復原碼。
        </p>

        <p class="text-sm text-muted-foreground">關閉或重新產生復原碼時，請選一種第二因子驗證：</p>
        <div class="flex gap-4 text-sm">
          <label v-if="status.totpEnabled"><input v-model="method" type="radio" value="code" /> Authenticator</label>
          <label v-if="status.emailOtpEnabled"><input v-model="method" type="radio" value="emailCode" /> Email 驗證碼</label>
          <label><input v-model="method" type="radio" value="recoveryCode" /> 復原碼</label>
        </div>
        <template v-if="method === 'emailCode'">
          <Button type="button" variant="outline" :disabled="isLoading || waiting" @click="onSendEmailCode('verify')">寄出驗證碼</Button>
          <Input v-model="form.emailCode" inputmode="numeric" maxlength="6" placeholder="信箱收到的 6 碼" />
        </template>
        <Input v-else-if="method === 'recoveryCode'" v-model="form.recoveryCode" placeholder="輸入一組復原碼" />
        <Input v-else v-model="form.code" inputmode="numeric" maxlength="6" placeholder="Authenticator 的 6 碼" />

        <div class="flex flex-wrap gap-2">
          <Button type="button" variant="outline" :disabled="isLoading || waiting" @click="runSecondFactorAction(() => regenerate(form.password, secondFactor()))">
            重新產生復原碼
          </Button>
          <Button v-if="status.totpEnabled" type="button" variant="outline" :disabled="isLoading || waiting" @click="runSecondFactorAction(() => disable(form.password, secondFactor()))">
            解除 Authenticator
          </Button>
          <Button v-if="status.emailOtpEnabled" type="button" variant="outline" :disabled="isLoading || waiting" @click="runSecondFactorAction(() => disableEmailOtp(form.password, secondFactor()))">
            解除 Email 驗證碼
          </Button>
        </div>
      </section>
    </div>
  </main>
</template>

<style scoped></style>

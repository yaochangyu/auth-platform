<script setup lang="ts">
import { reactive, onMounted } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useTwoFactor } from '@/composables/useTwoFactor'

const { isLoading, error, status, setup, recoveryCodes, fetchStatus, startSetup, enable, regenerate, disable } =
  useTwoFactor()

const form = reactive({ password: '', code: '' })

onMounted(fetchStatus)
</script>

<template>
  <main class="flex min-h-screen items-center justify-center bg-background px-4 py-8">
    <div class="w-full max-w-md space-y-6 rounded-lg border bg-card p-8 shadow-sm">
      <div>
        <h1 class="text-2xl font-semibold text-card-foreground">二階段驗證</h1>
        <p class="text-sm text-muted-foreground">
          使用 Authenticator App 產生 6 碼驗證碼，密碼外洩時帳號仍有第二道防線。
        </p>
      </div>

      <p v-if="error" class="text-sm text-destructive">{{ error.title }}</p>

      <section v-if="recoveryCodes.length" class="space-y-2 rounded-md border p-4">
        <h2 class="font-medium text-card-foreground">請立即抄下復原碼</h2>
        <p class="text-sm text-muted-foreground">
          手機遺失時可用復原碼關閉或重新設定；每組只能用一次，離開這個畫面就不會再顯示。
        </p>
        <ul class="grid grid-cols-2 gap-1 font-mono text-sm">
          <li v-for="code in recoveryCodes" :key="code">{{ code }}</li>
        </ul>
      </section>

      <form v-if="status && !status.enabled && !setup" class="space-y-3" @submit.prevent="startSetup(form.password)">
        <div class="space-y-2">
          <Label for="password">目前密碼</Label>
          <Input id="password" v-model="form.password" type="password" required />
        </div>
        <Button type="submit" :disabled="isLoading">開始綁定 Authenticator</Button>
      </form>

      <form v-else-if="setup" class="space-y-3" @submit.prevent="enable(form.code)">
        <p class="text-sm text-card-foreground">
          請在 Authenticator App 新增帳號，密鑰：
          <span class="break-all font-mono">{{ setup.secret }}</span>
        </p>
        <p class="break-all text-xs text-muted-foreground">{{ setup.otpauthUri }}</p>
        <div class="space-y-2">
          <Label for="enableCode">Authenticator 目前顯示的 6 碼</Label>
          <Input id="enableCode" v-model="form.code" inputmode="numeric" maxlength="6" required />
        </div>
        <Button type="submit" :disabled="isLoading">啟用</Button>
      </form>

      <div v-else-if="status?.enabled" class="space-y-4">
        <p class="text-sm text-card-foreground">
          已啟用，尚有 {{ status.recoveryCodesRemaining }} 組可用的復原碼。
        </p>
        <div class="space-y-2">
          <Label for="manageCode">Authenticator 目前顯示的 6 碼</Label>
          <Input id="manageCode" v-model="form.code" inputmode="numeric" maxlength="6" />
        </div>
        <div class="space-y-2">
          <Label for="managePassword">目前密碼</Label>
          <Input id="managePassword" v-model="form.password" type="password" />
        </div>
        <div class="flex gap-2">
          <Button type="button" variant="outline" :disabled="isLoading" @click="regenerate(form.password, form.code)">
            重新產生復原碼
          </Button>
          <Button type="button" variant="outline" :disabled="isLoading" @click="disable(form.password, form.code)">
            關閉二階段驗證
          </Button>
        </div>
      </div>
    </div>
  </main>
</template>

<style scoped></style>

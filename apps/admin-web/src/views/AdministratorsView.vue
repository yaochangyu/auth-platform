<script setup lang="ts">
import { onMounted, ref } from 'vue'
import ErrorNotice from '@/components/ErrorNotice.vue'
import PasswordConfirmButton from '@/components/PasswordConfirmButton.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { useAdministrators } from '@/composables/useAdministrators'
import { useAuthStore } from '@/stores/auth'
import type { Administrator } from '@/types/admin'

const auth = useAuthStore()
const { isLoading, isSaving, error, administrators, candidates, fetchList, search, grant, revoke } = useAdministrators()
const email = ref('')
const waiting = ref(false)
const message = ref('')

const statusText: Record<Administrator['status'], string> = { Active: '啟用中', Pending: '待驗證', Suspended: '停權' }
const ineligibleReason = (member: Administrator) =>
  member.isAdministrator ? '已經是管理員' : member.status !== 'Active' ? '只能指派啟用中的會員' : ''

onMounted(fetchList)

function find() {
  message.value = ''
  search(email.value.trim())
}

async function assign(member: Administrator, password: string) {
  message.value = ''
  if (await grant(member.memberId, password)) {
    message.value = `已指派 ${member.email} 為管理員，對方需重新登入。`
    candidates.value = null
    email.value = ''
    await fetchList()
  }
}

async function remove(member: Administrator, password: string) {
  message.value = ''
  if (await revoke(member.memberId, password)) {
    message.value = `已撤銷 ${member.email} 的管理員權限。`
    await fetchList()
  }
}
</script>

<template>
  <main class="mx-auto max-w-4xl space-y-6 px-4 py-8">
    <h1 class="text-2xl font-semibold text-foreground">管理員</h1>

    <ErrorNotice v-model:waiting="waiting" :error="error" />
    <p v-if="message" class="text-sm text-foreground" role="status">{{ message }}</p>
    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>

    <ul v-else class="divide-y rounded-lg border bg-card">
      <li v-for="member in administrators" :key="member.memberId" class="flex flex-wrap items-center justify-between gap-2 p-4">
        <div>
          <p class="text-sm font-medium text-card-foreground">{{ member.displayName }}</p>
          <p class="text-xs text-muted-foreground">{{ member.email }}・{{ statusText[member.status] }}</p>
        </div>
        <p v-if="member.memberId === auth.profile?.sub" class="text-xs text-muted-foreground">目前登入的帳號，不能撤銷自己</p>
        <PasswordConfirmButton
          v-else
          label="撤銷"
          :title="`確定要撤銷「${member.email}」的管理員權限？`"
          description="對方的所有登入會立即失效，並收到通知信。此動作會記錄在稽核紀錄中。"
          :disabled="isSaving || waiting"
          @confirm="remove(member, $event)"
        />
      </li>
    </ul>

    <section class="space-y-3 rounded-lg border p-4">
      <h2 class="text-lg font-semibold text-foreground">指派管理員</h2>
      <p class="text-sm text-muted-foreground">只能指派已註冊且啟用中的會員。</p>
      <form class="flex flex-wrap items-end gap-3" @submit.prevent="find">
        <div class="min-w-64 flex-1 space-y-1">
          <Label for="email">會員 Email（完整）</Label>
          <Input id="email" v-model="email" type="email" required />
        </div>
        <Button type="submit">搜尋</Button>
      </form>

      <p v-if="candidates?.length === 0" class="text-sm text-muted-foreground">找不到此 Email 的會員。</p>
      <ul v-else-if="candidates" class="divide-y rounded-lg border">
        <li v-for="member in candidates" :key="member.memberId" class="flex flex-wrap items-center justify-between gap-2 p-3">
          <div>
            <p class="text-sm font-medium">{{ member.displayName }}</p>
            <p class="text-xs text-muted-foreground">{{ member.email }}・{{ statusText[member.status] }}</p>
          </div>
          <p v-if="ineligibleReason(member)" class="text-xs text-muted-foreground">{{ ineligibleReason(member) }}</p>
          <PasswordConfirmButton
            v-else
            label="指派"
            :title="`確定要指派「${member.email}」為管理員？`"
            description="對方將擁有管理後台的全部權限，所有登入會失效並需重新登入，也會收到通知信。"
            :disabled="isSaving || waiting"
            @confirm="assign(member, $event)"
          />
        </li>
      </ul>
    </section>
  </main>
</template>

<style scoped></style>

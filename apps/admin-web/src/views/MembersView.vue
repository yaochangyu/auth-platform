<script setup lang="ts">
import { ref } from 'vue'
import ChangeEmployeeEmailDialog from '@/components/ChangeEmployeeEmailDialog.vue'
import CreateEmployeeDialog from '@/components/CreateEmployeeDialog.vue'
import ErrorNotice from '@/components/ErrorNotice.vue'
import PasswordConfirmButton from '@/components/PasswordConfirmButton.vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { useAdminMembers } from '@/composables/useAdminMembers'
import { useAuthStore } from '@/stores/auth'
import type { Administrator, ChangeEmployeeEmailResponse, CreateEmployeeResponse } from '@/types/admin'

const auth = useAuthStore()
const {
  isLoading,
  isSaving,
  error,
  members,
  search,
  suspend,
  reinstate,
  createEmployee,
  resetEmployeePassword,
  changeEmployeeEmail,
  clearError,
} = useAdminMembers()
const email = ref('')
const reason = ref('')
const waiting = ref(false)
const message = ref('')
const createdEmployee = ref<CreateEmployeeResponse | null>(null)

const statusText: Record<Administrator['status'], string> = { Active: '啟用中', Pending: '待驗證', Suspended: '停權' }
const roleText: Record<Administrator['role'], string> = {
  super_admin: '超級管理員',
  admin: '管理員',
  employee: '員工',
  member: '會員',
}

function find() {
  message.value = ''
  search(email.value.trim())
}

function replaceMember(updated: Administrator) {
  if (!members.value) return
  members.value = members.value.map((m) => (m.memberId === updated.memberId ? updated : m))
}

async function onSuspend(member: Administrator, password: string) {
  message.value = ''
  const result = await suspend(member.memberId, password, reason.value.trim())
  if (!result) return

  replaceMember(result.member)
  const cb = result.circuitBreaker
  const summary = `已停權 ${result.member.email}，已作廢 ${cb.revokedApiKeys} 把 API Key、${cb.revokedAuthorizations} 筆授權、${cb.revokedTokens} 個 Token`
  const apps = result.suspendedApplications.map((a) => a.name).join('、')
  const syncNote = result.directorySynced === false ? ' 目錄尚未同步，將由定期比對補寫。' : ''
  message.value = (apps ? `${summary}，連帶停用應用：${apps}。` : `${summary}。`) + syncNote
}

async function onReinstate(member: Administrator, password: string) {
  message.value = ''
  const result = await reinstate(member.memberId, password, reason.value)
  if (!result) return

  replaceMember(result.member)
  const apps = result.suspendedApplications.map((a) => a.name).join('、')
  message.value = apps
    ? `已復權 ${result.member.email}。以下應用仍為停用中（不自動恢復），請視需要前往取消停用：${apps}。`
    : `已復權 ${result.member.email}。`
}

function onEmployeeCreated(result: CreateEmployeeResponse) {
  createdEmployee.value = result
  message.value = `已建立員工帳號 ${result.member.email}。`
}

async function onResetEmployeePassword(member: Administrator, password: string) {
  message.value = ''
  createdEmployee.value = null
  const result = await resetEmployeePassword(member.memberId, password)
  if (!result) return

  replaceMember(result.member)
  createdEmployee.value = result
  message.value = `已重設員工 ${result.member.email} 的密碼。`
}

function onEmployeeEmailChanged(result: ChangeEmployeeEmailResponse) {
  replaceMember(result.member)
  const syncNote = result.directorySynced ? '' : ' 目錄尚未同步，將由定期比對補寫。'
  message.value = `已將員工 Email 修改為 ${result.member.email}。${syncNote}`
}
</script>

<template>
  <main class="mx-auto max-w-4xl space-y-6 px-4 py-8">
    <div class="flex flex-wrap items-center justify-between gap-3">
      <h1 class="text-2xl font-semibold text-foreground">會員</h1>
      <CreateEmployeeDialog
        v-if="auth.isSuperAdmin"
        v-model:waiting="waiting"
        :is-saving="isSaving"
        :error="error"
        :create-employee="createEmployee"
        @clear-error="clearError"
        @created="onEmployeeCreated"
      />
    </div>

    <div v-if="createdEmployee" class="rounded-lg border bg-card p-4 text-sm" role="status">
      <p class="font-medium">請立即抄下員工「{{ createdEmployee.member.email }}」的一次性臨時密碼（重新整理後不再顯示）：</p>
      <p class="mt-2"><code data-testid="employee-temporary-password" class="rounded bg-muted px-2 py-1 font-mono">{{ createdEmployee.temporaryPassword }}</code></p>
    </div>

    <form class="flex flex-wrap items-end gap-3" @submit.prevent="find">
      <div class="min-w-64 flex-1 space-y-1">
        <Label for="email">會員 Email（完整）</Label>
        <Input id="email" v-model="email" type="email" required />
      </div>
      <Button type="submit" :disabled="isLoading">搜尋</Button>
    </form>

    <ErrorNotice v-model:waiting="waiting" :error="error" />
    <p v-if="message" class="text-sm text-foreground" role="status">{{ message }}</p>
    <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
    <p v-else-if="members?.length === 0" class="text-sm text-muted-foreground">找不到此 Email 的會員。</p>

    <ul v-else-if="members" class="divide-y rounded-lg border bg-card">
      <li v-for="member in members" :key="member.memberId" class="flex flex-wrap items-center justify-between gap-2 p-4">
        <div>
          <div class="flex items-center gap-2">
            <p class="text-sm font-medium text-card-foreground">{{ member.displayName }}</p>
            <span class="rounded bg-muted px-1.5 py-0.5 text-xs text-muted-foreground">{{ roleText[member.role] }}</span>
          </div>
          <p class="text-xs text-muted-foreground">{{ member.email }}・{{ statusText[member.status] }}</p>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <template v-if="auth.isSuperAdmin && member.authSource === 'ldap'">
            <PasswordConfirmButton
              label="重設密碼"
              :title="`確定要重設「${member.email}」的密碼？`"
              description="將產生一次性臨時密碼並強制員工於下次登入時變更，同時撤銷所有登入 Session 與權杖。"
              :disabled="isSaving || waiting"
              @confirm="onResetEmployeePassword(member, $event)"
            />
            <ChangeEmployeeEmailDialog
              v-model:waiting="waiting"
              :member-id="member.memberId"
              :current-email="member.email"
              :is-saving="isSaving"
              :error="error"
              :disabled="isSaving || waiting"
              :change-email="changeEmployeeEmail"
              @clear-error="clearError"
              @changed="onEmployeeEmailChanged"
            />
          </template>

          <p v-if="member.isAdministrator" class="text-xs text-muted-foreground">管理員須先至管理員頁撤銷或降級後才能停權／復權</p>
          <p v-else-if="member.status === 'Pending'" class="text-xs text-muted-foreground">待驗證會員不可停權</p>
          <PasswordConfirmButton
            v-else-if="member.status === 'Active'"
            label="停權"
            :title="`確定要停權「${member.email}」？`"
            description="停權後將撤銷該帳號所有登入 Session 與授權，並連帶停用其啟用中的應用程式。此動作會記錄在稽核紀錄並寄出通知信。"
            :disabled="isSaving || waiting"
            :confirm-disabled="!reason.trim()"
            @open="reason = ''"
            @confirm="onSuspend(member, $event)"
          >
            <div class="space-y-1">
              <Label :for="`suspend-reason-${member.memberId}`">停權原因（必填）</Label>
              <Textarea :id="`suspend-reason-${member.memberId}`" v-model="reason" maxlength="500" />
            </div>
          </PasswordConfirmButton>
          <PasswordConfirmButton
            v-else
            label="復權"
            :title="`確定要復權「${member.email}」？`"
            description="復權後該帳號可重新登入，但先前被連帶停用的應用程式不會自動恢復。"
            :disabled="isSaving || waiting"
            @open="reason = ''"
            @confirm="onReinstate(member, $event)"
          >
            <div class="space-y-1">
              <Label :for="`reinstate-reason-${member.memberId}`">復權原因（選填）</Label>
              <Textarea :id="`reinstate-reason-${member.memberId}`" v-model="reason" maxlength="500" />
            </div>
          </PasswordConfirmButton>
        </div>
      </li>
    </ul>
  </main>
</template>

<style scoped></style>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import type { CreateEmployeeResponse, EmailInUseOccupier } from '@/types/admin'

const props = defineProps<{
  isSaving: boolean
  disabled?: boolean
  createEmployee: (payload: {
    email: string
    displayName: string
    currentPassword: string
    releaseUnverifiedMemberId?: string
  }) => Promise<{ created?: CreateEmployeeResponse; occupier?: EmailInUseOccupier }>
}>()

const emit = defineEmits<{
  created: [result: CreateEmployeeResponse]
}>()

const dialogEl = ref<HTMLDialogElement | null>(null)
const staffEmail = ref('')
const displayName = ref('')
const currentPassword = ref('')
const occupier = ref<EmailInUseOccupier | null>(null)

const canVoidOccupier = computed(() =>
  occupier.value !== null && !occupier.value.emailVerified && occupier.value.role === 'member',
)

const conflictMessage = computed(() => {
  if (!occupier.value) return ''
  if (occupier.value.emailVerified) {
    return `此 Email 已被已驗證的一般帳號（${occupier.value.memberId}）佔用，須由本人變更 Email 後再建立，不可由管理員作廢。`
  }
  return `此 Email 已被管理員帳號（${occupier.value.memberId}，角色：${occupier.value.role}）佔用，須先撤銷或降級後才能處理，不可直接作廢。`
})

function open() {
  staffEmail.value = ''
  displayName.value = ''
  currentPassword.value = ''
  occupier.value = null
  dialogEl.value?.showModal()
}

function close() {
  occupier.value = null
  dialogEl.value?.close()
}

async function submit(releaseUnverifiedMemberId?: string) {
  const result = await props.createEmployee({
    email: staffEmail.value.trim(),
    displayName: displayName.value.trim(),
    currentPassword: currentPassword.value,
    ...(releaseUnverifiedMemberId ? { releaseUnverifiedMemberId } : {}),
  })
  if (result.created) {
    close()
    emit('created', result.created)
    return
  }
  if (result.occupier) {
    occupier.value = result.occupier
  }
}
</script>

<template>
  <Button type="button" :disabled="disabled" @click="open">建立員工帳號</Button>

  <dialog ref="dialogEl" class="m-auto w-full max-w-md rounded-lg border bg-card p-6 text-card-foreground shadow-lg backdrop:bg-black/40">
    <form class="space-y-4" @submit.prevent="submit()">
      <h2 class="text-lg font-semibold">建立員工帳號</h2>
      <div class="space-y-1">
        <Label for="employeeEmail">員工 Email</Label>
        <Input id="employeeEmail" v-model="staffEmail" type="email" required />
      </div>
      <div class="space-y-1">
        <Label for="employeeDisplayName">顯示名稱</Label>
        <Input id="employeeDisplayName" v-model="displayName" maxlength="50" required />
      </div>
      <div class="space-y-1">
        <Label for="currentPassword">目前密碼（重新驗證）</Label>
        <Input id="currentPassword" v-model="currentPassword" type="password" required />
      </div>

      <p v-if="occupier && !canVoidOccupier" class="rounded border border-destructive/40 bg-destructive/10 p-3 text-sm text-destructive" role="alert">
        {{ conflictMessage }}
      </p>

      <div v-if="occupier && canVoidOccupier" role="alertdialog" class="space-y-3 rounded border bg-muted/50 p-3 text-sm">
        <p>此 Email 已被未驗證一般帳號佔用（ID：<code>{{ occupier.memberId }}</code>，狀態：{{ occupier.status }}，角色：{{ occupier.role }}）。</p>
        <p class="text-xs text-muted-foreground">確認後將於同一交易作廢該帳號的 Email（改為 @void.invalid，不停權、不刪除），並立即建立員工帳號。</p>
        <div class="flex justify-end gap-2">
          <Button type="button" variant="outline" size="sm" :disabled="isSaving" @click="occupier = null">取消作廢</Button>
          <Button type="button" variant="destructive" size="sm" :disabled="isSaving" @click="submit(occupier.memberId)">
            作廢此帳號 Email 並建立員工
          </Button>
        </div>
      </div>

      <div class="flex justify-end gap-2">
        <Button type="button" variant="outline" :disabled="isSaving" @click="close">取消</Button>
        <Button type="submit" :disabled="isSaving">確定建立</Button>
      </div>
    </form>
  </dialog>
</template>

<style scoped></style>

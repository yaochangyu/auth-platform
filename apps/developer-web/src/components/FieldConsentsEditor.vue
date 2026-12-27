<script setup lang="ts">
import { reactive, watch } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import {
  MEMBER_CONSENT_FIELDS,
  type FieldChangeStatus,
  type FieldConsentItem,
  type MemberConsentField,
} from '@/types/application'

const props = defineProps<{
  modelValue?: FieldConsentItem[]
  approvedFields?: FieldConsentItem[]
  pendingFields?: FieldConsentItem[]
  fieldChangeStatus?: FieldChangeStatus
  fieldChangeReviewComment?: string | null
  disabled?: boolean
  showSaveButton?: boolean
  isSaving?: boolean
  saved?: boolean
  errors?: Record<string, string[]>
}>()

const emit = defineEmits<{
  'update:modelValue': [value: FieldConsentItem[]]
  save: [value: FieldConsentItem[]]
}>()

interface RowState {
  selected: boolean
  required: boolean
  purpose: string
}

const rows = reactive<Record<MemberConsentField, RowState>>({
  nickname: { selected: false, required: false, purpose: '' },
  email: { selected: false, required: false, purpose: '' },
  birthday: { selected: false, required: false, purpose: '' },
  education: { selected: false, required: false, purpose: '' },
  job_title: { selected: false, required: false, purpose: '' },
  address: { selected: false, required: false, purpose: '' },
  phone_number: { selected: false, required: false, purpose: '' },
})

function syncFromItems(items: FieldConsentItem[]) {
  const byField = new Map(items.map((i) => [i.field, i]))
  for (const { field } of MEMBER_CONSENT_FIELDS) {
    const item = byField.get(field)
    rows[field].selected = Boolean(item)
    rows[field].required = item?.required ?? false
    rows[field].purpose = item?.purpose ?? ''
  }
}

watch(
  () => props.modelValue,
  (val) => {
    if (val) syncFromItems(val)
  },
  { immediate: true },
)

function buildItems(): FieldConsentItem[] {
  return MEMBER_CONSENT_FIELDS.filter(({ field }) => rows[field].selected).map(({ field }) => ({
    field,
    required: rows[field].required,
    purpose: rows[field].purpose,
  }))
}

function notifyChange() {
  emit('update:modelValue', buildItems())
}

function fieldConsentErrors(): string[] {
  if (!props.errors) return []
  return Object.entries(props.errors)
    .filter(([k]) => k.toLowerCase().includes('fieldconsents') || k.toLowerCase().includes('purpose'))
    .flatMap(([, msgs]) => msgs)
}
</script>

<template>
  <section aria-label="會員資料欄位授權" class="space-y-4 rounded-lg border bg-card p-5">
    <div class="space-y-1">
      <h2 class="text-base font-semibold text-card-foreground">會員資料欄位授權</h2>
      <p class="text-xs text-muted-foreground">
        逐欄勾選需要向會員請求授權的資料欄位，標明必要或選填並填寫使用目的。已上線後縮減欄位立即生效，新增、改必要或改目的須經管理員重審。
      </p>
    </div>

    <div
      v-if="fieldChangeStatus === 'PendingReview'"
      class="rounded-md border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900"
    >
      <p class="font-medium">欄位變更待審核</p>
      <p class="mt-1 text-xs">審核期間仍以目前生效中設定運作；以下顯示您送出的待審變更設定。</p>
    </div>

    <div
      v-else-if="fieldChangeStatus === 'Rejected'"
      class="rounded-md border border-rose-300 bg-rose-50 p-3 text-sm text-rose-900"
    >
      <p class="font-medium">欄位變更申請已退件</p>
      <p class="mt-1 text-xs">退件原因：{{ fieldChangeReviewComment ?? '（未提供）' }}</p>
    </div>

    <div class="space-y-3">
      <div
        v-for="item in MEMBER_CONSENT_FIELDS"
        :key="item.field"
        class="space-y-2 rounded-md border p-3"
      >
        <div class="flex flex-wrap items-center justify-between gap-3">
          <div class="flex items-center gap-2">
            <input
              :id="`consent-field-${item.field}`"
              v-model="rows[item.field].selected"
              type="checkbox"
              :disabled="disabled"
              class="h-4 w-4 rounded border-input"
              @change="notifyChange"
            />
            <Label :for="`consent-field-${item.field}`" class="font-medium">{{ item.label }}</Label>
          </div>

          <label class="flex items-center gap-1.5 text-xs text-muted-foreground">
            <input
              v-model="rows[item.field].required"
              type="checkbox"
              :aria-label="`${item.label} 設為必要欄位`"
              :disabled="disabled || !rows[item.field].selected"
              class="h-3.5 w-3.5 rounded border-input"
              @change="notifyChange"
            />
            <span>必要欄位</span>
          </label>
        </div>

        <div class="space-y-1">
          <Input
            v-model="rows[item.field].purpose"
            :aria-label="`${item.label} 使用目的`"
            :placeholder="`請填寫 ${item.label} 的使用目的`"
            :disabled="disabled || !rows[item.field].selected"
            :required="rows[item.field].selected"
            maxlength="200"
            @input="notifyChange"
          />
        </div>
      </div>
    </div>

    <p v-for="msg in fieldConsentErrors()" :key="msg" class="text-sm text-destructive">{{ msg }}</p>
    <p v-if="saved" class="text-sm text-emerald-700">已更新欄位設定。</p>

    <div v-if="showSaveButton" class="pt-1">
      <Button type="button" :disabled="disabled || isSaving" @click="emit('save', buildItems())">
        {{ isSaving ? '儲存中...' : '儲存欄位設定' }}
      </Button>
    </div>
  </section>
</template>

<style scoped></style>

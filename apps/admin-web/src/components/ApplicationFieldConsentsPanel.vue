<script setup lang="ts">
import { computed, ref } from 'vue'
import { Button } from '@/components/ui/button'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { FIELD_CONSENT_LABELS, type AdminApplication } from '@/types/admin'

const props = defineProps<{
  application: AdminApplication
  isSaving: boolean
  notice: string
}>()

const emit = defineEmits<{
  approve: [reason: string]
  reject: [reason: string]
}>()

const fieldChangeReason = ref('')
const isInitialReviewStage = computed(
  () => props.application.status === 'PendingReview' || props.application.status === 'Rejected',
)
const fieldSectionTitle = computed(() =>
  isInitialReviewStage.value ? '申請的會員資料欄位' : '目前生效的會員資料欄位',
)
const displayFieldConsents = computed(() =>
  isInitialReviewStage.value
    ? props.application.pendingFieldConsents
    : props.application.approvedFieldConsents,
)
const hasPendingFieldChange = computed(
  () => props.application.status === 'Active' && props.application.fieldChangeStatus === 'PendingReview',
)

function onApprove() {
  emit('approve', fieldChangeReason.value)
  fieldChangeReason.value = ''
}

function onReject() {
  emit('reject', fieldChangeReason.value)
  fieldChangeReason.value = ''
}
</script>

<template>
  <section aria-label="申請的會員資料欄位" class="space-y-3 rounded-lg border bg-card p-4 text-sm">
    <h2 class="font-medium text-card-foreground">{{ fieldSectionTitle }}</h2>
    <p v-if="displayFieldConsents.length === 0" class="text-muted-foreground">（未申請會員資料欄位）</p>
    <ul v-else class="space-y-2">
      <li
        v-for="item in displayFieldConsents"
        :key="item.field"
        class="flex flex-wrap items-center justify-between gap-2 rounded border p-2.5"
      >
        <div class="flex items-center gap-2">
          <span class="font-medium">{{ FIELD_CONSENT_LABELS[item.field] }}</span>
          <span
            class="rounded px-1.5 py-0.5 text-xs"
            :class="item.required ? 'bg-rose-100 text-rose-800' : 'bg-muted text-muted-foreground'"
          >
            {{ item.required ? '必要' : '選填' }}
          </span>
        </div>
        <span class="text-muted-foreground">{{ item.purpose }}</span>
      </li>
    </ul>
  </section>

  <p v-if="notice" class="text-sm text-emerald-700">{{ notice }}</p>

  <section
    v-if="hasPendingFieldChange"
    aria-label="待審欄位變更"
    class="space-y-4 rounded-lg border border-amber-300 bg-amber-50/50 p-4 text-sm"
  >
    <h2 class="text-base font-semibold text-foreground">待審欄位變更（變更前後對比）</h2>

    <div class="grid gap-4 sm:grid-cols-2">
      <div
        v-for="group in [
          { key: 'before', title: '變更前（生效中）', titleClass: 'text-muted-foreground', items: application.approvedFieldConsents },
          { key: 'after', title: '變更後（待審申請）', titleClass: 'text-amber-900', items: application.pendingFieldConsents },
        ]"
        :key="group.key"
        class="space-y-2 rounded border bg-card p-3"
      >
        <p class="font-medium" :class="group.titleClass">{{ group.title }}</p>
        <p v-if="group.items.length === 0" class="text-xs text-muted-foreground">（無）</p>
        <ul v-else class="space-y-1.5 text-xs">
          <li v-for="item in group.items" :key="`${group.key}-${item.field}`">
            <span class="font-medium">{{ FIELD_CONSENT_LABELS[item.field] }}</span>
            （{{ item.required ? '必要' : '選填' }}）：{{ item.purpose }}
          </li>
        </ul>
      </div>
    </div>

    <div class="space-y-2">
      <Label for="fieldChangeReason">欄位變更審核意見（退件必填，核准選填）</Label>
      <Textarea id="fieldChangeReason" v-model="fieldChangeReason" maxlength="500" />
    </div>

    <div class="flex flex-wrap gap-2">
      <Button type="button" :disabled="isSaving" @click="onApprove">核准欄位變更</Button>
      <Button type="button" variant="destructive" :disabled="isSaving" @click="onReject">退件欄位變更</Button>
    </div>
  </section>
</template>

<style scoped></style>

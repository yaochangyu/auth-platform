<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { ExternalLink, Mail, MessageSquare, RefreshCw, X } from '@lucide/vue'
import RoleBadge from '@/components/RoleBadge.vue'
import { useInbox } from '@/composables/useInbox'

const props = defineProps<{
  open: boolean
  mailpitUrl: string
  smspitUrl: string
}>()

const emit = defineEmits<{
  close: []
}>()

const { emails, smsList, isLoading, error, fetchInbox } = useInbox()
const activeTab = ref<'email' | 'sms'>('email')
const copiedId = ref<string | null>(null)

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen) {
      fetchInbox()
    }
  },
)

onMounted(() => {
  if (props.open) {
    fetchInbox()
  }
})

async function copyOtp(id: string, otp: string) {
  try {
    await navigator.clipboard.writeText(otp)
    copiedId.value = id
    setTimeout(() => {
      copiedId.value = null
    }, 1800)
  } catch {
    // ignore
  }
}
</script>

<template>
  <div v-if="open" class="fixed inset-0 z-50 flex justify-end bg-black/45">
    <aside
      class="flex h-full w-full max-w-lg flex-col border-l border-[var(--rule-strong)] bg-[var(--surface)] text-[var(--ink)]"
      style="box-shadow: var(--shadow-float)"
    >
      <div class="flex items-center justify-between border-b border-[var(--rule)] px-5 py-4">
        <div>
          <div class="flex flex-wrap items-center gap-2">
            <h2 class="text-base font-semibold text-[var(--ink)]">虛擬驗證信與簡訊 OTP 捷徑</h2>
            <RoleBadge role="tool" />
          </div>
          <p class="mt-0.5 text-xs text-[var(--ink-2)]">
            攔截本機 Mailpit 與 Smspit，可檢視會員註冊驗證信與開發者審核結果通知信。
          </p>
        </div>
        <div class="flex items-center gap-2">
          <button
            type="button"
            class="ui-btn-secondary"
            :disabled="isLoading"
            @click="fetchInbox"
          >
            <RefreshCw class="size-3.5 text-[var(--muted)]" :class="{ 'animate-spin': isLoading }" :stroke-width="1.5" />
            <span>重新整理</span>
          </button>
          <button
            type="button"
            class="rounded-[6px] p-1 text-[var(--muted)] transition-colors duration-150 hover:bg-[var(--raised)] hover:text-[var(--ink)]"
            @click="emit('close')"
          >
            <X class="size-4" :stroke-width="1.5" />
          </button>
        </div>
      </div>

      <div class="flex items-center justify-between border-b border-[var(--rule)] px-5 py-2.5 text-xs">
        <div class="inline-flex gap-1 rounded-[8px] border border-[var(--rule)] bg-[var(--bg)] p-0.5">
          <button
            type="button"
            class="inline-flex items-center gap-1.5 rounded-[6px] border px-2.5 py-1 font-medium transition-[color,background-color,border-color] duration-150"
            :class="
              activeTab === 'email'
                ? 'border-[var(--rule)] bg-[var(--surface)] text-[var(--ink)]'
                : 'border-transparent text-[var(--muted)] hover:text-[var(--ink)]'
            "
            @click="activeTab = 'email'"
          >
            <Mail class="size-3.5" :stroke-width="1.5" />
            <span>Mailpit 信件 ({{ emails.length }})</span>
          </button>
          <button
            type="button"
            class="inline-flex items-center gap-1.5 rounded-[6px] border px-2.5 py-1 font-medium transition-[color,background-color,border-color] duration-150"
            :class="
              activeTab === 'sms'
                ? 'border-[var(--rule)] bg-[var(--surface)] text-[var(--ink)]'
                : 'border-transparent text-[var(--muted)] hover:text-[var(--ink)]'
            "
            @click="activeTab = 'sms'"
          >
            <MessageSquare class="size-3.5" :stroke-width="1.5" />
            <span>Smspit 簡訊 ({{ smsList.length }})</span>
          </button>
        </div>
        <a
          :href="activeTab === 'email' ? mailpitUrl : smspitUrl"
          target="_blank"
          rel="noreferrer"
          class="inline-flex items-center gap-1 text-xs text-[var(--ink-2)] transition-colors duration-150 hover:text-[var(--accent)] hover:underline"
        >
          <span>開啟完整介面</span>
          <ExternalLink class="size-3.5" :stroke-width="1.5" />
        </a>
      </div>

      <div class="flex-1 space-y-3 overflow-y-auto p-5">
        <p
          v-if="error"
          class="rounded-[8px] border border-[var(--danger)]/30 bg-[var(--danger-tint)] px-3 py-2 text-xs text-[var(--danger)]"
        >
          {{ error }}
        </p>

        <template v-if="activeTab === 'email'">
          <p v-if="emails.length === 0" class="py-8 text-center text-xs text-[var(--muted)]">
            目前尚未攔截到任何 Email
          </p>
          <div
            v-for="item in emails"
            :key="item.id"
            class="rounded-[10px] border border-[var(--rule)] bg-[var(--bg)] p-4 text-sm"
          >
            <div class="flex items-start justify-between gap-2">
              <p class="font-semibold text-[var(--ink)]">{{ item.subject || '（無主旨）' }}</p>
              <span class="shrink-0 font-mono text-xs text-[var(--muted)]">
                {{ new Date(item.createdAt).toLocaleTimeString() }}
              </span>
            </div>
            <p class="mt-0.5 text-xs text-[var(--ink-2)]">收件者：{{ item.to }}</p>
            <p class="mt-2 whitespace-pre-wrap text-xs leading-relaxed text-[var(--ink-2)]">{{ item.snippet }}</p>
            <div v-if="item.actionLinks.length > 0" class="mt-3 flex flex-wrap gap-2">
              <a
                v-for="(link, idx) in item.actionLinks"
                :key="link"
                :href="link"
                target="_blank"
                rel="noreferrer"
                class="ui-btn-primary"
              >
                <span>開啟驗證連結{{ item.actionLinks.length > 1 ? ` #${idx + 1}` : '' }}</span>
                <ExternalLink class="size-3.5" :stroke-width="1.5" />
              </a>
            </div>
          </div>
        </template>

        <template v-else>
          <p v-if="smsList.length === 0" class="py-8 text-center text-xs text-[var(--muted)]">
            目前尚未攔截到任何簡訊
          </p>
          <div
            v-for="sms in smsList"
            :key="sms.id"
            class="rounded-[10px] border border-[var(--rule)] bg-[var(--bg)] p-4 text-sm"
          >
            <div class="flex items-center justify-between">
              <span class="font-mono text-xs font-semibold text-[var(--ink)]">{{ sms.to }}</span>
              <span class="font-mono text-xs text-[var(--muted)]">
                {{ new Date(sms.createdAt).toLocaleTimeString() }}
              </span>
            </div>
            <p class="mt-1.5 text-xs text-[var(--ink-2)]">{{ sms.message }}</p>
            <div v-if="sms.otp" class="mt-2.5">
              <button
                type="button"
                class="ui-btn-primary font-mono"
                @click="copyOtp(sms.id, sms.otp)"
              >
                {{ copiedId === sms.id ? `已複製 OTP：${sms.otp}` : `複製 OTP：${sms.otp}` }}
              </button>
            </div>
          </div>
        </template>
      </div>
    </aside>
  </div>
</template>

<style scoped></style>

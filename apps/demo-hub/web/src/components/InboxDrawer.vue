<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { ExternalLink, Mail, MessageSquare, RefreshCw, X } from '@lucide/vue'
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
  <div v-if="open" class="fixed inset-0 z-50 flex justify-end bg-slate-900/40">
    <aside class="flex h-full w-full max-w-lg flex-col bg-white shadow-2xl">
      <div class="flex items-center justify-between border-b border-slate-200 px-5 py-4">
        <div>
          <h2 class="text-base font-semibold text-slate-900">虛擬驗證信與簡訊 OTP 捷徑</h2>
          <p class="text-xs text-slate-500">直接讀取本機 Mailpit 與 Smspit，註冊驗證不用切換視窗</p>
        </div>
        <div class="flex items-center gap-2">
          <button
            type="button"
            class="inline-flex items-center gap-1 rounded-md border border-slate-300 px-2.5 py-1.5 text-xs font-medium text-slate-700 hover:bg-slate-50"
            :disabled="isLoading"
            @click="fetchInbox"
          >
            <RefreshCw class="size-3.5" :class="{ 'animate-spin': isLoading }" />
            重新整理
          </button>
          <button type="button" class="rounded p-1 text-slate-400 hover:bg-slate-100" @click="emit('close')">
            <X class="size-5" />
          </button>
        </div>
      </div>

      <div class="flex items-center justify-between border-b border-slate-200 px-5 py-2.5 text-sm">
        <div class="flex gap-2">
          <button
            type="button"
            class="inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 font-medium"
            :class="activeTab === 'email' ? 'bg-slate-900 text-white' : 'text-slate-600 hover:bg-slate-100'"
            @click="activeTab = 'email'"
          >
            <Mail class="size-4" />
            Mailpit 信件 ({{ emails.length }})
          </button>
          <button
            type="button"
            class="inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 font-medium"
            :class="activeTab === 'sms' ? 'bg-slate-900 text-white' : 'text-slate-600 hover:bg-slate-100'"
            @click="activeTab = 'sms'"
          >
            <MessageSquare class="size-4" />
            Smspit 簡訊 ({{ smsList.length }})
          </button>
        </div>
        <a
          :href="activeTab === 'email' ? mailpitUrl : smspitUrl"
          target="_blank"
          rel="noreferrer"
          class="inline-flex items-center gap-1 text-xs text-slate-600 hover:text-slate-900 hover:underline"
        >
          開啟完整介面
          <ExternalLink class="size-3" />
        </a>
      </div>

      <div class="flex-1 space-y-3 overflow-y-auto p-5">
        <p v-if="error" class="rounded-md bg-rose-50 px-3 py-2 text-sm text-rose-700">{{ error }}</p>

        <template v-if="activeTab === 'email'">
          <p v-if="emails.length === 0" class="py-8 text-center text-sm text-slate-500">目前尚未攔截到任何 Email。</p>
          <div
            v-for="item in emails"
            :key="item.id"
            class="rounded-lg border border-slate-200 bg-slate-50/70 p-4 text-sm"
          >
            <div class="flex items-start justify-between gap-2">
              <p class="font-semibold text-slate-900">{{ item.subject || '（無主旨）' }}</p>
              <span class="shrink-0 text-xs text-slate-400">{{ new Date(item.createdAt).toLocaleTimeString() }}</span>
            </div>
            <p class="mt-0.5 text-xs text-slate-600">收件者：{{ item.to }}</p>
            <p class="mt-2 whitespace-pre-wrap text-xs text-slate-700">{{ item.snippet }}</p>
            <div v-if="item.actionLinks.length > 0" class="mt-3 flex flex-wrap gap-2">
              <a
                v-for="(link, idx) in item.actionLinks"
                :key="link"
                :href="link"
                target="_blank"
                rel="noreferrer"
                class="inline-flex items-center gap-1 rounded-md bg-teal-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-teal-700"
              >
                點擊開啟驗證連結{{ item.actionLinks.length > 1 ? ` #${idx + 1}` : '' }}
                <ExternalLink class="size-3" />
              </a>
            </div>
          </div>
        </template>

        <template v-else>
          <p v-if="smsList.length === 0" class="py-8 text-center text-sm text-slate-500">目前尚未攔截到任何簡訊。</p>
          <div
            v-for="sms in smsList"
            :key="sms.id"
            class="rounded-lg border border-slate-200 bg-slate-50/70 p-4 text-sm"
          >
            <div class="flex items-center justify-between">
              <span class="font-mono text-xs font-semibold text-slate-900">{{ sms.to }}</span>
              <span class="text-xs text-slate-400">{{ new Date(sms.createdAt).toLocaleTimeString() }}</span>
            </div>
            <p class="mt-1.5 text-xs text-slate-700">{{ sms.message }}</p>
            <div v-if="sms.otp" class="mt-2.5">
              <button
                type="button"
                class="rounded-md bg-slate-900 px-3 py-1 text-xs font-medium text-white hover:bg-slate-800"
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

<script setup lang="ts">
import { reactive } from 'vue'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import type { SocialIdentity, SocialProviderName } from '@/types/auth'

defineProps<{ identities: SocialIdentity[]; providers: SocialProviderName[]; hasPassword: boolean; isSubmitting: boolean; loadFailed?: boolean }>()
const emit = defineEmits<{ link: [provider: SocialProviderName]; unlink: [provider: SocialProviderName, currentPassword: string] }>()

const NAMES: Record<SocialProviderName, string> = { google: 'Google', microsoft: 'Microsoft', line: 'LINE', facebook: 'Facebook', apple: 'Apple' }
const passwords = reactive<Record<string, string>>({})
const formatDate = (value: string) => new Date(value).toLocaleString('zh-TW')
</script>

<template>
  <div class="space-y-4">
    <ul v-if="identities.length" class="space-y-3">
      <li v-for="identity in identities" :key="identity.provider" class="space-y-2 rounded-md border p-3">
        <div>
          <p class="font-medium text-card-foreground">{{ NAMES[identity.provider] }}</p>
          <p class="text-xs text-muted-foreground">
            綁定於 {{ formatDate(identity.linkedAt) }}<template v-if="identity.lastLoginAt">，最後登入 {{ formatDate(identity.lastLoginAt) }}</template>
          </p>
        </div>
        <form class="flex gap-2" @submit.prevent="emit('unlink', identity.provider, passwords[identity.provider] ?? '')">
          <Input v-model="passwords[identity.provider]" type="password" placeholder="目前密碼" :disabled="!hasPassword" required />
          <Button type="submit" variant="outline" :disabled="!hasPassword || isSubmitting">解除綁定</Button>
        </form>
        <p v-if="!hasPassword" class="text-xs text-muted-foreground">尚未設定密碼，無法解除綁定；請先設定密碼，才能保證之後仍能登入。</p>
      </li>
    </ul>
    <p v-else-if="!loadFailed" class="text-sm text-muted-foreground">目前沒有綁定任何社群帳號。</p>

    <div v-if="providers.some((provider) => !identities.some((identity) => identity.provider === provider))" class="space-y-2">
      <template v-for="provider in providers" :key="provider">
        <Button v-if="!identities.some((identity) => identity.provider === provider)" type="button" variant="outline" class="w-full" @click="emit('link', provider)">
          綁定 {{ NAMES[provider] }}
        </Button>
      </template>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { Button } from '@/components/ui/button'
import { Label } from '@/components/ui/label'
import { useConsent } from '@/composables/useConsent'

const props = defineProps<{ consentId: string }>()

const { isLoading, error, details, selectedScopes, selectedFields, submitUrl, fetchDetails, isRequired } = useConsent(
  props.consentId,
)

const offlineAccessScope = computed(() =>
  details.value?.scopes.find((scope) => scope.name === 'offline_access') ?? null,
)

const hiddenScopes = computed(() =>
  details.value?.scopes.filter((scope) => scope.name !== 'offline_access') ?? [],
)

onMounted(fetchDetails)
</script>

<template>
  <p v-if="isLoading" class="text-sm text-muted-foreground">載入中...</p>
  <p v-else-if="error" class="text-sm text-destructive">{{ error.title }}</p>

  <form v-else-if="details" method="post" :action="submitUrl" class="space-y-6">
    <p class="text-sm text-card-foreground">
      <strong>{{ details.applicationName }}</strong> 想要存取您的下列資料：
    </p>

    <template v-if="details.fields.length > 0">
      <input v-for="scope in hiddenScopes" :key="`hidden-${scope.name}`" type="hidden" name="scope" :value="scope.name" />
      <ul class="space-y-3">
        <li v-for="item in details.fields" :key="item.field" class="flex items-start gap-3 rounded-md border p-3">
          <input
            :id="`field-${item.field}`"
            v-model="selectedFields"
            type="checkbox"
            name="field"
            :value="item.field"
            :disabled="item.required"
            class="mt-1 size-4 accent-primary"
          />
          <input v-if="item.required" type="hidden" name="field" :value="item.field" />
          <div class="space-y-1 text-sm">
            <div class="flex flex-wrap items-center gap-2">
              <Label :for="`field-${item.field}`" class="font-medium">{{ item.label }}</Label>
              <span class="rounded bg-muted px-1.5 py-0.5 text-xs text-muted-foreground">
                {{ item.required ? '必要' : '選填' }}
              </span>
              <span v-if="!item.isFilled" class="rounded bg-amber-100 px-1.5 py-0.5 text-xs text-amber-800">
                尚未填寫
              </span>
            </div>
            <p class="text-xs text-muted-foreground">{{ item.purpose }}</p>
          </div>
        </li>
        <li v-if="offlineAccessScope" class="flex items-start gap-3 rounded-md border p-3">
          <input
            id="scope-offline_access"
            v-model="selectedScopes"
            type="checkbox"
            name="scope"
            value="offline_access"
            class="mt-1 size-4 accent-primary"
          />
          <Label for="scope-offline_access" class="text-sm">{{ offlineAccessScope.description }}</Label>
        </li>
      </ul>
    </template>

    <ul v-else class="space-y-3">
      <li v-for="scope in details.scopes" :key="scope.name" class="flex items-start gap-3">
        <input
          :id="`scope-${scope.name}`"
          v-model="selectedScopes"
          type="checkbox"
          name="scope"
          :value="scope.name"
          :disabled="isRequired(scope.name)"
          class="mt-1 size-4 accent-primary"
        />
        <input v-if="isRequired(scope.name)" type="hidden" name="scope" :value="scope.name" />
        <Label :for="`scope-${scope.name}`">{{ scope.description }}</Label>
      </li>
    </ul>

    <div class="flex gap-3">
      <Button type="submit" name="decision" value="deny" variant="outline" class="flex-1">拒絕</Button>
      <Button type="submit" name="decision" value="approve" class="flex-1">同意</Button>
    </div>
  </form>
</template>

<style scoped></style>

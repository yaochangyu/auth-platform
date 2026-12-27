import { createRouter, createWebHistory } from 'vue-router'
import { clearConnectionError, showConnectionError } from '@/composables/useConnectionBanner'
import { useOAuth } from '@/composables/useOAuth'
import { isSetupRequired } from '@/composables/useSetup'
import { setupChunkRecovery } from '@/composables/useChunkRecovery'
import { useAuthStore } from '@/stores/auth'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', redirect: '/applications' },
    { path: '/oauth/callback', component: () => import('@/views/OAuthCallbackView.vue') },
    { path: '/setup', component: () => import('@/views/SetupView.vue') },
    { path: '/applications', component: () => import('@/views/ApplicationListView.vue'), meta: { requiresAuth: true } },
    { path: '/applications/:applicationId', component: () => import('@/views/ApplicationDetailView.vue'), meta: { requiresAuth: true } },
    { path: '/members', component: () => import('@/views/MembersView.vue'), meta: { requiresAuth: true } },
    { path: '/administrators', component: () => import('@/views/AdministratorsView.vue'), meta: { requiresAuth: true, requiresSuperAdmin: true } },
    { path: '/failed-emails', component: () => import('@/views/FailedEmailsView.vue'), meta: { requiresAuth: true } },
    { path: '/audit-logs', component: () => import('@/views/AuditLogsView.vue'), meta: { requiresAuth: true } },
  ],
})

// Auth Guard：沒有有效 Access Token 就轉往 auth-server 登入（Dogfooding），成功後回到原本要去的頁面。
// 是否為管理員由 admin-api 判定（非管理員一律 403），前端只負責顯示。
// 還沒有任何超級管理員時（#107、#123）先導到初始設定頁；已有超級管理員時設定頁不可用。
router.beforeEach(async (to) => {
  clearConnectionError()
  const retry = () => void router.replace({ path: to.path, query: to.query, hash: to.hash, force: true })

  if (to.path === '/setup') {
    const setup = await isSetupRequired()
    if (setup === 'connection-error') {
      showConnectionError(retry)
      return false
    }
    return setup === 'required' || '/applications'
  }

  if (!to.meta.requiresAuth) {
    return true
  }

  const auth = useAuthStore()
  if (auth.isAuthenticated) {
    return to.meta.requiresSuperAdmin && !auth.isSuperAdmin ? '/applications' : true
  }

  const setup = await isSetupRequired()
  if (setup === 'connection-error') {
    showConnectionError(retry)
    return false
  }
  if (setup === 'required') {
    return '/setup'
  }

  await useOAuth().startLogin(to.fullPath)
  return false
})

setupChunkRecovery(router)

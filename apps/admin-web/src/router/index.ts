import { createRouter, createWebHistory, isNavigationFailure, NavigationFailureType } from 'vue-router'
import { clearConnectionError, getNavigationSeq, nextNavigationSeq, showConnectionError } from '@/composables/useConnectionBanner'
import { useOAuth } from '@/composables/useOAuth'
import { checkSetup } from '@/composables/useSetup'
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
  const seq = nextNavigationSeq()
  const retry = () => {
    const nav = to.fullPath === router.currentRoute.value.fullPath ? router.replace : router.push
    void nav({ path: to.path, query: to.query, hash: to.hash, force: true })
  }

  if (to.path === '/setup') {
    const setup = await checkSetup()
    if (seq !== getNavigationSeq()) return false
    if (setup === 'connection-error') {
      showConnectionError(retry, seq)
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

  const setup = await checkSetup()
  if (seq !== getNavigationSeq()) return false
  if (setup === 'connection-error') {
    showConnectionError(retry, seq)
    return false
  }
  if (setup === 'required') {
    return '/setup'
  }

  await useOAuth().startLogin(to.fullPath)
  return false
})

router.afterEach((_to, _from, failure) => {
  if (isNavigationFailure(failure, NavigationFailureType.duplicated)) {
    clearConnectionError()
  }
})

setupChunkRecovery(router)

import { createRouter, createWebHistory, isNavigationFailure, NavigationFailureType } from 'vue-router'
import { clearConnectionError, getNavigationSeq, nextNavigationSeq, showConnectionError } from '@/composables/useConnectionBanner'
import { fetchPasswordStatus } from '@/composables/usePasswordStatus'
import { setupChunkRecovery } from '@/composables/useChunkRecovery'
import { safeReturnUrl } from '@/lib/safeReturnUrl'
import { useAuthStore } from '@/stores/auth'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', redirect: '/login' },
    { path: '/login', component: () => import('@/views/LoginView.vue'), meta: { guestOnly: true } },
    { path: '/register', component: () => import('@/views/RegisterView.vue') },
    { path: '/register/complete', component: () => import('@/views/CompleteRegistrationView.vue') },
    { path: '/verify-email', component: () => import('@/views/VerifyEmailView.vue') },
    { path: '/confirm-email-change', component: () => import('@/views/ConfirmEmailChangeView.vue') },
    { path: '/forgot-password', component: () => import('@/views/ForgotPasswordView.vue') },
    { path: '/reset-password', component: () => import('@/views/ResetPasswordView.vue') },
    { path: '/password-expired', component: () => import('@/views/PasswordExpiredView.vue') },
    {
      path: '/member',
      component: () => import('@/views/MemberProfileView.vue'),
      meta: { requiresAuth: true },
    },
    {
      path: '/oauth/consent',
      component: () => import('@/views/ConsentView.vue'),
      meta: { requiresAuth: true },
    },
    {
      path: '/account/edit',
      component: () => import('@/views/AccountEditView.vue'),
      meta: { requiresAuth: true },
    },
    {
      path: '/two-factor',
      component: () => import('@/views/TwoFactorView.vue'),
      meta: { requiresAuth: true },
    },
    {
      path: '/devices',
      component: () => import('@/views/DevicesView.vue'),
      meta: { requiresAuth: true },
    },
    {
      path: '/login-history',
      component: () => import('@/views/LoginHistoryView.vue'),
      meta: { requiresAuth: true },
    },
    {
      path: '/social-identities',
      component: () => import('@/views/SocialIdentitiesView.vue'),
      meta: { requiresAuth: true },
    },
    {
      path: '/connected-apps',
      component: () => import('@/views/ConnectedAppsView.vue'),
      meta: { requiresAuth: true },
    },
  ],
})

// Auth Guard：受保護路由先向後端確認 Session Cookie 仍有效（GET /api/v1/member/profile），
// 不通過就導回登入頁並帶上 returnUrl，讓登入成功後能導回原本想去的頁面。
router.beforeEach(async (to) => {
  const seq = nextNavigationSeq()
  const retry = () => {
    const nav = to.fullPath === router.currentRoute.value.fullPath ? router.replace : router.push
    void nav({ path: to.path, query: to.query, hash: to.hash, force: true })
  }

  if (to.meta.guestOnly) {
    const profileStatus = await useAuthStore().fetchProfile()
    if (seq !== getNavigationSeq()) return false
    if (profileStatus === 'ok') {
      window.location.replace(safeReturnUrl(to.query.returnUrl))
      return false
    }
    if (profileStatus === 'connection-error') {
      showConnectionError(retry, seq)
    }
    return true
  }

  if (!to.meta.requiresAuth) {
    return true
  }

  const store = useAuthStore()
  const profileStatus = await store.fetchProfile()
  if (seq !== getNavigationSeq()) return false
  if (profileStatus === 'connection-error') {
    showConnectionError(retry, seq)
    return false
  }
  if (profileStatus === 'unauthenticated') {
    return { path: '/login', query: { returnUrl: to.fullPath } }
  }

  // 密碼到期的 Session 只能先改密碼。同意頁交給它自己處理，才能帶回原授權網址。
  if (to.path !== '/oauth/consent') {
    const pwStatus = await fetchPasswordStatus()
    if (seq !== getNavigationSeq()) return false
    if (pwStatus === 'connection-error') {
      showConnectionError(retry, seq)
      return false
    }
    if (pwStatus?.changeRequired) {
      return { path: '/password-expired', query: { returnUrl: to.fullPath } }
    }
  }

  if (to.path === '/social-identities' && store.profile?.authSource === 'ldap') {
    return '/member'
  }

  return true
})

// 表單回饋（錯誤、註冊結果）是跨頁共用的 Store 狀態，換頁時清掉，避免登入頁的錯誤殘留到註冊頁。
router.afterEach((_to, _from, failure) => {
  if (isNavigationFailure(failure, NavigationFailureType.duplicated)) {
    clearConnectionError()
  }
  useAuthStore().clearFeedback()
})

setupChunkRecovery(router)

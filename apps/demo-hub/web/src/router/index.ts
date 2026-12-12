import { createRouter, createWebHistory } from 'vue-router'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', component: () => import('@/views/HubView.vue') },
    { path: '/sites/:slug', component: () => import('@/views/SiteDemoView.vue') },
  ],
})

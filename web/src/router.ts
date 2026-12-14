import { createRouter, createWebHistory } from 'vue-router'
import { BASE } from '@/utils/base'
import HomeView from '@/views/HomeView.vue'
import { useAuthStore } from '@/stores/auth'

export const router = createRouter({
  history: createWebHistory(BASE),
  routes: [
    { path: '/', name: 'home', component: HomeView, meta: { title: '首頁' } },
    { path: '/reports/:id', name: 'report', component: () => import('@/views/ReportView.vue'), meta: { title: '報表' } },
    { path: '/data', name: 'data', component: () => import('@/views/DataView.vue'), meta: { title: '探索資料' } },
    { path: '/model', name: 'model', component: () => import('@/views/ModelView.vue'), meta: { title: '資料模型' } },
    { path: '/view/:id', name: 'view', component: () => import('@/views/ViewerView.vue'), meta: { title: '常駐顯示', bare: true } },
    { path: '/settings', name: 'settings', component: () => import('@/views/SettingsView.vue'), meta: { title: '設定', admin: true } },
    { path: '/auth/entra/callback', name: 'entra-callback', component: () => import('@/views/EntraCallbackView.vue'), meta: { title: '登入中', bare: true, public: true } },
    { path: '/login', name: 'login', component: () => import('@/views/LoginView.vue'), meta: { title: '登入', bare: true, public: true } },
    { path: '/:pathMatch(.*)*', redirect: '/' },
  ],
})

// 未登入一律到登入頁；設定頁只有管理員能進
router.beforeEach(async to => {
  const auth = useAuthStore()
  await auth.ensureLoaded()
  if (to.meta.public) return auth.user && to.name === 'login' ? { name: 'home' } : true
  if (!auth.user) return { name: 'login', query: to.fullPath !== '/' ? { redirect: to.fullPath } : {} }
  if (to.meta.admin && !auth.isAdmin) return { name: 'home' }
  return true
})

router.afterEach(to => {
  document.title = `${(to.meta.title as string) ?? ''} · FusionBI`
})

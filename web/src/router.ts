import { tr } from '@/i18n'
import { createRouter, createWebHistory } from 'vue-router'
import { setPageTitle } from '@/utils/brand'
import { BASE } from '@/utils/base'
import HomeView from '@/views/HomeView.vue'
import { useAuthStore } from '@/stores/auth'

export const router = createRouter({
  history: createWebHistory(BASE),
  routes: [
    { path: '/', name: 'home', component: HomeView, meta: { title: tr('首頁') } },
    { path: '/reports/:id', name: 'report', component: () => import('@/views/ReportView.vue'), meta: { title: tr('報表') } },
    { path: '/data', name: 'data', component: () => import('@/views/DataView.vue'), meta: { title: tr('工具') } },
    { path: '/model', name: 'model', component: () => import('@/views/ModelView.vue'), meta: { title: tr('治理') } },
    { path: '/migrations', name: 'migrations', component: () => import('@/views/MigrationView.vue'), meta: { title: tr('轉移報表'), admin: true } },
    { path: '/platform', name: 'platform', component: () => import('@/views/PlatformView.vue'), meta: { title: tr('平台總覽'), admin: true } },
    { path: '/my-data', name: 'mydata', component: () => import('@/views/MyDataView.vue'), meta: { title: tr('個人資料') } },
    { path: '/view/:id', name: 'view', component: () => import('@/views/ViewerView.vue'), meta: { title: tr('常駐顯示'), bare: true, public: true } },
    { path: '/settings', name: 'settings', component: () => import('@/views/SettingsView.vue'), meta: { title: tr('設定'), admin: true } },
    { path: '/access', name: 'access', component: () => import('@/views/AccessView.vue'), meta: { title: tr('角色與權限'), accessAdmin: true } },
    // 其他系統的 iframe 嵌入（用短效 token 換嵌入連線，不需要登入 FusionBI）
    { path: '/embed/:id', name: 'embed', component: () => import('@/views/EmbedView.vue'), meta: { title: tr('報表'), bare: true, public: true } },
    { path: '/auth/entra/callback', name: 'entra-callback', component: () => import('@/views/EntraCallbackView.vue'), meta: { title: tr('登入中'), bare: true, public: true } },
    // 系統管理員的帳號密碼登入（設定了單一登入也一定進得來；可以加入書籤）
    { path: '/admin-login', redirect: { name: 'login', query: { local: '1' } } },
    { path: '/login', name: 'login', component: () => import('@/views/LoginView.vue'), meta: { title: tr('登入'), bare: true, public: true } },
    { path: '/:pathMatch(.*)*', redirect: '/' },
  ],
})

// 未登入一律到登入頁；設定頁只有管理員能進
router.beforeEach(async to => {
  const auth = useAuthStore()
  await auth.ensureLoaded()
  if (to.meta.public) return auth.user && to.name === 'login' ? { name: 'home' } : true
  if (!auth.user) {
    // 公司內部登入 + 「直接轉到單一登入」：不顯示登入頁，直接轉過去（有 cookie 就直接登入，沒有就到公司登入頁）
    if (auth.autoCompanySso) {
      auth.startCompanySso(to.fullPath)
      return false
    }
    return { name: 'login', query: to.fullPath !== '/' ? { redirect: to.fullPath } : {} }
  }
  if (to.meta.admin && !auth.isAdmin) return { name: 'home' }
  if (to.meta.accessAdmin && !auth.canManageAccess) return { name: 'home' }
  return true
})

router.afterEach(to => {
  setPageTitle((to.meta.title as string) ?? '')
})

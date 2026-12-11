import { createRouter, createWebHistory } from 'vue-router'
import HomeView from '@/views/HomeView.vue'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', name: 'home', component: HomeView, meta: { title: '首頁' } },
    { path: '/reports/:id', name: 'report', component: () => import('@/views/ReportView.vue'), meta: { title: '報表' } },
    { path: '/data', name: 'data', component: () => import('@/views/DataView.vue'), meta: { title: '資料' } },
    { path: '/model', name: 'model', component: () => import('@/views/ModelView.vue'), meta: { title: '模型' } },
    { path: '/view/:id', name: 'view', component: () => import('@/views/ViewerView.vue'), meta: { title: '常駐顯示', bare: true } },
    { path: '/settings', name: 'settings', component: () => import('@/views/SettingsView.vue'), meta: { title: '設定' } },
    { path: '/:pathMatch(.*)*', redirect: '/' },
  ],
})

router.afterEach(to => {
  document.title = `${(to.meta.title as string) ?? ''} · FusionBI`
})

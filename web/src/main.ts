import { createApp } from 'vue'
import { createPinia } from 'pinia'
import App from './App.vue'
import { router } from './router'
import './styles/global.css'
import { initUiScale } from './utils/uiScale'

// 寬螢幕自動放大介面（使用者可在右上角選單調整）
initUiScale()

createApp(App).use(createPinia()).use(router).mount('#app')

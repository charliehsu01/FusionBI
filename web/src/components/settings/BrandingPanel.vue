<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, h, onMounted, ref, type FunctionalComponent } from 'vue'
import Icon from '@/components/common/Icon.vue'
import BrandLogo from '@/components/common/BrandLogo.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { applyBrand, BRAND_PRESETS, type Branding } from '@/utils/brand'
import MockBrowser from './MockBrowser.vue'
import { useAuthStore } from '@/stores/auth'
import { absoluteUrl } from '@/utils/base'

/** 「設定 → 品牌」：網站名稱與圖示，存檔後全站立即生效（登入頁、標題列、瀏覽器分頁、常駐畫面）。 */
const app = useAppStore()
const loaded = ref(false)
const saving = ref(false)
const name = ref('FusionBI')
const icon = ref('bars')
/** 已存的 logo 版本（有上傳過 logo 時才有） */
const savedLogo = ref<string | null>(null)
/** 這次新選的圖（data URL，還沒存檔） */
const pendingLogo = ref<string | null>(null)
const fileInput = ref<HTMLInputElement>()
const auth = useAuthStore()

const MAX_BYTES = 200 * 1024
const ACCEPT = 'image/png,image/jpeg,image/webp,image/svg+xml'

onMounted(async () => {
  try {
    const b = (await api.settings()).branding
    name.value = b?.name || 'FusionBI'
    icon.value = b?.icon || 'bars'
    savedLogo.value = b?.customLogo ? b.logoVersion ?? 'saved' : null
  } catch (e) {
    app.notify('error', tr('讀取品牌設定失敗：') + errorMessage(e), 8000)
  } finally {
    loaded.value = true
  }
})

const hasLogo = computed(() => !!pendingLogo.value || !!savedLogo.value)
/** 預覽用：還沒存檔的圖用 data URL 直接顯示 */
const preview = computed<Branding>(() => ({ name: name.value.trim() || 'FusionBI', icon: icon.value, logoVersion: savedLogo.value }))
const pendingSrc = computed(() => (icon.value === 'custom' ? pendingLogo.value : null))

/** 預覽裡的 logo：還沒存檔的圖直接顯示 data URL，其他用 BrandLogo */
const PvLogo: FunctionalComponent<{ size: number }> = (p) =>
  pendingSrc.value
    ? h('img', { src: pendingSrc.value, width: p.size, height: p.size, alt: '', style: 'object-fit:contain' })
    : h(BrandLogo, { size: p.size, value: preview.value })

// ---- 模擬瀏覽器：切換「首頁 / 登入頁」看實際套用的樣子 ----
const scene = ref<'home' | 'login'>('home')
const SCENES = [
  { id: 'home' as const, label: tr('首頁') },
  { id: 'login' as const, label: tr('登入頁') },
]
const tabTitle = computed(() =>
  scene.value === 'login' ? tr('登入 · {0}', preview.value.name) : tr('首頁 · {0}', preview.value.name))
const address = computed(() => {
  const url = absoluteUrl(scene.value === 'login' ? 'login' : '')
  return url.replace(/^https?:\/\//, '')
})
const me = computed(() => auth.user?.displayName || auth.user?.username || 'admin')

function pickFile() {
  fileInput.value?.click()
}

function onFile(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  if (!ACCEPT.split(',').includes(file.type)) return app.notify('error', tr('logo 只支援 PNG、JPEG、WebP、SVG 圖片。'), 6000)
  if (file.size > MAX_BYTES) return app.notify('error', tr('圖片太大（{0} KB），請用 200 KB 以下的圖片。', Math.round(file.size / 1024)), 6000)
  const reader = new FileReader()
  reader.onload = () => {
    pendingLogo.value = String(reader.result)
    icon.value = 'custom'
  }
  reader.readAsDataURL(file)
}

async function save() {
  if (!name.value.trim()) return app.notify('error', tr('請輸入網站名稱。'))
  if (icon.value === 'custom' && !hasLogo.value) return app.notify('error', tr('請先上傳 logo，或選一個內建圖示。'))
  saving.value = true
  try {
    const r = await api.saveBranding({ name: name.value.trim(), icon: icon.value, customLogo: pendingLogo.value ?? '' })
    pendingLogo.value = null
    savedLogo.value = r.customLogo ? r.logoVersion ?? 'saved' : null
    name.value = r.name
    icon.value = r.icon
    applyBrand({ name: r.name, icon: r.icon, logoVersion: r.icon === 'custom' ? r.logoVersion : null, hasCustomLogo: !!r.customLogo })
    app.notify('success', tr('已更新網站名稱與圖示'))
  } catch (e) {
    app.notify('error', tr('儲存失敗：') + errorMessage(e), 8000)
  } finally {
    saving.value = false
  }
}

async function removeLogo() {
  if (!savedLogo.value) {
    pendingLogo.value = null
    if (icon.value === 'custom') icon.value = 'bars'
    return
  }
  try {
    const r = await api.removeBrandingLogo()
    savedLogo.value = null
    pendingLogo.value = null
    icon.value = r.icon
    applyBrand({ name: r.name, icon: r.icon, logoVersion: null, hasCustomLogo: false })
    app.notify('success', tr('已刪除上傳的 logo'))
  } catch (e) {
    app.notify('error', tr('刪除失敗：') + errorMessage(e), 8000)
  }
}
</script>

<template>
  <section v-if="loaded" class="narrow">
    <h2>{{ tr('品牌') }}</h2>
    <p class="muted">{{ tr('換成公司自己的網站名稱與圖示。存檔後立即生效：登入頁、上方標題列、瀏覽器分頁與常駐畫面都會跟著換。') }}</p>

    <label class="field">
      <span>{{ tr('網站名稱') }}</span>
      <input v-model="name" maxlength="40" placeholder="FusionBI" />
      <small class="muted">{{ tr('最多 40 個字，例如「營運數據平台」「ACME BI」') }}</small>
    </label>

    <h3>{{ tr('圖示') }}</h3>
    <div class="grid">
      <button v-for="p in BRAND_PRESETS" :key="p.id" class="opt" :class="{ on: icon === p.id }" @click="icon = p.id">
        <BrandLogo :size="40" :value="{ name, icon: p.id }" />
        <b>{{ p.label }}</b><small>{{ p.desc }}</small>
        <Icon v-if="icon === p.id" name="check" :size="14" class="tick" />
      </button>
      <button class="opt" :class="{ on: icon === 'custom' }" @click="hasLogo ? (icon = 'custom') : pickFile()">
        <img v-if="pendingLogo" :src="pendingLogo" width="40" height="40" alt="" class="up" />
        <BrandLogo v-else-if="savedLogo" :size="40" :value="{ name, icon: 'custom', logoVersion: savedLogo }" />
        <span v-else class="up empty"><Icon name="upload" :size="18" /></span>
        <b>{{ tr('上傳 logo') }}</b><small>{{ hasLogo ? tr('使用上傳的圖') : tr('PNG / SVG，200 KB 以下') }}</small>
        <Icon v-if="icon === 'custom'" name="check" :size="14" class="tick" />
      </button>
    </div>
    <div class="row">
      <button class="btn sm" @click="pickFile"><Icon name="upload" :size="12" /> {{ hasLogo ? tr('換一張圖') : tr('上傳 logo') }}</button>
      <button v-if="hasLogo" class="btn sm" @click="removeLogo"><Icon name="trash" :size="12" /> {{ tr('刪除上傳的 logo') }}</button>
      <span class="muted small">{{ tr('建議用正方形、透明背景的圖；會縮成約 18–26 像素顯示') }}</span>
      <input ref="fileInput" type="file" :accept="ACCEPT" hidden @change="onFile" />
    </div>


    <div class="pv-head">
      <h3>{{ tr('預覽') }}</h3>
      <div class="seg" role="tablist">
        <button v-for="s in SCENES" :key="s.id" role="tab" :aria-selected="scene === s.id" :class="{ on: scene === s.id }" @click="scene = s.id">{{ s.label }}</button>
      </div>
    </div>
    <MockBrowser :tab-title="tabTitle" :address="address">
      <template #icon><PvLogo :size="13" /></template>
        <!-- 首頁：上方標題列 + 首頁內容 -->
        <template v-if="scene === 'home'">
          <div class="app-bar">
            <span class="ab-brand"><PvLogo :size="16" /><b>{{ preview.name }}</b></span>
            <span class="ab-nav"><i>{{ tr('首頁') }}</i><i>{{ tr('報表') }}</i><i>{{ tr('資料') }}</i></span>
            <span class="ab-me">{{ me.slice(0, 1).toUpperCase() }}</span>
          </div>
          <div class="home">
            <p class="hi">{{ tr('把散在各處的資料，變成一份') }}{{ tr('看得懂的報表') }}</p>
            <div class="cards">
              <div v-for="n in 3" :key="n" class="rc"><div class="thumb"><i :style="{ height: 30 + n * 14 + '%' }" /><i :style="{ height: 70 - n * 8 + '%' }" /><i :style="{ height: 45 + n * 6 + '%' }" /></div><span /></div>
            </div>
          </div>
        </template>

        <!-- 登入頁 -->
        <div v-else-if="scene === 'login'" class="login">
          <div class="lcard">
            <div class="l-brand"><PvLogo :size="22" /><b>{{ preview.name }}</b></div>
            <strong>{{ tr('登入') }}</strong>
            <span class="l-in" /><span class="l-in" />
            <span class="l-btn">{{ tr('登入') }}</span>
          </div>
        </div>
    </MockBrowser>

    <div class="foot">
      <button class="btn primary" :disabled="saving" @click="save">{{ saving ? tr('儲存中…') : tr('儲存') }}</button>
    </div>
  </section>
</template>

<style scoped>
.narrow { max-width: 820px; }
.narrow > p { line-height: 1.7; }
h3 { font-size: 15px; margin: 22px 0 8px; }
.field { display: flex; flex-direction: column; gap: 4px; max-width: 420px; }
.field > span { font-size: 13px; font-weight: 600; }
.field input { padding: 6px 8px; border: 1px solid var(--line); font-size: 14px; }
.grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(118px, 1fr)); gap: 8px; }
.opt { position: relative; display: flex; flex-direction: column; align-items: center; gap: 4px; padding: 14px 8px 10px; background: #fff; border: 1px solid var(--line); cursor: pointer; }
.opt:hover { border-color: #C8C6C4; }
.opt.on { border-color: #0F6CBD; box-shadow: 0 0 0 1px #0F6CBD inset; }
.opt b { font-size: 13px; margin-top: 4px; }
.opt small { font-size: 12px; color: var(--fg-3); text-align: center; }
.tick { position: absolute; top: 6px; right: 6px; color: #0F6CBD; }
.up { width: 40px; height: 40px; object-fit: contain; }
.up.empty { display: flex; align-items: center; justify-content: center; border: 1px dashed #C8C6C4; color: var(--fg-3); }
.row { display: flex; align-items: center; gap: 8px; margin-top: 10px; flex-wrap: wrap; }

/* ---- 模擬瀏覽器 ---- */
.pv-head { display: flex; align-items: center; gap: 12px; margin: 22px 0 8px; }
.pv-head h3 { margin: 0; }
.seg { display: inline-flex; border: 1px solid var(--line); }
.seg button { border: none; background: #fff; padding: 3px 12px; font: inherit; font-size: 12.5px; cursor: pointer; color: var(--fg-2); }
.seg button + button { border-left: 1px solid var(--line); }
.seg button.on { background: #252423; color: #fff; }
.seg button:focus-visible { outline: 2px solid #0F6CBD; outline-offset: -2px; }
.app-bar { height: 34px; background: #252423; color: #fff; display: flex; align-items: center; gap: 18px; padding: 0 12px; font-size: 12.5px; }
.ab-brand { display: flex; align-items: center; gap: 7px; }
.ab-nav { display: flex; gap: 14px; flex: 1; color: #C8C6C4; }
.ab-nav i { font-style: normal; }
.ab-nav i:first-child { color: #fff; box-shadow: 0 2px 0 #F2C811; }
.ab-me { width: 22px; height: 22px; border-radius: 50%; background: #605E5C; display: flex; align-items: center; justify-content: center; font-size: 11px; }
.home { padding: 18px 22px; }
.hi { margin: 0 0 14px; font-size: 16px; font-weight: 600; color: var(--fg); }
.cards { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; }
.rc { background: #fff; border: 1px solid var(--line); padding: 8px; }
.rc span { display: block; height: 8px; width: 60%; background: #E1DFDD; margin-top: 8px; }
.thumb { height: 110px; display: flex; align-items: flex-end; gap: 10%; padding: 0 12%; background: #FAF9F8; }
.thumb i { flex: 1; background: #118DFF; }
.thumb i:nth-child(2) { background: #12239E; }
.thumb i:nth-child(3) { background: #E66C37; }
.login { height: 100%; display: flex; align-items: center; justify-content: center; }
.lcard { width: 230px; background: #fff; border: 1px solid var(--line); border-top: 3px solid #F2C811; padding: 16px 18px; display: flex; flex-direction: column; gap: 8px; box-shadow: 0 6px 20px rgba(0, 0, 0, 0.08); }
.l-brand { display: flex; align-items: center; gap: 8px; font-size: 14px; }
.lcard strong { font-size: 13px; margin-top: 4px; }
.l-in { height: 22px; border: 1px solid #C8C6C4; }
.l-btn { height: 24px; background: #0F6CBD; color: #fff; font-size: 12px; display: flex; align-items: center; justify-content: center; margin-top: 4px; }
@media (max-width: 640px) {
  .cards { grid-template-columns: repeat(2, 1fr); }
  .cards .rc:nth-child(3) { display: none; }
}
@media (prefers-reduced-motion: no-preference) {
  .seg button { transition: background 0.12s, color 0.12s; }
}
.foot { margin-top: 24px; }
</style>

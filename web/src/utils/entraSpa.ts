import { tr } from '@/i18n'
import { api } from '@/api/client'
import type { UserInfo } from '@/api/types'

/**
 * Entra ID 登入（SPA 模式）：瀏覽器用授權碼 + PKCE 向 Microsoft 換取 ID token，
 * 再交給 FusionBI 後端驗證（簽章、對象、有效期限、nonce）後發登入 cookie。不需要用戶端密碼。
 *
 * 安全重點：
 * - state / nonce 由後端產生，nonce 存在 HttpOnly cookie，後端驗證 ID token 時比對，避免重放。
 * - PKCE verifier 只存在這個分頁的 sessionStorage，換完 token 立刻刪除。
 * - 換到的 token 不會存起來；登入後一律用後端的 HttpOnly cookie。
 */
const KEY = 'fusionbi.entra.spa'

interface Pending {
  verifier: string
  state: string
  tokenEndpoint: string
  clientId: string
  redirectUri: string
  returnUrl: string
}

function base64Url(bytes: Uint8Array) {
  let s = ''
  bytes.forEach(b => (s += String.fromCharCode(b)))
  return btoa(s).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

function randomString(bytes = 48) {
  return base64Url(crypto.getRandomValues(new Uint8Array(bytes)))
}

/** 按下「使用 Microsoft 帳號登入」：向後端取得設定，轉到 Microsoft 登入頁 */
export async function startSpaLogin(returnUrl: string) {
  if (!window.crypto?.subtle) {
    throw new Error(tr('瀏覽器只允許在 HTTPS（或 localhost）網址使用 Microsoft 登入，請改用 https:// 開啟 FusionBI。'))
  }
  const cfg = await api.entraSpaStart()
  const verifier = randomString(48)
  const challenge = base64Url(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))))

  const pending: Pending = {
    verifier, state: cfg.state, tokenEndpoint: cfg.tokenEndpoint, clientId: cfg.clientId,
    redirectUri: cfg.redirectUri, returnUrl: returnUrl.startsWith('/') && !returnUrl.startsWith('//') ? returnUrl : '/',
  }
  sessionStorage.setItem(KEY, JSON.stringify(pending))

  const params = new URLSearchParams({
    client_id: cfg.clientId,
    response_type: 'code',
    redirect_uri: cfg.redirectUri,
    response_mode: 'query',
    scope: 'openid profile email',
    state: cfg.state,
    nonce: cfg.nonce,
    code_challenge: challenge,
    code_challenge_method: 'S256',
    prompt: 'select_account',
  })
  window.location.href = `${cfg.authorizationEndpoint}${cfg.authorizationEndpoint.includes('?') ? '&' : '?'}${params}`
}

/** Microsoft 轉回 /auth/entra/callback：換 ID token、交給後端驗證並登入 */
export async function completeSpaLogin(query: URLSearchParams): Promise<{ user: UserInfo; returnUrl: string }> {
  const raw = sessionStorage.getItem(KEY)
  sessionStorage.removeItem(KEY)

  const error = query.get('error')
  if (error) {
    throw new Error(error === 'access_denied' ? tr('已取消 Microsoft 登入。') : tr('Microsoft 登入失敗：{0}', (query.get('error_description') ?? error).split('\n')[0]))
  }
  if (!raw) throw new Error(tr('找不到這次登入的資訊（可能在不同分頁完成登入），請重新按一次 Microsoft 登入。'))
  const p = JSON.parse(raw) as Pending
  if (query.get('state') !== p.state) throw new Error(tr('登入驗證資訊不符，請重新按一次 Microsoft 登入。'))

  let res: Response
  try {
    res = await fetch(p.tokenEndpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({
        client_id: p.clientId,
        grant_type: 'authorization_code',
        code: query.get('code') ?? '',
        redirect_uri: p.redirectUri,
        code_verifier: p.verifier,
        scope: 'openid profile email',
      }),
    })
  } catch {
    throw new Error(tr('連不到 Microsoft 登入服務。請確認 Azure 上這個回傳網址登記在「單一頁面應用程式（SPA）」平台下。'))
  }
  const json = await res.json().catch(() => ({}))
  if (!res.ok || !json.id_token) {
    const desc = String(json.error_description ?? json.error ?? `HTTP ${res.status}`).split('\n')[0]
    throw new Error(tr('Microsoft 拒絕了這次登入：{0}', desc))
  }

  const user = await api.entraSpaComplete(json.id_token, p.state)
  return { user, returnUrl: p.returnUrl }
}

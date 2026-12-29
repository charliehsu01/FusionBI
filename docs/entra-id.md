# 設定 Microsoft Entra ID（Azure AD）登入

啟用後，登入頁會多一個「使用 Microsoft 帳號登入」按鈕，**一般員工**用公司的 Microsoft 365 帳號就能登入 FusionBI。

用 Microsoft 登入建立的帳號被設成系統管理員後，**也可以繼續用 Microsoft 帳號登入**。本機建立的系統管理員帳號不會自動和 Microsoft 帳號綁定（避免名稱相同就拿到管理權限）。系統會保留至少一位有本機密碼的管理員，Entra ID 設定有誤時仍能從 `/admin-login` 用帳號密碼登入修正。

FusionBI 使用 OpenID Connect 授權碼流程 + PKCE：密碼只在 Microsoft 的登入頁輸入，FusionBI 拿不到；FusionBI 只取得登入者的姓名、email 與識別碼。

## 兩種登入模式（在「登入方式」頁選擇）

| | **SPA（預設）** | **Web** |
|---|---|---|
| 誰向 Microsoft 換身分 | 瀏覽器（PKCE），換到的 ID token 交給 FusionBI 後端驗證 | FusionBI 後端（PKCE + 用戶端密碼） |
| 需要用戶端密碼 | **不需要** | 需要（最長 2 年要更新） |
| Azure 平台類型 | **單一頁面應用程式（SPA）** | Web |
| 回傳網址 | `…/auth/entra/callback` | `…/api/auth/entra/callback` |
| token 經過瀏覽器 | 會（只用來交給後端，不保存） | 不會 |

兩種模式後端都會驗證 ID token 的簽章、發行者、對象、有效期限與一次性驗證碼（nonce），登入後一律使用後端的 HttpOnly cookie。

## 一、在 Azure 註冊應用程式（需要 Entra ID 管理權限，或請 IT 協助）

Azure 入口網站的選單名稱偶爾會調整，下方以目前常見的名稱為準。

1. 開啟 [Microsoft Entra 系統管理中心](https://entra.microsoft.com)（或 Azure Portal 的「Microsoft Entra ID」）→ **應用程式註冊** → **新增註冊**。
2. 填寫：
   - **名稱**：`FusionBI`
   - **支援的帳戶類型**：**僅此組織目錄中的帳戶**（單一租用戶）
   - **重新導向 URI**：網址填 FusionBI「設定 → 登入方式」（選 Microsoft Entra ID）頁面上第 ① 步顯示的網址，平台依登入模式選擇：
     - SPA 模式：平台選 **單一頁面應用程式（SPA）**，網址例如 `https://bi.contoso.com/auth/entra/callback`
     - Web 模式：平台選 **Web**，網址例如 `https://bi.contoso.com/api/auth/entra/callback`
     （掛在 IIS 虛擬目錄時前面會多一段，例如 `https://intranet.contoso.com/FusionBI/auth/entra/callback`）
3. 按 **註冊**。在 **概觀** 頁記下：
   - **應用程式（用戶端）識別碼**
   - **目錄（租用戶）識別碼**
4. **只有 Web 模式需要**：左側 **憑證及祕密** → **用戶端密碼** → **新增用戶端密碼**，選擇到期時間，按新增後**立刻複製「值」**（不是「祕密識別碼」；離開頁面後就看不到了）。SPA 模式跳過這一步。
5. **API 權限**：預設的 Microsoft Graph `User.Read` 就夠用，不需要額外權限。

> Azure 只接受 `https://` 的重新導向網址（`http://localhost` 例外，可在本機測試）。正式環境請先讓 IIS 站台有 HTTPS 憑證。

## 二、在 FusionBI 設定

1. 用管理員登入 →「設定」→「**登入方式**」，點選「Microsoft Entra ID」。第 ① 步的「回傳網址」一般留空，系統會依目前網址自動產生；經過反向代理、或想固定成正式網域時才自己填。
2. 選擇**登入模式**（預設 SPA），填入 **目錄（租用戶）識別碼**、**應用程式（用戶端）識別碼**；Web 模式另外填 **用戶端密碼**。
3. 按 **測試設定**：會確認租用戶存在、能取得 Microsoft 的登入設定與簽章金鑰。
4. 按 **儲存**，再按上方的 **套用登入方式**（可選擇是否仍允許一般員工用帳號密碼登入）。立即生效，不需重新啟動。
5. 開一個**無痕視窗**，在登入頁按「使用 Microsoft 帳號登入」實際試一次（Azure 上的平台類型、回傳網址、用戶端密碼是否正確，要實際登入才知道）。

用戶端密碼加密後存在後台資料庫（`App_Data/fusionbi.db`），畫面上只顯示遮罩。

## 三、帳號怎麼對應

| 情況 | 結果 |
|---|---|
| 這個 Microsoft 帳號已經登入過 | 直接登入同一個 FusionBI 帳號 |
| 管理員事先在「使用者」頁建立了員工帳號，**帳號名稱就是對方的公司 email**（例如 `amy@contoso.com`） | 第一次登入時自動綁定 |
| 對應到的帳號是**系統管理員** | 拒絕登入，提示改用帳號密碼 |
| 都沒有，且開啟「第一次登入時自動建立帳號」 | 自動建立「一般員工」帳號 |
| 都沒有，且關閉自動建立 | 無法登入，提示請管理員開通 |

其他規則：

- **只允許特定網域**：填 `contoso.com, contoso.com.tw`，其他網域的帳號無法登入。
- **停用帳號**：在「使用者」頁停用後，對方就算 Microsoft 帳號有效也無法登入，已登入的會立即被登出。
- **用 Entra ID 自動建立的帳號沒有本機密碼**，只能用 Microsoft 登入；右上角選單也不會出現「修改密碼」。
- **讓某人成為管理員**：在「使用者」頁先按「重設密碼」幫他設定本機密碼，再把角色改成系統管理員。之後他要用帳號（他的 email）和這組密碼登入，Microsoft 登入按鈕對他無效。
- 想限制只有特定人員能登入，也可以在 Azure 的「企業應用程式 → FusionBI → 內容」開啟「需要指派」，再到「使用者和群組」指派人員。

## 四、常見問題

| 錯誤訊息 | 處理方式 |
|---|---|
| `AADSTS9002327`（只能由跨來源要求兌換） | FusionBI 用 Web 模式，但 Azure 平台登記成 SPA：兩邊模式要一致 |
| 「連不到 Microsoft 登入服務，請確認…SPA 平台」 | FusionBI 用 SPA 模式，但 Azure 平台登記成 Web（瀏覽器被擋）：把回傳網址改登記在「單一頁面應用程式」平台 |
| 瀏覽器只允許在 HTTPS 使用 Microsoft 登入 | SPA 模式需要 https（或 localhost）開啟 FusionBI |
| `AADSTS50011`（redirect URI 不符） | Azure 上登記的重新導向 URI 必須和「登入方式」頁 Entra ID 設定第 ① 步顯示的完全一樣（含 http/https、虛擬目錄、大小寫） |
| `AADSTS7000215`（Invalid client secret） | 填成了「祕密識別碼」而不是「值」，或密碼已過期：到 Azure 重新產生並更新 |
| `AADSTS700016`（找不到應用程式） | 應用程式（用戶端）識別碼或租用戶識別碼填錯 |
| 找不到租用戶的登入設定 | 目錄（租用戶）識別碼填錯，或伺服器連不到 `login.microsoftonline.com`（公司防火牆需放行） |
| 登入逾時或驗證資訊不符 | 登入頁停留太久（超過 10 分鐘），重新按一次登入按鈕即可 |
| 經過反向代理後網址不對 | 在 Entra ID 設定第 ① 步的「回傳網址」填入對外的正式網址，並和 Azure 上登記的一致 |

**Web 模式的用戶端密碼會過期**（最長 2 年）：記得在到期前到 Azure 產生新密碼，並更新到 FusionBI。SPA 模式沒有這個問題。

// 打包成 vendor/fusion-visuals.js（IIFE），給匯出的獨立 HTML 使用：window.FusionVisuals
import { buildComponent, isComponentType } from './index'

;(globalThis as unknown as { FusionVisuals: unknown }).FusionVisuals = { build: buildComponent, supports: isComponentType }

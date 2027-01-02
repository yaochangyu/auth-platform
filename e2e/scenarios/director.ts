import { copyFileSync, mkdirSync } from 'node:fs'
import { join, resolve } from 'node:path'
import type { Page } from '@playwright/test'

export type ScenarioRole = '會員' | '開發者' | '管理員' | '超級管理員' | '員工'

interface HudState {
  scenarioId: string
  role: ScenarioRole
  step: number
  total: number
  label: string
}

const ROLE_COLORS: Record<ScenarioRole, string> = {
  會員: '#2563eb',
  開發者: '#7c3aed',
  管理員: '#d97706',
  超級管理員: '#dc2626',
  員工: '#0d9488',
}

export const SCENARIO_OUTPUT_DIR = resolve(__dirname, '../../artifacts/scenario-videos')

/** 零入侵錄影導演模組：管理頁頂角色／步驟浮標（Director HUD）、停頓節奏、角色切換與影片存檔 */
export class Director {
  private state: HudState

  constructor(
    private readonly page: Page,
    scenarioId: string,
    totalSteps: number,
    initialRole: ScenarioRole = '會員',
  ) {
    this.state = { scenarioId, role: initialRole, step: 0, total: totalSteps, label: '準備開始' }
  }

  async init(): Promise<void> {
    await this.page.exposeFunction('__getScenarioHudState', () => ({
      ...this.state,
      color: ROLE_COLORS[this.state.role],
    }))

    await this.page.addInitScript(() => {
      const render = async () => {
        const get = (window as unknown as { __getScenarioHudState?: () => Promise<HudState & { color: string }> })
          .__getScenarioHudState
        if (!get || !document.body) return
        const s = await get()
        let bar = document.getElementById('scenario-director-hud')
        if (!bar) {
          bar = document.createElement('div')
          bar.id = 'scenario-director-hud'
          bar.style.cssText = [
            'position:fixed',
            'top:0',
            'left:0',
            'right:0',
            'height:36px',
            'z-index:2147483647',
            'pointer-events:none',
            'display:flex',
            'align-items:center',
            'gap:10px',
            'padding:0 14px',
            'background:rgba(15,23,42,0.88)',
            'color:#f8fafc',
            'font:600 13px/1 system-ui,-apple-system,sans-serif',
            'border-bottom:1px solid rgba(255,255,255,0.14)',
          ].join(';')
          document.documentElement.appendChild(bar)
        }
        bar.replaceChildren()
        const badge = document.createElement('span')
        badge.textContent = `${s.scenarioId}｜${s.role}`
        badge.style.cssText = `background:${s.color};color:#fff;padding:3px 8px;border-radius:4px;font-size:12px;`
        const text = document.createElement('span')
        text.textContent = s.step > 0 ? `步驟 ${s.step}/${s.total}：${s.label}` : s.label
        bar.append(badge, text)
      }
      if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', () => void render(), { once: true })
      } else {
        void render()
      }
    })
  }

  async step(step: number, role: ScenarioRole, label: string): Promise<void> {
    this.state = { ...this.state, step, role, label }
    await this.renderCurrent()
  }

  async pause(ms = 1400): Promise<void> {
    await this.page.waitForTimeout(ms)
  }

  async switchRole(role: ScenarioRole, label: string): Promise<void> {
    await this.page.context().clearCookies()
    await this.page.evaluate(() => {
      try {
        localStorage.clear()
        sessionStorage.clear()
      } catch {
        // 空白頁或跨來源時忽略
      }
    })
    this.state = { ...this.state, role, label }
    await this.renderCurrent()
    await this.pause(1200)
  }

  private async renderCurrent(): Promise<void> {
    if (this.page.isClosed()) return
    const payload = { ...this.state, color: ROLE_COLORS[this.state.role] }
    await this.page.evaluate((s) => {
      if (!document.documentElement) return
      let bar = document.getElementById('scenario-director-hud')
      if (!bar) {
        bar = document.createElement('div')
        bar.id = 'scenario-director-hud'
        bar.style.cssText = [
          'position:fixed',
          'top:0',
          'left:0',
          'right:0',
          'height:36px',
          'z-index:2147483647',
          'pointer-events:none',
          'display:flex',
          'align-items:center',
          'gap:10px',
          'padding:0 14px',
          'background:rgba(15,23,42,0.88)',
          'color:#f8fafc',
          'font:600 13px/1 system-ui,-apple-system,sans-serif',
          'border-bottom:1px solid rgba(255,255,255,0.14)',
        ].join(';')
        document.documentElement.appendChild(bar)
      }
      bar.replaceChildren()
      const badge = document.createElement('span')
      badge.textContent = `${s.scenarioId}｜${s.role}`
      badge.style.cssText = `background:${s.color};color:#fff;padding:3px 8px;border-radius:4px;font-size:12px;`
      const text = document.createElement('span')
      text.textContent = s.step > 0 ? `步驟 ${s.step}/${s.total}：${s.label}` : s.label
      bar.append(badge, text)
    }, payload)
  }
}

/** 關閉頁面以刷新 .webm 緩衝並存成固定檔名至 artifacts/scenario-videos/ */
export async function saveScenarioVideo(page: Page, fileName: string, outDir = SCENARIO_OUTPUT_DIR): Promise<string> {
  const video = page.video()
  await page.close()
  if (!video) throw new Error('目前頁面未開啟錄影')
  const srcPath = await video.path()
  mkdirSync(outDir, { recursive: true })
  const destPath = join(outDir, fileName)
  copyFileSync(srcPath, destPath)
  return destPath
}

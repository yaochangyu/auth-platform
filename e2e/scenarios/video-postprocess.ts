import { spawn, spawnSync } from 'node:child_process'
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from 'node:fs'
import { homedir, tmpdir } from 'node:os'
import { join } from 'node:path'

export interface RawCue {
  recordedAt: number
  role: string
  step: number
  total: number
  label: string
  narration: string
}

export interface VideoCue {
  startMs: number
  endMs: number
  role: string
  step: number
  total: number
  label: string
  narration: string
}

export interface PostprocessOptions {
  rawPath: string
  destPath: string
  contentAnchorAt: number
  contentEndAt: number
  cues: RawCue[]
}

interface FfmpegInfo {
  path: string
  hasLibopus: boolean
}

let cachedFfmpeg: FfmpegInfo | null | undefined

function formatVttTime(ms: number): string {
  const clamped = Math.max(0, Math.round(ms))
  const hours = Math.floor(clamped / 3_600_000)
  const minutes = Math.floor((clamped % 3_600_000) / 60_000)
  const seconds = Math.floor((clamped % 60_000) / 1000)
  const millis = clamped % 1000
  return [
    String(hours).padStart(2, '0'),
    String(minutes).padStart(2, '0'),
    `${String(seconds).padStart(2, '0')}.${String(millis).padStart(3, '0')}`,
  ].join(':')
}

/** 將時間軸提示轉換為標準 WebVTT 字幕內容 */
export function buildWebVtt(cues: VideoCue[]): string {
  const lines = ['WEBVTT', '']
  cues.forEach((cue, index) => {
    const caption =
      cue.step > 0 ? `[${cue.role}] 步驟 ${cue.step}/${cue.total}：${cue.label}` : `[${cue.role}] ${cue.label}`
    lines.push(String(index + 1))
    lines.push(`${formatVttTime(cue.startMs)} --> ${formatVttTime(cue.endMs)}`)
    lines.push(caption)
    lines.push('')
  })
  return lines.join('\n')
}

/** 依第一個正式畫面時間點平移並計算每段字幕的起迄時間 */
export function shiftCues(cues: RawCue[], contentAnchorAt: number, trimmedDurationMs: number): VideoCue[] {
  const safeDurationMs = Math.max(1000, trimmedDurationMs)
  const shifted = cues.map((cue) => ({
    ...cue,
    startMs: Math.max(0, cue.recordedAt - contentAnchorAt),
  }))

  return shifted.map((cue, idx) => {
    const nextStart = idx + 1 < shifted.length ? shifted[idx + 1].startMs : safeDurationMs
    const endMs = Math.max(cue.startMs + 800, nextStart)
    return {
      startMs: cue.startMs,
      endMs: Math.min(Math.max(safeDurationMs, cue.startMs + 800), endMs),
      role: cue.role,
      step: cue.step,
      total: cue.total,
      label: cue.label,
      narration: cue.narration,
    }
  })
}

function probeDurationMs(ffmpegPath: string, filePath: string): number | null {
  const res = spawnSync(ffmpegPath, ['-i', filePath], { encoding: 'utf8', timeout: 10_000 })
  const output = `${res.stdout ?? ''}\n${res.stderr ?? ''}`
  const match = /Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)/.exec(output)
  if (!match) return null
  const hours = Number(match[1])
  const minutes = Number(match[2])
  const seconds = Number(match[3])
  return Math.round((hours * 3600 + minutes * 60 + seconds) * 1000)
}

function checkLibopus(ffmpegPath: string): boolean {
  const res = spawnSync(ffmpegPath, ['-encoders'], { encoding: 'utf8', timeout: 10_000 })
  return res.status === 0 && res.stdout.includes('libopus')
}

function resolveFfmpeg(): FfmpegInfo | null {
  if (cachedFfmpeg !== undefined) return cachedFfmpeg

  const envPath = process.env.SCENARIO_FFMPEG_PATH?.trim()
  if (envPath && existsSync(envPath)) {
    cachedFfmpeg = { path: envPath, hasLibopus: checkLibopus(envPath) }
    return cachedFfmpeg
  }

  const systemFfmpeg = spawnSync('which', ['ffmpeg'], { encoding: 'utf8', timeout: 5_000 })
  if (systemFfmpeg.status === 0) {
    const p = systemFfmpeg.stdout.trim()
    if (p && existsSync(p) && checkLibopus(p)) {
      cachedFfmpeg = { path: p, hasLibopus: true }
      return cachedFfmpeg
    }
  }

  // 優先使用 uvx imageio-ffmpeg 提供的完整靜態 ffmpeg（含 libopus 與 libvpx）
  const uvxRes = spawnSync(
    'uvx',
    ['--from', 'imageio-ffmpeg', 'python', '-c', 'import imageio_ffmpeg; print(imageio_ffmpeg.get_ffmpeg_exe())'],
    { encoding: 'utf8', timeout: 30_000 },
  )
  const uvxPath = uvxRes.stdout?.trim()
  if (uvxRes.status === 0 && uvxPath && existsSync(uvxPath)) {
    cachedFfmpeg = { path: uvxPath, hasLibopus: checkLibopus(uvxPath) }
    return cachedFfmpeg
  }

  // 退回 Playwright 內建 ffmpeg-linux（僅支援去空白裁切，不含音訊編碼）
  const pwCache = join(homedir(), '.cache', 'ms-playwright')
  if (existsSync(pwCache)) {
    for (const entry of readdirSync(pwCache)) {
      if (!entry.startsWith('ffmpeg-')) continue
      const candidate = join(pwCache, entry, 'ffmpeg-linux')
      if (existsSync(candidate)) {
        cachedFfmpeg = { path: candidate, hasLibopus: false }
        return cachedFfmpeg
      }
    }
  }

  cachedFfmpeg = null
  return null
}

function synthesizeCueAudio(text: string, outFile: string, voice: string, rate: string): Promise<boolean> {
  return new Promise((resolve) => {
    const child = spawn(
      'uvx',
      ['--from', 'edge-tts', 'edge-tts', '--voice', voice, `--rate=${rate}`, '--text', text, '--write-media', outFile],
      { stdio: 'ignore' },
    )
    const timer = setTimeout(() => {
      child.kill('SIGKILL')
      resolve(false)
    }, 20_000)
    child.on('exit', (code) => {
      clearTimeout(timer)
      resolve(code === 0 && existsSync(outFile))
    })
    child.on('error', () => {
      clearTimeout(timer)
      resolve(false)
    })
  })
}

async function synthesizeAllCues(
  cues: VideoCue[],
  tempDir: string,
): Promise<Array<{ startMs: number; file: string }>> {
  if (process.env.SCENARIO_TTS_ENABLED === '0' || cues.length === 0) return []
  const voice = process.env.SCENARIO_TTS_VOICE || 'zh-TW-HsiaoChenNeural'
  const rate = process.env.SCENARIO_TTS_RATE || '+18%'

  const results: Array<{ startMs: number; file: string } | null> = new Array(cues.length).fill(null)
  let nextIdx = 0
  const workers = Array.from({ length: Math.min(3, cues.length) }, async () => {
    while (nextIdx < cues.length) {
      const idx = nextIdx++
      const cue = cues[idx]
      const outFile = join(tempDir, `cue-${idx}.mp3`)
      const ok = await synthesizeCueAudio(cue.narration, outFile, voice, rate)
      if (ok) results[idx] = { startMs: cue.startMs, file: outFile }
    }
  })
  await Promise.all(workers)
  return results.filter((r): r is { startMs: number; file: string } => r !== null)
}

/** 執行片頭去空白、產出 .vtt 字幕檔，並視環境混入 TTS 繁中旁白 */
export async function postprocessScenarioVideo(opts: PostprocessOptions): Promise<void> {
  const { rawPath, destPath, contentAnchorAt, contentEndAt, cues } = opts
  const contentDurationMs = Math.max(1000, contentEndAt - contentAnchorAt)

  const ffmpeg = resolveFfmpeg()
  const rawDurationMs = ffmpeg ? probeDurationMs(ffmpeg.path, rawPath) : null
  const trimStartMs = rawDurationMs !== null ? Math.max(0, rawDurationMs - contentDurationMs) : 0
  const finalDurationMs = rawDurationMs !== null ? Math.max(1000, rawDurationMs - trimStartMs) : contentDurationMs

  const shiftedCues = shiftCues(cues, contentAnchorAt, finalDurationMs)

  // 1. 產出 WebVTT 字幕檔（與 .webm 同名）
  const vttPath = destPath.replace(/\.webm$/i, '.vtt')
  writeFileSync(vttPath, buildWebVtt(shiftedCues), 'utf8')

  if (!ffmpeg) {
    copyFileSync(rawPath, destPath)
    return
  }

  const trimSec = Math.max(0, trimStartMs / 1000).toFixed(3)
  const tempDir = mkdtempSync(join(tmpdir(), 'scenario-media-'))

  try {
    const audioClips = ffmpeg.hasLibopus ? await synthesizeAllCues(shiftedCues, tempDir) : []

    if (audioClips.length > 0) {
      const args = ['-y', '-ss', trimSec, '-i', rawPath]
      for (const clip of audioClips) {
        args.push('-i', clip.file)
      }

      const delays = audioClips.map(
        (clip, idx) => `[${idx + 1}:a]adelay=${Math.round(clip.startMs)}|${Math.round(clip.startMs)}[a${idx}]`,
      )
      const mixInputs = audioClips.map((_, idx) => `[a${idx}]`).join('')
      const filterComplex =
        audioClips.length === 1
          ? `${delays[0]};[a0]apad[aout]`
          : `${delays.join(';')};${mixInputs}amix=inputs=${audioClips.length}:normalize=0,apad[aout]`

      args.push(
        '-filter_complex',
        filterComplex,
        '-map',
        '0:v:0',
        '-map',
        '[aout]',
        '-c:v',
        'libvpx',
        '-deadline',
        'realtime',
        '-cpu-used',
        '4',
        '-crf',
        '24',
        '-b:v',
        '600k',
        '-c:a',
        'libopus',
        '-b:a',
        '64k',
        '-shortest',
        destPath,
      )

      const res = spawnSync(ffmpeg.path, args, { encoding: 'utf8', timeout: 120_000 })
      if (res.status === 0 && existsSync(destPath)) return
    }

    // 降級：無 TTS 或混音失敗時，仍裁掉片頭空白畫面
    const trimArgs = ffmpeg.hasLibopus
      ? ['-y', '-ss', trimSec, '-i', rawPath, '-c:v', 'libvpx', '-deadline', 'realtime', '-cpu-used', '4', '-crf', '24', '-b:v', '600k', '-an', destPath]
      : ['-y', '-ss', trimSec, '-i', rawPath, '-c:v', 'copy', destPath]
    const trimRes = spawnSync(ffmpeg.path, trimArgs, { encoding: 'utf8', timeout: 120_000 })
    if (trimRes.status !== 0 || !existsSync(destPath)) {
      copyFileSync(rawPath, destPath)
    }
  } finally {
    rmSync(tempDir, { recursive: true, force: true })
  }
}

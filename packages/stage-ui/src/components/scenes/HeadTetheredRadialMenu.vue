<script setup lang="ts">
import { isStageTamagotchi } from '@proj-airi/stage-shared'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { toast } from 'vue-sonner'

import { useSettings } from '../../stores/settings'
import { usePositioningStore } from '../../stores/settings/positioning'

export interface HeadPoseData {
  screenX: number
  screenY: number
  yaw: number
  pitch: number
  roll: number
  modelHeightPx: number
}

interface RadialWedgeDef {
  id: 'size' | 'framing' | 'align' | 'mode' | 'layers' | 'hide' | 'monitor'
  icon: string
  label: string
  color: string
}

interface FramingPresetDef {
  id: 'full' | 'bust' | 'face'
  label: string
  sub: string
  icon: string
  scale: number
  y: number
}

interface ModeSliceDef {
  id: 'tactileMode' | 'orbitMode' | 'dragMode' | 'positionMode'
  label: string
  sub: string
  icon: string
  action: 'viewport-tactile' | 'viewport-orbit' | 'viewport-drag' | 'viewport-positioning'
  active: boolean
}

interface SizePresetDef {
  id: 'mini' | 'medium' | 'large' | 'full'
  label: string
  sub: string
  icon: string
}

interface AlignSliceDef {
  id: string
  icon: string
  label: string
}

interface RadialMenuDisplayBounds {
  x?: number
  y?: number
  width?: number
  height?: number
}
interface RadialMenuDisplay {
  bounds?: RadialMenuDisplayBounds
  size?: RadialMenuDisplayBounds
  isPrimary?: boolean
}

const props = withDefaults(defineProps<{
  open?: boolean
  sceneRef?: { getHeadPose?: () => HeadPoseData | null | undefined } | null
  stageModelRenderer?: string
  showBackground?: boolean
  showModel?: boolean
  monitorCount?: number
  activeMonitor?: number
  displays?: RadialMenuDisplay[]
}>(), {
  open: false,
  stageModelRenderer: 'vrm',
  showBackground: true,
  showModel: true,
  monitorCount: 1,
  activeMonitor: 1,
  displays: () => [],
})

const emit = defineEmits<{
  (e: 'update:open', val: boolean): void
  (e: 'update:showBackground', val: boolean): void
  (e: 'update:showModel', val: boolean): void
  (e: 'applyPreset', preset: 'mini' | 'medium' | 'large' | 'full'): void
  (e: 'applyAlignment', alignment: string): void
  (e: 'applyFraming', preset: 'full' | 'bust' | 'face'): void
  (e: 'hideStage'): void
  (e: 'selectMonitor', monitorId: number): void
}>()

const isOpen = ref(false)
const subMenuMode = ref<'none' | 'size' | 'framing' | 'align' | 'mode' | 'layers' | 'monitor'>('none')
const hoveredIndex = ref<number | null>(null)
const mouseRelX = ref(0)
const mouseRelY = ref(0)

const menuCenter = ref<{ x: number, y: number }>({ x: 150, y: 150 })
const containerBounds = ref<{ width: number, height: number }>({ width: 450, height: 600 })
const stageOverlayRef = ref<HTMLDivElement | null>(null)

const positioningStore = usePositioningStore()
const settingsStore = useSettings()

// Local interaction-mode selection. AIRI synced this through the Control Strip
// (`useSettingsControlStrip().stageMode` + `useControlStripAction().dispatchAction`),
// which this VRM-only fork does not carry; the wheel stays visual-only until a
// fork viewport-mode store exists to re-wire (see the `mode` branch below).
const localStageMode = ref<'tactileMode' | 'orbitMode' | 'dragMode' | 'positionMode'>('tactileMode')

// ── Definitions for Root and Sub-Radial Wheels ────────────────────────────────

// 1. Root Menu: 7 Core Slices (dynamically filtered by platform)
const MAIN_WEDGES: RadialWedgeDef[] = [
  { id: 'size', icon: 'i-solar:maximize-square-2-linear', label: 'Size', color: '#38BDF8' }, // Sky Blue (desktop window only)
  { id: 'framing', icon: 'i-ph:camera', label: 'Shot', color: '#06B6D4' }, // Cyan (camera/model framing)
  { id: 'align', icon: 'i-ph:corners-out', label: 'Snap', color: '#A855F7' }, // Purple
  { id: 'mode', icon: 'i-ph:hand-pointing', label: 'Mode', color: '#10B981' }, // Emerald
  { id: 'layers', icon: 'i-ph:stack', label: 'Layers', color: '#EC4899' }, // Pink
  { id: 'hide', icon: 'i-ph:eye-slash', label: 'Hide', color: '#EF4444' }, // Red
  { id: 'monitor', icon: 'i-ph:desktop', label: 'Monitor', color: '#F59E0B' }, // Amber (multi-display desktop only)
]

const activeMainWedges = computed(() => {
  const isDesktop = isStageTamagotchi()
  return MAIN_WEDGES.filter((w) => {
    // Hide window 'size' preset on web/pocket stage since browser viewports cannot resize OS windows
    if (w.id === 'size' && !isDesktop)
      return false

    // Monitor routing only makes sense on multi-display desktop
    if (w.id === 'monitor') {
      if (!isDesktop)
        return false
      return props.monitorCount > 1 || (props.displays && props.displays.length > 1)
    }

    return true
  })
})

// Framing Presets (Calibrated for VRM: Full Body, Waist Up, Close-Up Face Shot)
const FRAMING_PRESETS: FramingPresetDef[] = [
  { id: 'full', label: 'Full', sub: 'Full Body', icon: 'i-ph:person-simple', scale: 2.5, y: 20 }, // 0° (Top) - pulls camera back & raises model to frame head-to-shoes
  { id: 'bust', label: 'Bust', sub: 'Waist Up', icon: 'i-ph:user', scale: 1.0, y: -15 }, // 120° (Right) - verified perfect
  { id: 'face', label: 'Face', sub: 'Close-Up', icon: 'i-ph:sparkle', scale: 0.7, y: -18 }, // 240° (Left) - tight shoulders-up crop with face centered
]

// 2. Mode Presets: 4 Radial Slices (90° each)
const MODE_SLICES = computed<ModeSliceDef[]>(() => [
  { id: 'tactileMode', label: 'Tactile', sub: 'Interact', icon: 'i-ph:sparkle', action: 'viewport-tactile', active: localStageMode.value === 'tactileMode' }, // 0° (Top)
  { id: 'orbitMode', label: 'Orbit', sub: '3D Rotate', icon: 'i-ph:arrows-clockwise', action: 'viewport-orbit', active: localStageMode.value === 'orbitMode' }, // 90° (Right)
  { id: 'dragMode', label: 'Pan', sub: 'Offset', icon: 'i-ph:hand-palm', action: 'viewport-drag', active: localStageMode.value === 'dragMode' }, // 180° (Bottom)
  { id: 'positionMode', label: 'Move', sub: 'Window Drag', icon: 'i-ph:app-window', action: 'viewport-positioning', active: localStageMode.value === 'positionMode' }, // 270° (Left)
])

// 3. Size Presets: 4 Radial Slices (90° each)
const SIZE_PRESETS: SizePresetDef[] = [
  { id: 'mini', label: 'Mini', sub: '220×315', icon: 'i-solar:minimize-square-3-linear' }, // 0° (Top)
  { id: 'medium', label: 'Med', sub: '450×600', icon: 'i-solar:maximize-square-2-linear' }, // 90° (Right)
  { id: 'large', label: 'Large', sub: '800×1000', icon: 'i-solar:maximize-square-3-linear' }, // 180° (Bottom)
  { id: 'full', label: 'Full', sub: 'Workarea', icon: 'i-solar:screencast-linear' }, // 270° (Left)
]

// 4. Snap / Alignment: 8 Directional Radial Slices (45° each)
const ALIGN_SLICES: AlignSliceDef[] = [
  { id: 'top', icon: 'i-ph:arrow-up', label: 'Top' }, // 0°
  { id: 'top-right', icon: 'i-ph:arrow-up-right', label: 'Top-Right' }, // 45°
  { id: 'right', icon: 'i-ph:arrow-right', label: 'Right' }, // 90°
  { id: 'bottom-right', icon: 'i-ph:arrow-down-right', label: 'Bottom-Right' }, // 135°
  { id: 'bottom', icon: 'i-ph:arrow-down', label: 'Bottom' }, // 180°
  { id: 'bottom-left', icon: 'i-ph:arrow-down-left', label: 'Bottom-Left' }, // 225°
  { id: 'left', icon: 'i-ph:arrow-left', label: 'Left' }, // 270°
  { id: 'top-left', icon: 'i-ph:arrow-up-left', label: 'Top-Left' }, // 315°
]

// 5. Layer Visibility: 2 Radial Slices (180° each)
const LAYER_SLICES = computed(() => [
  {
    id: 'model',
    icon: props.showModel ? 'i-ph:user' : 'i-ph:user-slash',
    label: 'Model',
    status: props.showModel ? 'On' : 'Off',
    active: props.showModel,
  }, // Right Half (90°)
  {
    id: 'background',
    icon: props.showBackground ? 'i-ph:image' : 'i-ph:image-slash',
    label: 'Wallpaper',
    status: props.showBackground ? 'On' : 'Off',
    active: props.showBackground,
  }, // Left Half (270°)
])

// 6. Monitor Presets: N Slices (360° / count)
const MONITOR_SLICES = computed(() => {
  const displays = props.displays || []
  if (displays.length > 0) {
    return displays.map((d: RadialMenuDisplay, i: number) => {
      const w = d.bounds?.width || d.size?.width || 0
      const h = d.bounds?.height || d.size?.height || 0
      const isPortrait = h > w
      const isPrimary = Boolean(d.isPrimary || (d.bounds?.x === 0 && d.bounds?.y === 0))
      const tag = isPrimary ? 'Primary' : isPortrait ? 'Portrait' : 'Landscape'
      return {
        id: i + 1,
        label: `Display ${i + 1}`,
        sub: `${w}×${h} (${tag})`,
        active: props.activeMonitor === i + 1,
      }
    })
  }

  const count = Math.max(1, props.monitorCount)
  return Array.from({ length: count }, (_, i) => ({
    id: i + 1,
    label: `Monitor ${i + 1}`,
    sub: '',
    active: props.activeMonitor === i + 1,
  }))
})

// ── Radii & Layout Math ───────────────────────────────────────────────────────
const INNER_RADIUS = 44
const OUTER_RADIUS = 138
// Midpoint of donut band: (44 + 138) / 2 = 91px (optical vertical center of slice)
const SLICE_MID_RADIUS = 91

// Dynamic scale calculation based on viewport dimensions (e.g. Mini mode 220px)
const menuScale = computed(() => {
  const minDim = Math.min(containerBounds.value.width, containerBounds.value.height)
  const baseOuterDiameter = (OUTER_RADIUS * 2) + 20 // 296px
  if (minDim < baseOuterDiameter) {
    return Math.max(0.62, (minDim - 16) / baseOuterDiameter)
  }
  return 1
})

const currentSliceCount = computed(() => {
  if (subMenuMode.value === 'size')
    return SIZE_PRESETS.length
  if (subMenuMode.value === 'framing')
    return FRAMING_PRESETS.length
  if (subMenuMode.value === 'align')
    return ALIGN_SLICES.length
  if (subMenuMode.value === 'mode')
    return MODE_SLICES.value.length
  if (subMenuMode.value === 'layers')
    return LAYER_SLICES.value.length
  if (subMenuMode.value === 'monitor')
    return MONITOR_SLICES.value.length
  return activeMainWedges.value.length
})

const currentPolarLayouts = computed(() => {
  if (subMenuMode.value === 'layers') {
    // 2 Halves: Right at 90°, Left at 270°
    return computePolarLayout(2, SLICE_MID_RADIUS, 90)
  }
  return computePolarLayout(currentSliceCount.value, SLICE_MID_RADIUS)
})

// Parallax 3D Tilt computation
const parallaxTilt = computed(() => {
  return computeParallaxTilt(mouseRelX.value, mouseRelY.value, OUTER_RADIUS, 12)
})

const menuTransformStyle = computed(() => {
  const { x, y } = menuCenter.value
  const { rotateX, rotateY } = parallaxTilt.value
  const scale = menuScale.value
  return {
    transform: `perspective(600px) translate3d(${x}px, ${y}px, 0) scale(${scale}) rotateX(${rotateX}deg) rotateY(${rotateY}deg)`,
  }
})

// ── Audio Feedback Synthesizer ───────────────────────────────────────────────
let audioCtx: AudioContext | null = null

interface WindowWithWebkitAudio extends Window {
  webkitAudioContext?: typeof AudioContext
}

function playTone(freq: number, durationSec: number, type: OscillatorType = 'sine', gainVal = 0.08) {
  try {
    const AudioCtx = window.AudioContext || (window as WindowWithWebkitAudio).webkitAudioContext
    if (!AudioCtx)
      return
    if (!audioCtx)
      audioCtx = new AudioCtx()
    if (audioCtx.state === 'suspended')
      audioCtx.resume()

    const osc = audioCtx.createOscillator()
    const gain = audioCtx.createGain()
    osc.type = type
    osc.frequency.setValueAtTime(freq, audioCtx.currentTime)
    gain.gain.setValueAtTime(gainVal, audioCtx.currentTime)
    gain.gain.exponentialRampToValueAtTime(0.0001, audioCtx.currentTime + durationSec)

    osc.connect(gain)
    gain.connect(audioCtx.destination)
    osc.start()
    osc.stop(audioCtx.currentTime + durationSec)
  }
  catch {
    // Audio is best-effort
  }
}

function playOpenSound() {
  playTone(420, 0.12, 'triangle', 0.09)
  setTimeout(playTone, 40, 640, 0.15, 'sine', 0.07)
}

function playHoverSound() {
  playTone(520, 0.05, 'sine', 0.035)
}

function playActionSound() {
  playTone(780, 0.1, 'triangle', 0.1)
}

// ── Head Tracking Loop ────────────────────────────────────────────────────────
let rafId: number | null = null

function updateHeadAnchor() {
  if (!isOpen.value)
    return

  const container = stageOverlayRef.value
  if (container) {
    containerBounds.value = {
      width: container.clientWidth || 450,
      height: container.clientHeight || 600,
    }
  }

  const headPose = props.sceneRef?.getHeadPose?.()
  const scale = menuScale.value || 1
  const effectiveOuterRadius = OUTER_RADIUS * scale
  if (headPose && Number.isFinite(headPose.screenX) && Number.isFinite(headPose.screenY)) {
    // Offset below the head (at upper torso/chest)
    const verticalOffset = Math.max(60 * scale, Math.min(160 * scale, (headPose.modelHeightPx || 450) * 0.22))
    const clamped = clampRadialMenuPosition(
      headPose.screenX,
      headPose.screenY,
      containerBounds.value.width,
      containerBounds.value.height,
      effectiveOuterRadius,
      8,
      verticalOffset,
    )
    menuCenter.value = clamped
  }
  else {
    // Fallback: center in container
    menuCenter.value = {
      x: containerBounds.value.width / 2,
      y: containerBounds.value.height / 2,
    }
  }

  rafId = requestAnimationFrame(updateHeadAnchor)
}

function startTracking() {
  if (rafId)
    return
  rafId = requestAnimationFrame(updateHeadAnchor)
}

function stopTracking() {
  if (rafId) {
    cancelAnimationFrame(rafId)
    rafId = null
  }
}

// ── Open / Close Watchers ─────────────────────────────────────────────────────
watch(() => props.open, (val) => {
  if (val !== isOpen.value) {
    isOpen.value = val
    if (val) {
      subMenuMode.value = 'none'
      hoveredIndex.value = null
      playOpenSound()
      startTracking()
    }
    else {
      stopTracking()
    }
  }
}, { immediate: true })

watch(isOpen, (val) => {
  emit('update:open', val)
  if (!val)
    stopTracking()
})

function closeMenu() {
  isOpen.value = false
  subMenuMode.value = 'none'
  hoveredIndex.value = null
}

// ── Pointer Tracking & Hover Handling ─────────────────────────────────────────
function onPointerMove(e: PointerEvent) {
  if (!isOpen.value)
    return

  const scale = menuScale.value || 1
  const relX = (e.clientX - menuCenter.value.x) / scale
  const relY = (e.clientY - menuCenter.value.y) / scale
  mouseRelX.value = relX
  mouseRelY.value = relY

  const idx = getHoveredSliceIndex(relX, relY, currentSliceCount.value, INNER_RADIUS, OUTER_RADIUS)
  if (idx !== hoveredIndex.value) {
    hoveredIndex.value = idx
    if (idx !== null)
      playHoverSound()
  }
}

function handleCenterHubClick() {
  if (subMenuMode.value !== 'none') {
    // In Align mode, clicking center snaps to Center!
    if (subMenuMode.value === 'align') {
      selectAlignment('center')
      return
    }
    // Return to root radial wheel
    subMenuMode.value = 'none'
    hoveredIndex.value = null
    playHoverSound()
  }
  else {
    closeMenu()
  }
}

function onWheelClick() {
  if (hoveredIndex.value !== null) {
    onSliceClick(hoveredIndex.value)
  }
}

// ── Action Dispatcher per Mode ────────────────────────────────────────────────
function onSliceClick(idx: number) {
  playActionSound()

  if (subMenuMode.value === 'none') {
    const wedge = activeMainWedges.value[idx]
    if (!wedge)
      return
    if (wedge.id === 'size') {
      subMenuMode.value = 'size'
      hoveredIndex.value = null
    }
    else if (wedge.id === 'framing') {
      subMenuMode.value = 'framing'
      hoveredIndex.value = null
    }
    else if (wedge.id === 'align') {
      subMenuMode.value = 'align'
      hoveredIndex.value = null
    }
    else if (wedge.id === 'mode') {
      subMenuMode.value = 'mode'
      hoveredIndex.value = null
    }
    else if (wedge.id === 'layers') {
      subMenuMode.value = 'layers'
      hoveredIndex.value = null
    }
    else if (wedge.id === 'hide') {
      emit('hideStage')
      closeMenu()
    }
    else if (wedge.id === 'monitor') {
      if (props.monitorCount > 1) {
        subMenuMode.value = 'monitor'
        hoveredIndex.value = null
      }
      else {
        emit('selectMonitor', 1)
        closeMenu()
      }
    }
  }
  else if (subMenuMode.value === 'size') {
    const preset = SIZE_PRESETS[idx]
    if (preset) {
      emit('applyPreset', preset.id)
      closeMenu()
    }
  }
  else if (subMenuMode.value === 'framing') {
    const preset = FRAMING_PRESETS[idx]
    if (preset) {
      if (props.stageModelRenderer === 'vrm') {
        const modelId = settingsStore.stageModelSelected
        if (modelId) {
          const current = positioningStore.getPosition(modelId)
          positioningStore.setPosition(modelId, {
            ...current,
            x: 0,
            y: preset.y,
            scale: preset.scale,
          })
        }
      }
      else {
        toast.info('Framing presets are currently calibrated for VRM models.')
      }
      emit('applyFraming', preset.id)
      closeMenu()
    }
  }
  else if (subMenuMode.value === 'align') {
    const dir = ALIGN_SLICES[idx]
    if (dir) {
      emit('applyAlignment', dir.id)
      closeMenu()
    }
  }
  else if (subMenuMode.value === 'mode') {
    const slice = MODE_SLICES.value[idx]
    if (slice) {
      // Visual-only until a fork viewport-mode store exists; re-wire to
      // `useControlStripAction().dispatchAction(slice.action)` if ported.
      localStageMode.value = slice.id
      closeMenu()
    }
  }
  else if (subMenuMode.value === 'layers') {
    if (idx === 0) {
      emit('update:showModel', !props.showModel)
    }
    else if (idx === 1) {
      emit('update:showBackground', !props.showBackground)
    }
  }
  else if (subMenuMode.value === 'monitor') {
    emit('selectMonitor', idx + 1)
    closeMenu()
  }
}

function selectAlignment(alignment: string) {
  playActionSound()
  emit('applyAlignment', alignment)
  closeMenu()
}

// Keyboard shortcuts (Escape closes menu, or goes back if in sub-menu)
function onKeyDown(e: KeyboardEvent) {
  if (e.key === 'Escape' && isOpen.value) {
    e.stopPropagation()
    if (subMenuMode.value !== 'none') {
      subMenuMode.value = 'none'
      hoveredIndex.value = null
    }
    else {
      closeMenu()
    }
  }
}

onMounted(() => {
  window.addEventListener('keydown', onKeyDown)
})

onBeforeUnmount(() => {
  stopTracking()
  window.removeEventListener('keydown', onKeyDown)
})

// Path generator for SVG sectors (uses the vendored geometry below)
function getSectorPath(startAngle: number, endAngle: number, innerR = INNER_RADIUS + 2, outerR = OUTER_RADIUS - 2) {
  return describeAnnularSectorLocal(0, 0, innerR, outerR, startAngle, endAngle)
}

// ── Vendored polar/radial geometry ────────────────────────────────────────────
// Inlined from dasilva333/airi `packages/stage-shared/src/utils/radial-geometry.ts`
// (Stage-Mate CircleSelector.cs geometry). This fork's stage-shared does not
// carry that module yet; if a shared port lands, delete this block and restore
// the `@proj-airi/stage-shared` imports above.

interface PolarSliceLayout {
  index: number
  angleDeg: number
  startAngleDeg: number
  endAngleDeg: number
  x: number
  y: number
}

/**
 * Computes polar layout for N radial buttons evenly distributed around a circle.
 * 0 degrees represents 12 o'clock (top), rotating clockwise.
 */
function computePolarLayout(
  count: number,
  radius: number,
  startOffsetDeg = 0,
): PolarSliceLayout[] {
  if (count <= 0)
    return []

  const sliceSpan = 360 / count
  const layouts: PolarSliceLayout[] = []

  for (let i = 0; i < count; i++) {
    const angleDeg = (i * sliceSpan + startOffsetDeg + 360) % 360
    const startAngleDeg = (angleDeg - sliceSpan / 2 + 360) % 360
    const endAngleDeg = (angleDeg + sliceSpan / 2 + 360) % 360

    const rad = (angleDeg * Math.PI) / 180
    const x = radius * Math.sin(rad)
    const y = -radius * Math.cos(rad)

    layouts.push({
      index: i,
      angleDeg,
      startAngleDeg,
      endAngleDeg,
      x,
      y,
    })
  }

  return layouts
}

/**
 * Converts a 2D pointer displacement (deltaX, deltaY from menu center) to the active slice index.
 * Returns null if the pointer is within the inner deadzone or outside the maximum interactive radius.
 */
function getHoveredSliceIndex(
  deltaX: number,
  deltaY: number,
  count: number,
  deadzoneRadius = 24,
  outerRadius = 180,
): number | null {
  if (count <= 0)
    return null

  const distance = Math.hypot(deltaX, deltaY)
  if (distance < deadzoneRadius || distance > outerRadius)
    return null

  // In screen coordinates: +X is right, +Y is down.
  // 12 o'clock is deltaX=0, deltaY<0.
  // atan2(x, -y) gives 0 at 12 o'clock, +PI/2 at 3 o'clock, PI at 6 o'clock, -PI/2 at 9 o'clock.
  const angleRad = Math.atan2(deltaX, -deltaY)
  const angleDeg = ((angleRad * 180) / Math.PI + 360) % 360
  const sliceSpan = 360 / count

  const index = Math.floor((angleDeg + sliceSpan / 2) / sliceSpan) % count
  return index
}

/**
 * Computes 3D parallax tilt angles towards the mouse cursor.
 * Port of Stage-Mate's `tiltTowardsMouse` (CircleSelector.cs:170-178).
 */
function computeParallaxTilt(
  deltaX: number,
  deltaY: number,
  radius: number,
  maxTiltDeg = 14,
): { rotateX: number, rotateY: number } {
  if (radius <= 0)
    return { rotateX: 0, rotateY: 0 }

  const normX = Math.max(-1, Math.min(1, deltaX / radius))
  const normY = Math.max(-1, Math.min(1, deltaY / radius))

  // Hovering top (normY < 0) tilts top backward (rotateX > 0)
  const rotateX = -normY * maxTiltDeg
  const rotateY = normX * maxTiltDeg

  return { rotateX, rotateY }
}

/**
 * Clamps radial menu center coordinates so the circular wheel does not clip beyond stage viewport borders.
 */
function clampRadialMenuPosition(
  headX: number,
  headY: number,
  containerW: number,
  containerH: number,
  menuRadius = 130,
  margin = 16,
  verticalOffset = 120,
): { x: number, y: number } {
  if (containerW <= 0 || containerH <= 0)
    return { x: headX, y: headY }

  const minX = menuRadius + margin
  const maxX = containerW - menuRadius - margin
  const minY = menuRadius + margin
  const maxY = containerH - menuRadius - margin

  const clampedX = Math.max(minX, Math.min(maxX, headX))
  // Places menu below the head anchor (torso/chest level) so the face is not blocked
  const preferredY = headY + verticalOffset
  const clampedY = Math.max(minY, Math.min(maxY, preferredY))

  return { x: clampedX, y: clampedY }
}

function polarToCartesianLocal(cx: number, cy: number, r: number, angleDeg: number): { x: number, y: number } {
  const rad = ((angleDeg - 90) * Math.PI) / 180
  return {
    x: cx + r * Math.cos(rad),
    y: cy + r * Math.sin(rad),
  }
}

/**
 * Generates an SVG path `d` string for an annular (donut) sector between innerR and outerR.
 */
function describeAnnularSectorLocal(
  cx: number,
  cy: number,
  innerR: number,
  outerR: number,
  startAngleDeg: number,
  endAngleDeg: number,
): string {
  let sweep = endAngleDeg - startAngleDeg
  if (sweep < 0)
    sweep += 360
  if (sweep >= 360)
    sweep = 359.999

  const largeArcFlag = sweep > 180 ? 1 : 0

  const startOuter = polarToCartesianLocal(cx, cy, outerR, startAngleDeg)
  const endOuter = polarToCartesianLocal(cx, cy, outerR, startAngleDeg + sweep)
  const startInner = polarToCartesianLocal(cx, cy, innerR, startAngleDeg + sweep)
  const endInner = polarToCartesianLocal(cx, cy, innerR, startAngleDeg)

  return [
    `M ${startOuter.x} ${startOuter.y}`,
    `A ${outerR} ${outerR} 0 ${largeArcFlag} 1 ${endOuter.x} ${endOuter.y}`,
    `L ${startInner.x} ${startInner.y}`,
    `A ${innerR} ${innerR} 0 ${largeArcFlag} 0 ${endInner.x} ${endInner.y}`,
    'Z',
  ].join(' ')
}
</script>

<template>
  <div
    v-if="isOpen"
    ref="stageOverlayRef"
    class="pointer-events-auto absolute inset-0 z-50 select-none overflow-hidden"
    @pointermove="onPointerMove"
    @pointerdown.self="closeMenu"
    @contextmenu.prevent="closeMenu"
  >
    <!-- 3D Parallax Wheel Host Container -->
    <div
      class="radial-menu-root absolute left-0 top-0 origin-center transition-transform duration-75 ease-out"
      :style="menuTransformStyle"
    >
      <!-- Centered Transform Pivot (-150px offset) -->
      <div class="relative h-[300px] w-[300px] -translate-x-1/2 -translate-y-1/2">
        <!-- SVG Background Ring & Wedges -->
        <svg
          class="absolute inset-0 h-full w-full drop-shadow-2xl filter"
          viewBox="-150 -150 300 300"
          @click="onWheelClick"
        >
          <!-- Outer Shadow Glow Disk -->
          <circle
            cx="0"
            cy="0"
            :r="OUTER_RADIUS"
            class="fill-slate-950/80 stroke-white/10 dark:fill-zinc-950/90 dark:stroke-white/10"
            stroke-width="1.5"
          />

          <!-- ── Dynamic Radial Slices ────────────────────────────────────── -->
          <g>
            <path
              v-for="layout in currentPolarLayouts"
              :key="layout.index"
              :d="getSectorPath(layout.startAngleDeg + 0.8, layout.endAngleDeg - 0.8)"
              :class="[
                'cursor-pointer transition-all duration-150',
                hoveredIndex === layout.index
                  ? 'fill-white/20 stroke-white/40'
                  : 'fill-white/5 stroke-white/5 hover:fill-white/15',
              ]"
              stroke-width="1.2"
              @click.stop="onSliceClick(layout.index)"
            />

            <!-- Magnetic Cursor Highlight Arc -->
            <path
              v-if="hoveredIndex !== null && currentPolarLayouts[hoveredIndex]"
              :d="getSectorPath(currentPolarLayouts[hoveredIndex].startAngleDeg + 0.8, currentPolarLayouts[hoveredIndex].endAngleDeg - 0.8)"
              class="cursor-pointer fill-sky-400/30 stroke-sky-300 transition-all duration-100"
              stroke-width="2"
              @click.stop="onSliceClick(hoveredIndex)"
            />
          </g>

          <!-- Inner Boundary Cutout Ring -->
          <circle
            cx="0"
            cy="0"
            :r="INNER_RADIUS"
            class="fill-slate-900/90 stroke-white/15 dark:fill-zinc-900/95"
            stroke-width="1.5"
          />
        </svg>

        <!-- ── LEVEL 1: ROOT RADIAL WHEEL (Clean Floating Wedges) ───────── -->
        <template v-if="subMenuMode === 'none'">
          <div
            v-for="(btn, idx) in activeMainWedges"
            :key="btn.id"
            :class="[
              'pointer-events-none absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2',
              'flex flex-col items-center justify-center select-none',
              'transition-all duration-150',
              hoveredIndex === idx
                ? 'scale-115 text-white drop-shadow-[0_2px_10px_rgba(56,189,248,0.7)]'
                : 'text-neutral-300 opacity-80',
            ]"
            :style="{
              transform: `translate(calc(-50% + ${currentPolarLayouts[idx]?.x || 0}px), calc(-50% + ${currentPolarLayouts[idx]?.y || 0}px)) scale(${hoveredIndex === idx ? 1.15 : 1})`,
            }"
          >
            <div :class="[btn.icon, 'text-2xl']" />
            <span class="mt-1 text-[10px] font-bold tracking-wider uppercase drop-shadow-md">{{ btn.label }}</span>
          </div>
        </template>

        <!-- ── LEVEL 2: SIZE PRESETS RADIAL WHEEL (4 Slices) ──────────────── -->
        <template v-else-if="subMenuMode === 'size'">
          <div
            v-for="(p, idx) in SIZE_PRESETS"
            :key="p.id"
            :class="[
              'pointer-events-none absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2',
              'flex flex-col items-center justify-center select-none',
              'transition-all duration-150',
              hoveredIndex === idx
                ? 'scale-115 text-white drop-shadow-[0_2px_10px_rgba(56,189,248,0.7)]'
                : 'text-neutral-300 opacity-80',
            ]"
            :style="{
              transform: `translate(calc(-50% + ${currentPolarLayouts[idx]?.x || 0}px), calc(-50% + ${currentPolarLayouts[idx]?.y || 0}px)) scale(${hoveredIndex === idx ? 1.15 : 1})`,
            }"
          >
            <div :class="[p.icon, 'text-2xl']" />
            <span class="mt-0.5 text-[11px] font-bold">{{ p.label }}</span>
            <span class="text-[8px] text-neutral-400 font-mono">{{ p.sub }}</span>
          </div>
        </template>

        <!-- ── LEVEL 2: FRAMING PRESETS RADIAL WHEEL (3 Slices) ──────────── -->
        <template v-else-if="subMenuMode === 'framing'">
          <div
            v-for="(f, idx) in FRAMING_PRESETS"
            :key="f.id"
            :class="[
              'pointer-events-none absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2',
              'flex flex-col items-center justify-center select-none',
              'transition-all duration-150',
              hoveredIndex === idx
                ? 'scale-115 text-white drop-shadow-[0_2px_10px_rgba(6,182,212,0.7)]'
                : 'text-neutral-300 opacity-80',
            ]"
            :style="{
              transform: `translate(calc(-50% + ${currentPolarLayouts[idx]?.x || 0}px), calc(-50% + ${currentPolarLayouts[idx]?.y || 0}px)) scale(${hoveredIndex === idx ? 1.15 : 1})`,
            }"
          >
            <div :class="[f.icon, 'text-2xl text-cyan-400']" />
            <span class="mt-0.5 text-[11px] font-bold">{{ f.label }}</span>
            <span class="text-[8px] text-neutral-400 font-mono">{{ f.sub }}</span>
          </div>
        </template>

        <!-- ── LEVEL 2: SNAP / ALIGNMENT RADIAL WHEEL (8 Slices) ──────────── -->
        <template v-else-if="subMenuMode === 'align'">
          <div
            v-for="(dir, idx) in ALIGN_SLICES"
            :key="dir.id"
            :class="[
              'pointer-events-none absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2',
              'flex flex-col items-center justify-center select-none',
              'transition-all duration-150',
              hoveredIndex === idx
                ? 'scale-120 text-white drop-shadow-[0_2px_10px_rgba(168,85,247,0.7)]'
                : 'text-neutral-300 opacity-80',
            ]"
            :style="{
              transform: `translate(calc(-50% + ${currentPolarLayouts[idx]?.x || 0}px), calc(-50% + ${currentPolarLayouts[idx]?.y || 0}px)) scale(${hoveredIndex === idx ? 1.2 : 1})`,
            }"
          >
            <div :class="[dir.icon, 'text-2xl']" />
          </div>
        </template>

        <!-- ── LEVEL 2: MODE SELECTION RADIAL WHEEL (4 Slices) ────────────── -->
        <template v-else-if="subMenuMode === 'mode'">
          <div
            v-for="(m, idx) in MODE_SLICES"
            :key="m.id"
            :class="[
              'pointer-events-none absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2',
              'flex flex-col items-center justify-center select-none',
              'transition-all duration-150',
              hoveredIndex === idx
                ? 'scale-115 text-white drop-shadow-[0_2px_10px_rgba(16,185,129,0.7)]'
                : 'text-neutral-300 opacity-80',
            ]"
            :style="{
              transform: `translate(calc(-50% + ${currentPolarLayouts[idx]?.x || 0}px), calc(-50% + ${currentPolarLayouts[idx]?.y || 0}px)) scale(${hoveredIndex === idx ? 1.15 : 1})`,
            }"
          >
            <div :class="[m.icon, 'text-2xl']" />
            <span class="mt-0.5 text-[11px] font-bold">{{ m.label }}</span>
            <span class="text-[8px] font-mono" :class="m.active ? 'text-emerald-400 font-bold' : 'text-neutral-400'">{{ m.sub }}</span>
            <div v-if="m.active" class="mt-0.5 size-1.5 rounded-full bg-emerald-400 shadow-[0_0_6px_rgba(52,211,153,0.9)]" />
          </div>
        </template>

        <!-- ── LEVEL 2: LAYERS RADIAL WHEEL (2 Half-Slices) ───────────────── -->
        <template v-else-if="subMenuMode === 'layers'">
          <div
            v-for="(layer, idx) in LAYER_SLICES"
            :key="layer.id"
            :class="[
              'pointer-events-none absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2',
              'flex flex-col items-center justify-center select-none',
              'transition-all duration-150',
              hoveredIndex === idx
                ? 'scale-115 text-white drop-shadow-[0_2px_10px_rgba(236,72,153,0.7)]'
                : 'text-neutral-300 opacity-80',
            ]"
            :style="{
              transform: `translate(calc(-50% + ${currentPolarLayouts[idx]?.x || 0}px), calc(-50% + ${currentPolarLayouts[idx]?.y || 0}px)) scale(${hoveredIndex === idx ? 1.15 : 1})`,
            }"
          >
            <div :class="[layer.icon, 'text-2xl']" />
            <span class="mt-0.5 text-[10px] font-bold uppercase">{{ layer.label }}</span>
            <span
              :class="[
                'text-[8px] font-mono px-1.5 py-0.2 rounded-full mt-0.5',
                layer.active ? 'bg-emerald-500/20 text-emerald-400 border border-emerald-500/30' : 'bg-red-500/20 text-red-400 border border-red-500/30',
              ]"
            >
              {{ layer.status }}
            </span>
          </div>
        </template>

        <!-- ── LEVEL 2: MONITOR RADIAL WHEEL (N Slices) ───────────────────── -->
        <template v-else-if="subMenuMode === 'monitor'">
          <div
            v-for="(m, idx) in MONITOR_SLICES"
            :key="m.id"
            :class="[
              'pointer-events-none absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2',
              'flex flex-col items-center justify-center select-none',
              'transition-all duration-150',
              hoveredIndex === idx
                ? 'scale-115 text-white drop-shadow-[0_2px_10px_rgba(245,158,11,0.7)]'
                : 'text-neutral-300 opacity-80',
            ]"
            :style="{
              transform: `translate(calc(-50% + ${currentPolarLayouts[idx]?.x || 0}px), calc(-50% + ${currentPolarLayouts[idx]?.y || 0}px)) scale(${hoveredIndex === idx ? 1.15 : 1})`,
            }"
          >
            <div class="i-ph:desktop text-2xl" />
            <span class="mt-0.5 text-[10px] font-bold">{{ m.label }}</span>
            <span v-if="m.sub" class="text-[7px] text-neutral-400 font-mono">{{ m.sub }}</span>
            <span v-if="m.active" class="text-[7px] text-amber-400 font-bold uppercase">Active</span>
          </div>
        </template>

        <!-- Center Hub (Cancel / Back / Center Action) -->
        <button
          class="center-hub absolute left-1/2 top-1/2 size-12 flex cursor-pointer items-center justify-center border border-white/20 rounded-full bg-slate-900/90 text-neutral-400 shadow-xl backdrop-blur-xl transition-all duration-150 -translate-x-1/2 -translate-y-1/2 active:scale-90 hover:scale-105 hover:border-white/40 hover:bg-slate-800 hover:text-white"
          :title="subMenuMode === 'none' ? 'Close Radial Menu' : subMenuMode === 'align' ? 'Center Snap / Back' : 'Back to Main Wheel'"
          @click="handleCenterHubClick"
        >
          <div
            :class="[
              subMenuMode === 'none'
                ? 'i-solar:close-circle-bold text-xl'
                : subMenuMode === 'align'
                  ? 'i-ph:circle text-xl text-purple-400'
                  : 'i-solar:arrow-left-linear text-lg text-sky-400',
            ]"
          />
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.radial-menu-root {
  transform-style: preserve-3d;
  will-change: transform;
}
</style>

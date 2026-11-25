// Dahlia: the curated dances Beat Sync can pick from, by energy tier. The tier ids and their dance names are
// Dahlia's own: DAHLIA_DANCE_TIERS in packages/stage-ui-three/src/components/dahlia-dance.ts stays the source of
// truth for which dances fit calm, medium and intense music (and danceTier there stays the one that maps an energy
// to a tier), so this file keeps the same names and does not re-add a tier system. Ported from dasilva333/airi
// 4ead56069 (Control Strip BeatSync popover + curated VRM dance clips), with the fork's camelCase VRMA keys wired
// to Dahlia's snake_case library dances instead.

export type BeatSyncEnergyTier = 'calm' | 'medium' | 'intense'

export const BEAT_SYNC_ENERGY_TIERS: readonly BeatSyncEnergyTier[] = ['calm', 'medium', 'intense']

export type BeatSyncVrmClipTiers = Record<BeatSyncEnergyTier, string[]>

/** The dances of each tier, by their names in Dahlia's animation library (see DAHLIA_DANCE_TIERS). */
export const DEFAULT_BEAT_SYNC_VRM_CLIP_TIERS: BeatSyncVrmClipTiers = {
  calm: ['ladylake', 'arms_swing', 'magic_eye_wink', 'showcase'],
  medium: ['ai_cat_dance', 'arms_up_down_dance', 'kawaii_kaiwai', 'tetris'],
  intense: ['bling_bang', 'crab_dance', 'hito_mania', 'humans_are_just_cylinders'],
}

export const BUILTIN_BEAT_SYNC_DANCE_KEYS: readonly string[] = [
  ...DEFAULT_BEAT_SYNC_VRM_CLIP_TIERS.calm,
  ...DEFAULT_BEAT_SYNC_VRM_CLIP_TIERS.medium,
  ...DEFAULT_BEAT_SYNC_VRM_CLIP_TIERS.intense,
]

/** The name a dance clip goes by in the UI: 'ai_cat_dance' reads 'Ai Cat Dance'. */
export function formatBeatSyncClipLabel(key: string): string {
  return key
    .replace(/[_-]+/g, ' ')
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .replace(/\b\w/g, c => c.toUpperCase())
}

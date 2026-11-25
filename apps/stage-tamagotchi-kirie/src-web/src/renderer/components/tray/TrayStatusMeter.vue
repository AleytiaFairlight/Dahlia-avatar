<script setup lang="ts">
import { useI18n } from 'vue-i18n'

defineProps<{
  label: string
  /** Formatted share text, or null when the host has no reading. */
  text: string | null
  /** 0-100 bar fill, or null when the host has no reading. */
  bar: number | null
}>()

const { t } = useI18n()
</script>

<template>
  <div class="flex flex-col gap-1 text-sm">
    <div class="flex items-baseline justify-between gap-2">
      <dt class="opacity-70">
        {{ label }}
      </dt>
      <dd>{{ text ?? t('tamagotchi.electron.tray.status.unavailable') }}</dd>
    </div>
    <div
      class="h-1.5 w-full overflow-hidden rounded-full bg-black/10 dark:bg-white/10"
      role="progressbar"
      :aria-label="label"
      :aria-valuenow="bar ?? undefined"
      aria-valuemin="0"
      aria-valuemax="100"
    >
      <div
        class="h-full rounded-full bg-current transition-[width] duration-500"
        :style="{ width: `${bar ?? 0}%`, opacity: bar == null ? 0.25 : 1 }"
      />
    </div>
  </div>
</template>

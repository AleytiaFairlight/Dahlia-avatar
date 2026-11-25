<script setup lang="ts">
// Kirie tray CHAT tab: the desktop chat with its header controls, for the
// tray companion shell. The tab reaches the host only through
// `../../host-context/tray-chat` (full-chat open), so it stays free of
// transport details. The shell owns the close button.

import { useI18n } from 'vue-i18n'

import ChatSpeechMuteButton from '../chat-window/chat-speech-mute-button.vue'
import InteractiveArea from '../InteractiveArea.vue'

import { useHostTrayChat } from '../../host-context/tray-chat'

defineOptions({ name: 'TrayChatTab' })

const props = defineProps<{
  /** Tells the shell the full chat opened through the host. */
  onFullChatOpened?: () => void
}>()

const { t } = useI18n()
const { openFullChat } = useHostTrayChat()

async function handleOpenFullChat() {
  try {
    await openFullChat()
  }
  catch (error) {
    // The tab stays open when the full chat cannot: the failure is the
    // host's to report, not a reason to lose the popover.
    console.warn('[tray-chat-tab] Failed to open the full chat:', error)
    return
  }
  props.onFullChatOpened?.()
}
</script>

<template>
  <div
    data-testid="tray-chat-tab"
    :class="['h-full flex flex-col min-h-[320px]']"
  >
    <!-- Header controls: voice mute and open the full chat. -->
    <div :class="['flex shrink-0 items-center gap-1 pb-2']">
      <ChatSpeechMuteButton variant="dock" />
      <span :class="['flex-1']" aria-hidden="true" />
      <button
        type="button"
        data-testid="tray-chat-tab-open-full"
        :title="t('tamagotchi.stage.quick-chat.full')"
        :aria-label="t('tamagotchi.stage.quick-chat.full')"
        :class="[
          'size-7 flex items-center justify-center rounded-md transition-colors cursor-pointer',
          'text-neutral-500 hover:bg-neutral-200 hover:text-neutral-800 dark:text-neutral-400 dark:hover:bg-neutral-800 dark:hover:text-neutral-100',
        ]"
        @click="handleOpenFullChat"
      >
        <span :class="['i-solar:maximize-square-minimalistic-linear size-4']" aria-hidden="true" />
      </button>
    </div>

    <!-- The desktop chat, like the quick-chat page embeds it. -->
    <InteractiveArea :class="['min-h-0 flex-1']" />
  </div>
</template>

<script setup lang="ts">
import { useElectronEventaInvoke } from '@proj-airi/electron-vueuse'
import { isElectronWindow } from '@proj-airi/stage-shared'
import { ChatSessionsDrawer } from '@proj-airi/stage-ui/components'
import { useAiriCardStore } from '@proj-airi/stage-ui/stores/modules/airi-card'
import { useLocalStorage } from '@vueuse/core'
import { storeToRefs } from 'pinia'
import { computed, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'

import ChatSpeechMuteButton from '../components/chat-window/chat-speech-mute-button.vue'
import ChatWindowStyleMenu from '../components/chat-window/chat-window-style-menu.vue'
import InteractiveArea from '../components/InteractiveArea.vue'
import WindowTitleBar from '../components/Window/TitleBar.vue'
import ChatPageShell from './chat-page-shell.vue'

import { electronOpenSettings } from '../../shared/eventa'
import { chatHeaderButtonClass } from '../components/chat-window/chat-header-button'
import { useChatDraftHandover } from '../composables/use-chat-draft-handover'

const { activeCard } = storeToRefs(useAiriCardStore())
const hasNativeControls = isElectronWindow(window) && window.platform === 'darwin'
const interactiveArea = useTemplateRef<InstanceType<typeof InteractiveArea>>('interactive-area')
const openSettings = useElectronEventaInvoke(electronOpenSettings)
const { t } = useI18n()
const sessionsCollapsed = useLocalStorage('chat-window/legacy/sessions-collapsed', false)
const sessionsToggleLabel = computed(() => sessionsCollapsed.value
  ? t('tamagotchi.stage.chat-window.sessions-sidebar.show')
  : t('tamagotchi.stage.chat-window.sessions-sidebar.hide'))

useChatDraftHandover(interactiveArea)
</script>

<template>
  <ChatPageShell>
    <WindowTitleBar
      transparent
      :title="activeCard?.name || 'Dahlia'"
      :class="{ 'pl-20!': hasNativeControls }"
      icon="i-solar:chat-line-bold"
    >
      <template #leading>
        <button
          type="button"
          aria-controls="desktop-chat-sessions"
          :aria-expanded="!sessionsCollapsed"
          :aria-label="sessionsToggleLabel"
          :title="sessionsToggleLabel"
          :class="chatHeaderButtonClass()"
          @click="sessionsCollapsed = !sessionsCollapsed"
        >
          <div :class="sessionsCollapsed ? 'i-mingcute:layout-leftbar-open-line' : 'i-mingcute:layout-leftbar-close-line'" />
        </button>
      </template>
      <template #actions>
        <ChatSpeechMuteButton />
        <ChatWindowStyleMenu />
      </template>
    </WindowTitleBar>
    <!--
      The layout of a messenger: the conversations of the current character, then the chat. The
      conversations stay at every window width, like the channel list of Discord. The title bar
      is one surface. On macOS it shows the window glass. The conversations and the chat
      share one solid card that floats 6px inside the frame. Two shades separate them, so they need no divider line.
    -->
    <div :class="['h-full min-h-0 flex pb-1.5 pr-1.5']">
      <div
        data-testid="desktop-chat-card"
        :class="['min-w-0 flex flex-1 overflow-hidden rounded-lg shadow-sm']"
      >
        <div
          id="desktop-chat-sessions"
          :inert="sessionsCollapsed"
          :class="[
            'h-full shrink-0 overflow-hidden bg-neutral-50 dark:bg-neutral-800',
            'transition-[width] duration-340 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
            sessionsCollapsed ? 'w-0' : 'w-60',
          ]"
        >
          <ChatSessionsDrawer
            desktop-mode="inline"
            desktop
            :class="[
              'w-60 pr-2',
              'transition-opacity duration-340 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
              sessionsCollapsed ? 'opacity-0' : 'opacity-100',
            ]"
            @open-character-settings="characterId => openSettings({ route: `/settings/airi-card/${encodeURIComponent(characterId)}` })"
          />
        </div>
        <!--
          The chat area has two root elements, so it takes no class. This wrapper paints its shade.
        -->
        <div :class="['h-full min-w-0 flex-1 bg-white dark:bg-neutral-900']">
          <InteractiveArea
            ref="interactive-area"
            :class="['interaction-area block h-full w-full transition-opacity duration-250']"
          />
        </div>
      </div>
    </div>
  </ChatPageShell>
</template>

<route lang="yaml">
meta:
  layout: stage
</route>

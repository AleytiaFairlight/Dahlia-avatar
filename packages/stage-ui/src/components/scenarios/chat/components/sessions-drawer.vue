<script setup lang="ts">
import type { ChatSessionMeta, ChatSessionSummary } from '../../../../types/chat-session'
import type { SessionRow } from './sessions-list.vue'

import { useNow } from '@vueuse/core'
import { compareDesc, max } from 'date-fns'
import { storeToRefs } from 'pinia'
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'

import SessionsDialog from './sessions-dialog.vue'

import { useAnalytics } from '../../../../composables/use-analytics'
import { useBreakpoints } from '../../../../composables/use-breakpoints'
import { extractMessageText } from '../../../../libs/chat-sync'
import { useChatStore } from '../../../../stores/chat'
import { useChatSessionStore } from '../../../../stores/chat/session-store'
import { summarizeSessionMessages } from '../../../../stores/chat/session-summary'
import { useDahliaChatIdentity } from '../../../../stores/dahlia-chat-sync'
import { useAiriCardStore } from '../../../../stores/modules/airi-card'
import { useConsciousnessStore } from '../../../../stores/modules/consciousness'
import { formatSessionFullTime, formatSessionRowTime } from './session-time'

const props = withDefaults(defineProps<{
  desktopMode?: 'dialog' | 'popover' | 'inline'
  /** The host is a desktop window. A narrow desktop window then keeps the desktop surfaces and never shows the phone drawer. */
  desktop?: boolean
}>(), {
  desktopMode: 'dialog',
  desktop: false,
})

const emit = defineEmits<{
  /** The user asked for the settings of the character. The host opens them, because each app opens settings its own way. */
  openCharacterSettings: [characterId: string]
}>()

const showDialog = defineModel({ type: Boolean, default: false, required: false })

const { isDesktop } = useBreakpoints()
const { t, locale } = useI18n()
const now = useNow({ interval: 60_000 })

const chatSession = useChatSessionStore()
const chat = useChatStore()
const { sessionMetas, sessionMessages, activeSessionId } = storeToRefs(chatSession)
const { activeCardId } = storeToRefs(useAiriCardStore())
// Dahlia: the chats belong to the person of the Dahlia key, as in the chat session store.
const { userId } = useDahliaChatIdentity()
const { activeModel } = storeToRefs(useConsciousnessStore())
const { trackChatSessionSelected, trackChatSessionStarted, trackConversationRenamed } = useAnalytics()

// Creating includes persistence and cloud reconciliation, so prevent a
// second click from creating an orphan session while the first is pending.
const isCreatingSession = ref(false)

const currentCharacterId = computed(() => activeCardId.value || 'default')

// Keep another account's sessions hidden while an account swap rehydrates.
// Background recipe sessions are hidden too. Their results reach the conversation as notices.
const ownedSessions = computed(() => {
  const effectiveUserId = userId.value || 'local'
  return Object.values(sessionMetas.value).filter(meta => meta.userId === effectiveUserId && !meta.hidden)
})

/**
 * The summary of a conversation for its row. Loaded messages give the newest summary, for example while a reply
 * streams in. A conversation that is not loaded uses the summary that its metadata stores, so the list needs no
 * message records.
 */
function summaryFor(meta: ChatSessionMeta): ChatSessionSummary {
  const loaded = sessionMessages.value[meta.sessionId]
  return loaded?.length ? summarizeSessionMessages(loaded) : meta.summary ?? {}
}

/**
 * The title of a row: the title of the conversation, else its first message.
 *
 * @example
 * previewFor({ title: 'Moon notes', ...meta }, {})
 * // => 'Moon notes'
 */
function previewFor(meta: ChatSessionMeta, summary: ChatSessionSummary): string {
  if (meta.title)
    return meta.title
  if (summary.firstText)
    return summary.firstText
  // The stored summary can predate what is loaded, so read fresh messages directly before giving up.
  for (const message of sessionMessages.value[meta.sessionId] ?? []) {
    if (message.role === 'system')
      continue
    const trimmed = extractMessageText(message).replace(/\s+/g, ' ').trim()
    if (trimmed)
      return trimmed.length > 80 ? `${trimmed.slice(0, 80)}…` : trimmed
  }
  return t('stage.chat.sessions.new-chat-fallback')
}

const rows = computed<SessionRow[]>(() => {
  const referenceTime = max([now.value, Date.now()])
  return ownedSessions.value
    .map((meta) => {
      const summary = summaryFor(meta)
      return { meta, summary, activityAt: summary.lastAt ?? meta.createdAt }
    })
    .sort((first, second) => compareDesc(first.activityAt, second.activityAt))
    .map(({ meta, summary, activityAt }) => ({
      meta,
      preview: previewFor(meta, summary),
      isActive: meta.sessionId === activeSessionId.value,
      activityAt,
      activityAtLabel: formatSessionRowTime(activityAt, referenceTime, locale.value),
      activityAtTitle: formatSessionFullTime(activityAt, locale.value),
    }))
})

async function selectSession(sessionId: string) {
  const selectedRow = rows.value.find(row => row.meta.sessionId === sessionId)
  if (sessionId !== activeSessionId.value && selectedRow) {
    trackChatSessionSelected({
      source: 'sessions_drawer',
      message_count: (sessionMessages.value[sessionId] ?? []).filter(message => message.role !== 'system').length,
      cloud_synced: !!selectedRow.meta.cloudChatId,
    })
  }
  await chatSession.setActiveSession(sessionId)
  showDialog.value = false
}

async function startNewSession() {
  if (isCreatingSession.value)
    return
  isCreatingSession.value = true
  try {
    const characterId = currentCharacterId.value
    const selectionBeforeCreation = activeSessionId.value
    // Creation runs in the synchronized leader, while navigation belongs to
    // this window. Activating inside createSession would navigate the leader.
    const sessionId = await chatSession.createSession(characterId, { setActive: false })
    // Rows remain interactive while creation is persisted in the leader. Do
    // not let that stale continuation replace a newer local user selection.
    if (activeSessionId.value === selectionBeforeCreation)
      await chatSession.setActiveSession(sessionId)
    // Store-created sessions also include restore and fork flows; only this
    // user action belongs in the retention denominator.
    trackChatSessionStarted(activeModel.value || 'unknown')
    showDialog.value = false
  }
  finally {
    isCreatingSession.value = false
  }
}

async function renameSession(payload: { sessionId: string, title: string }) {
  if (!await chatSession.renameSession(payload.sessionId, payload.title))
    return

  trackConversationRenamed({
    conversation_id: payload.sessionId,
    source: 'sessions_drawer',
  })
}

// Per-open generation counter. The batch loadSession loop checks this before
// each batch so closing the drawer mid-load aborts cleanly instead of
// continuing to hydrate sessions the user has navigated away from. Without
// this, a session deleted from outside while the batch was running could be
// re-added to `loadedSessions` as a phantom entry.
let openGeneration = 0

watch(showDialog, async (open) => {
  if (!open)
    return
  openGeneration += 1
  const myGeneration = openGeneration
  const knownSessionIds = ownedSessions.value.map(meta => meta.sessionId)
  // Bounded concurrency keeps a long history list from spawning a hundred
  // simultaneous IndexedDB transactions; 4 in flight is plenty for a list
  // that the user is about to scroll.
  const batchSize = 4
  for (let i = 0; i < knownSessionIds.length; i += batchSize) {
    if (myGeneration !== openGeneration || !showDialog.value)
      return
    await Promise.all(knownSessionIds.slice(i, i + batchSize).map(id => chatSession.loadSession(id)))
  }
})
</script>

<template>
  <SessionsDialog
    v-model:open="showDialog"
    :rows="rows"
    :is-desktop="props.desktop || isDesktop"
    :is-creating-session="isCreatingSession"
    :desktop-mode="props.desktopMode"
    @new-session="startNewSession"
    @select-session="selectSession"
    @delete-session="chat.deleteSession"
    @delete-sessions="chat.deleteSessions"
    @rename-session="renameSession"
    @open-character="emit('openCharacterSettings', currentCharacterId)"
  >
    <template #trigger>
      <slot name="trigger" />
    </template>
  </SessionsDialog>
</template>

<script setup lang="ts">
import type { ChatHistoryItem } from '../../../../types/chat'
import type { ChatSessionMeta, ChatSessionSummary } from '../../../../types/chat-session'
import type { SessionRow } from './sessions-list.vue'

import { errorMessageFrom } from '@moeru/std'
import { useNow } from '@vueuse/core'
import { compareDesc, max, startOfDay } from 'date-fns'
import { isEqual } from 'es-toolkit'
import { storeToRefs } from 'pinia'
import { computed, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { toast } from 'vue-sonner'

import SessionsDialog from './sessions-dialog.vue'

import { useAnalytics } from '../../../../composables/use-analytics'
import { useBreakpoints } from '../../../../composables/use-breakpoints'
import { chatSessionsRepo } from '../../../../database/repos/chat-sessions.repo'
import { extractMessageText } from '../../../../libs/chat-sync'
import { useChatStore } from '../../../../stores/chat'
import { normalizeSessionQuery, searchSessions } from '../../../../stores/chat/session-search'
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

/**
 * The search of the list. The list sets it when the typing pauses, and the rows below show only the conversations that
 * match it.
 */
const searchQuery = ref('')
const searchActive = computed(() => normalizeSessionQuery(searchQuery.value) !== '')

/**
 * The stored messages of conversations that are not loaded, read for the search. Each entry keeps the `updatedAt` of
 * the metadata that it was read with, so a conversation that changed since then is read again. The cache lives while
 * the search does, and an empty search drops it.
 */
const storedMessages = shallowRef(new Map<string, { updatedAt: number, messages?: ChatHistoryItem[] }>())
const searchLoading = shallowRef(false)
// Each read of the stored messages has a number. A read that a newer read or an empty search replaced is dropped.
let searchRead = 0

watch([searchActive, ownedSessions], async ([active, metas]) => {
  const read = ++searchRead
  if (!active) {
    storedMessages.value = new Map()
    searchLoading.value = false
    return
  }
  const missing = metas.filter(meta => !sessionMessages.value[meta.sessionId]?.length
    && storedMessages.value.get(meta.sessionId)?.updatedAt !== meta.updatedAt)
  if (missing.length === 0)
    return
  searchLoading.value = true
  try {
    const records = await Promise.all(missing.map(async meta => ({
      meta,
      messages: await chatSessionsRepo.getSessionMessages(meta.sessionId),
    })))
    if (read !== searchRead)
      return
    const next = new Map(storedMessages.value)
    for (const { meta, messages } of records)
      next.set(meta.sessionId, { updatedAt: meta.updatedAt, messages })
    storedMessages.value = next
  }
  catch (error) {
    // The search still matches titles and loaded conversations, so a failed read only narrows the results.
    toast.error(t('stage.chat.sessions.search-failed'), { description: errorMessageFrom(error) })
  }
  finally {
    if (read === searchRead)
      searchLoading.value = false
  }
}, { immediate: true })

/** The conversations that match the search, with the reason of each match. Loaded messages win over stored ones. */
const searchMatches = computed(() => {
  if (!searchActive.value)
    return undefined
  return searchSessions(searchQuery.value, ownedSessions.value.map((meta) => {
    const loaded = sessionMessages.value[meta.sessionId]
    return {
      sessionId: meta.sessionId,
      title: previewFor(meta, summaryFor(meta)),
      messages: loaded?.length ? loaded : storedMessages.value.get(meta.sessionId)?.messages,
    }
  }))
})

/**
 * The two times of each row, by the time of its last message. Most work of a row is in them, so each time is formatted
 * once for a day and a locale. The short time depends only on the calendar day of the reference time.
 */
const rowTimes = new Map<number, Pick<SessionRow, 'activityAtLabel' | 'activityAtTitle'>>()
let rowTimesFor = ''
function rowTimesOf(activityAt: number, referenceTime: Date, localeName: string) {
  const formatFor = `${localeName} ${startOfDay(referenceTime).getTime()}`
  if (formatFor !== rowTimesFor) {
    rowTimes.clear()
    rowTimesFor = formatFor
  }
  let times = rowTimes.get(activityAt)
  if (!times) {
    times = {
      activityAtLabel: formatSessionRowTime(activityAt, referenceTime, localeName),
      activityAtTitle: formatSessionFullTime(activityAt, localeName),
    }
    rowTimes.set(activityAt, times)
  }
  return times
}

/**
 * The rows of the conversations, newest first. A row that reads the same as before stays the same object, so a new
 * message renders only the rows that it changes, also in a list of hundreds of conversations. A window that follows the
 * leader gets new meta objects with each update, so the rows compare by value.
 */
const rows = computed<SessionRow[]>((previous) => {
  const referenceTime = max([now.value, Date.now()])
  const matches = searchMatches.value
  const before = new Map(previous?.map(row => [row.meta.sessionId, row]))
  return ownedSessions.value
    .filter(meta => !matches || matches.has(meta.sessionId))
    .map((meta) => {
      const summary = summaryFor(meta)
      return { meta, summary, activityAt: summary.lastAt ?? meta.createdAt }
    })
    .sort((first, second) => compareDesc(first.activityAt, second.activityAt))
    .map(({ meta, summary, activityAt }) => {
      const row: SessionRow = {
        meta,
        preview: previewFor(meta, summary),
        isActive: meta.sessionId === activeSessionId.value,
        activityAt,
        ...rowTimesOf(activityAt, referenceTime, locale.value),
      }
      const kept = before.get(meta.sessionId)
      return kept && isEqual(kept, row) ? kept : row
    })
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
  if (!open) {
    // A list that closes ends its search, so the next open shows every conversation again.
    searchQuery.value = ''
    return
  }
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
    v-model:query="searchQuery"
    :rows="rows"
    :is-desktop="props.desktop || isDesktop"
    :is-creating-session="isCreatingSession"
    :searching="searchLoading"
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

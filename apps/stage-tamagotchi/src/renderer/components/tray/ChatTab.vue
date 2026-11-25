<script setup lang="ts">
import type { ChatHistoryReplyPayload, ChatImageAttachment } from '@proj-airi/stage-ui/components/scenarios/chat'
import type { ChatHistoryItem } from '@proj-airi/stage-ui/types/chat'
import type { ChatToolReference } from '@proj-airi/stage-ui/types/chat'

import { useChatToolCallRerun } from '@proj-airi/stage-layouts/composables/useChatToolCallRerun'
import { ChatHistory } from '@proj-airi/stage-ui/components'
import { ChatComposerVoiceInput, ChatImageAttachmentPreview, ChatProviderSetupCallout, ChatReplyPreview, useChatComposer, useChatImages, useDahliaHistoryActions } from '@proj-airi/stage-ui/components/scenarios/chat'
import { useChatStore } from '@proj-airi/stage-ui/stores/chat'
import { useChatSessionStore } from '@proj-airi/stage-ui/stores/chat/session-store'
import { useChatStreamStore } from '@proj-airi/stage-ui/stores/chat/stream-store'
import { useSpeechOutputControlStore } from '@proj-airi/stage-ui/stores/speech-output-control'
import { BasicTextarea } from '@proj-airi/ui'
import { storeToRefs } from 'pinia'
import { computed, nextTick, onMounted, shallowRef, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'

import { artistryToolReferences } from '../../stores/tools'

// Port of dasilva333/airi's tray CHAT TAB (Electron):
// - f0431b941: real chat history, whisper (voice-dictation) composer, voice mute.
// - 556b712c0: user-bubble chromatic contrast + trailing markdown margin reset.
// - 2e3b5eb7f: ChatTab refinements (synced-notice removal; header pills live in tray.vue).
// The sticker avatar (relu-sticker art) is AIRI art and is intentionally omitted.
// BeamAvatar, Live2D, analytics and sign-in are skipped. tray.vue is owned by
// another agent: this tab mounts with no props and talks only to Dahlia's
// chat stores, the same sources the desktop chat uses.

const props = withDefaults(defineProps<{
  /** Tool references offered on sends. Defaults to the desktop chat's references. */
  tools?: ChatToolReference[]
}>(), {
  tools: () => artistryToolReferences,
})

const emit = defineEmits<{
  /** A composer submission was sent. */
  (e: 'sent'): []
  /**
   * The tab cannot open this itself, so the host (tray.vue) opens settings.
   * Emitted by the provider callout (no route) and the voice input (hearing route).
   */
  (e: 'configure', route?: '/settings/modules/hearing' | '/settings/modules/hearing/transcriber'): []
}>()

const { t } = useI18n()

const chatStore = useChatStore()
const chatSession = useChatSessionStore()
const chatStream = useChatStreamStore()
const speechOutput = useSpeechOutputControlStore()

const { activeSessionId, messages } = storeToRefs(chatSession)
const { streamingMessage } = storeToRefs(chatStream)
const { activeChatReady: chatReady, activeTurns } = storeToRefs(chatStore)
const { speechMuted } = storeToRefs(speechOutput)

const historyMessages = computed(() => messages.value)

onMounted(async () => {
  // Dahlia's public equivalent of upstream's ensureActiveSessionForCharacter:
  // resolves the character's session, then refreshes the outbox and cloud sync.
  await chatSession.ensureCurrentSession()
})

const composer = useChatComposer<ChatImageAttachment>({
  activeSessionId,
  // Each chat surface keeps its own unsent text across a restart.
  draftStorageKey: 'dahlia/chat-draft/tray',
  send: submission => chatStore.send({
    sessionId: submission.sessionId,
    text: submission.text,
    replyToMessageId: submission.replyToMessageId,
    attachments: submission.attachments.map(attachment => ({
      type: attachment.type,
      data: attachment.data,
      mimeType: attachment.mimeType,
    })),
    tools: props.tools,
  }),
})
const {
  attachments,
  clearReplyForMessage,
  draft: messageInput,
  isComposing,
  removeAttachment,
  replyTarget,
  selectReply,
} = composer
const { addFiles: handleFilePaste, error: imageError, pending: pendingImages, selectFiles: handleFileSelect } = useChatImages(composer, () => activeSessionId.value)

const hasSubmission = computed(() => messageInput.value.trim().length > 0 || attachments.value.length > 0)
const generating = computed(() => activeTurns.value.some(turn => turn.sessionId === activeSessionId.value))
const speechActive = computed(() => speechOutput.activeTurns.some(turn => turn.sessionId === activeSessionId.value))
// The stop action replaces the send button only while a response is active
// and the composer is empty, mirroring the desktop chat's interruption.
const showStopAction = computed(() => (generating.value || speechActive.value) && !hasSubmission.value)

const voiceInput = useTemplateRef<InstanceType<typeof ChatComposerVoiceInput>>('voice-input')
const voiceSurface = useTemplateRef<HTMLElement>('voice-surface')
const voiceAttachment = useTemplateRef<HTMLElement>('voice-attachment')
const fileInput = useTemplateRef<HTMLInputElement>('file-input')
/** A recording bar covers the input, so the text hides under it. */
const voiceCovering = shallowRef(false)
/** A recording is open. Its transcript is not in the text yet, so send waits. */
const voiceRecording = shallowRef(false)
/** A recorded voice message waits for the send button. It sends without text. */
const voicePending = shallowRef(false)

const { rerunToolCall } = useChatToolCallRerun()
const historyActions = useDahliaHistoryActions({
  sessionId: () => activeSessionId.value,
  retry: index => handleRetryMessage(index),
})

async function stopSpeech() {
  try {
    await speechOutput.requestStopSpeaking({ reason: 'manual-chat', sessionId: activeSessionId.value })
  }
  catch (error) {
    console.warn('[TrayChatTab] Could not stop speech:', error)
  }
}

// Voice-mute control (f0431b941): muting also stops the current generation,
// so Dahlia never keeps talking over a muted tray.
async function toggleVoiceMute() {
  const muted = !speechMuted.value
  speechOutput.setSpeechMuted(muted)
  if (muted)
    await stopSpeech()
}

async function handleSend() {
  // The draft stays in the composer while the setup callout is shown.
  if (voiceRecording.value || pendingImages.value || !chatReady.value)
    return

  // A waiting voice message takes the composer text into the same user message.
  const voice = await voiceInput.value?.sendPending(messageInput.value)
  if (voice === 'sent')
    messageInput.value = ''
  // A failed send keeps the text for a retry. A send that still runs clears it itself.
  if (voice && voice !== 'none')
    return

  // Sending while she speaks interrupts her first, like the desktop chat.
  if (generating.value || speechActive.value)
    await stopSpeech()

  const result = await composer.submit()
  if (result === 'sent')
    emit('sent')
}

async function handleDeleteMessage(payload: { message: ChatHistoryItem, index: number }) {
  await chatSession.deleteMessage({
    sessionId: activeSessionId.value,
    messageId: payload.message?.id,
    index: payload.index,
  })
  clearReplyForMessage(payload.message)
}

async function handleRetryMessage(index: number) {
  await chatStore.retry({
    sessionId: activeSessionId.value,
    index,
    tools: props.tools,
  })
}

async function handleReplyMessage(payload: ChatHistoryReplyPayload) {
  selectReply(payload)
  await nextTick()
  focusComposer()
}

async function handleCancelReply() {
  composer.clearReply()
  await nextTick()
  focusComposer()
}

function focusComposer() {
  voiceSurface.value?.querySelector('textarea')?.focus()
}

function handleMessageInputKeydown(event: KeyboardEvent) {
  if (isComposing.value || event.key !== 'Enter')
    return

  if (!event.shiftKey && !event.ctrlKey && !event.metaKey) {
    event.preventDefault()
    void handleSend()
  }
}

defineExpose({ focusComposer, speechMuted, toggleVoiceMute })
</script>

<template>
  <div data-testid="tray-chat-tab" :class="['h-full min-h-0 flex flex-col overflow-hidden']">
    <!-- Message Timeline: the desktop chat's stores, mobile variant for the narrow popover -->
    <div :class="['min-h-0 flex-1 overflow-hidden']">
      <ChatHistory
        variant="mobile"
        :messages="historyMessages"
        :sending="generating"
        :streaming-message="streamingMessage"
        class="h-full overflow-y-auto"
        dahlia-actions
        @delete-message="handleDeleteMessage"
        @reply-message="handleReplyMessage"
        @retry-message="handleRetryMessage($event.index)"
        @tool-call-rerun="rerunToolCall"
        @edit-message="historyActions.edit"
        @branch-message="historyActions.branch"
        @trim-message="historyActions.trim"
      />
    </div>

    <!-- Sticky Bottom Composer: whisper (voice-dictation) input + voice mute -->
    <div :class="['mt-2 shrink-0 pt-1']">
      <ChatProviderSetupCallout v-if="!chatReady" @configure="emit('configure')" />
      <ChatReplyPreview :target="replyTarget" @cancel="handleCancelReply" />
      <div
        v-if="attachments.length > 0"
        :class="['flex flex-nowrap gap-2 overflow-x-auto p-1 scrollbar-none', voiceCovering && 'invisible']"
      >
        <ChatImageAttachmentPreview
          v-for="(attachment, index) in attachments"
          :key="attachment.previewId"
          :file="attachment.file"
          @remove="removeAttachment(index)"
        />
      </div>
      <div ref="voice-attachment" :class="['empty:hidden', voiceCovering && 'invisible']" />
      <p v-if="imageError" role="alert" :class="['px-1 py-0.5 text-xs text-red-600 dark:text-red-400']">
        {{ imageError }}
      </p>
      <p v-if="pendingImages" role="status" :class="['px-1 py-0.5 text-xs text-neutral-500']">
        {{ t('stage.chat.images.reading') }}
      </p>
      <div
        :class="[
          'flex items-end gap-1 rounded-xl px-1.5 py-1',
          'bg-neutral-50 border border-neutral-200/80',
          'dark:bg-neutral-900/90 dark:border-neutral-700/60',
        ]"
      >
        <button
          type="button"
          data-testid="tray-chat-attach"
          :title="t('stage.chat.images.attach')"
          :aria-label="t('stage.chat.images.attach')"
          :class="['p-1 text-neutral-400 rounded transition hover:text-neutral-700 dark:hover:text-neutral-200 cursor-pointer']"
          @click="fileInput?.click()"
        >
          <div class="i-solar:paperclip-linear h-4 w-4" />
        </button>
        <button
          type="button"
          data-testid="tray-chat-voice-mute"
          :title="t(speechMuted ? 'stage.speech-output.unmute' : 'stage.speech-output.mute')"
          :aria-label="t(speechMuted ? 'stage.speech-output.unmute' : 'stage.speech-output.mute')"
          :aria-pressed="speechMuted"
          :class="[
            'p-1 rounded transition cursor-pointer',
            speechMuted ? 'text-primary-600 dark:text-primary-400' : 'text-neutral-400 hover:text-neutral-700 dark:hover:text-neutral-200',
          ]"
          @click="toggleVoiceMute"
        >
          <div :class="[speechMuted ? 'i-solar:volume-cross-bold' : 'i-solar:volume-loud-bold', 'h-4 w-4']" />
        </button>
        <!-- The recording status covers this text while the microphone stays beside it. -->
        <div ref="voice-surface" :class="['relative min-w-0 flex-1']">
          <BasicTextarea
            v-model="messageInput"
            data-testid="tray-chat-input"
            :submit-on-enter="false"
            :readonly="voiceRecording"
            :placeholder="t('stage.message')"
            :class="[
              'w-full resize-none overflow-y-auto bg-transparent border-0 outline-none',
              'max-h-[6lh] min-h-[1lh] py-1',
              'text-xs text-neutral-900 placeholder-neutral-400',
              'dark:text-neutral-100 dark:placeholder-neutral-500',
              voiceCovering && 'invisible',
            ]"
            @keydown="handleMessageInputKeydown"
            @compositionstart="isComposing = true"
            @compositionend="isComposing = false"
            @paste-file="handleFilePaste"
          />
        </div>
        <ChatComposerVoiceInput
          ref="voice-input"
          v-model="messageInput"
          size="sm"
          :surface="voiceSurface"
          :attachment-element="voiceAttachment"
          :session-id="activeSessionId"
          :reply-to-message-id="replyTarget?.message.id"
          :tools="props.tools"
          @active-change="voiceCovering = $event"
          @recording-change="voiceRecording = $event"
          @pending-change="voicePending = $event"
          @sent="composer.clearReply()"
          @submit="handleSend"
          @configure="route => emit('configure', route)"
        />
        <button
          v-if="showStopAction"
          type="button"
          data-testid="tray-chat-stop"
          :title="t('stage.chat.actions.stop')"
          :aria-label="t('stage.chat.actions.stop')"
          :class="['p-1.5 rounded-lg bg-neutral-200 dark:bg-neutral-700 text-neutral-700 dark:text-neutral-200 transition shadow-sm cursor-pointer']"
          @click="stopSpeech"
        >
          <div class="i-solar:stop-bold h-3.5 w-3.5" />
        </button>
        <button
          v-else
          type="button"
          data-testid="tray-chat-send"
          :title="t('stage.chat.actions.send')"
          :aria-label="t('stage.chat.actions.send')"
          :disabled="voiceRecording || !!pendingImages || (!hasSubmission && !voicePending) || !chatReady"
          :class="['p-1.5 rounded-lg bg-primary-500 hover:bg-primary-600 text-white transition shadow-sm cursor-pointer disabled:opacity-40']"
          @click="handleSend"
        >
          <div class="i-solar:plain-bold h-3.5 w-3.5" />
        </button>
      </div>
      <input
        ref="file-input"
        type="file"
        accept="image/png,image/jpeg,image/webp,image/gif"
        class="hidden"
        multiple
        @change="handleFileSelect"
      >
    </div>
  </div>
</template>

<style scoped>
/*
 * Port of dasilva333/airi 556b712c0: user bubbles keep a chromatic (primary)
 * tint in the tray popover, where the card sits over live desktop content.
 * Dahlia's user-item stays neutral, so this scoped override repaints only the
 * tray's user bubbles; the utilities track her dynamic accent at build time.
 */
:deep(.chat-message-item-container[class*='bg-neutral-100']) {
  @apply border border-primary-500/30 bg-primary-50/60 px-2.5 py-2 text-sm text-neutral-900 dark:border-primary-500/30 dark:bg-primary-950/40 dark:text-neutral-100;
}

/* Port of dasilva333/airi 556b712c0: reset the trailing markdown margin. */
:deep(.markdown-content p) {
  margin-bottom: 0.5rem;
}

:deep(.markdown-content p:last-child),
:deep(.markdown-content ul:last-child),
:deep(.markdown-content ol:last-child),
:deep(.markdown-content pre:last-child),
:deep(.markdown-content blockquote:last-child) {
  margin-bottom: 0 !important;
}
</style>

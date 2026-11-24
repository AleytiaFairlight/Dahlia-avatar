import { useHostRelativeMouse } from '@proj-airi/stage-host-context'
import { useWindowSize } from '@vueuse/core'
import { defineStore } from 'pinia'
import { computed } from 'vue'

export const useWindowStore = defineStore('tamagotchi-window', () => {
  const { width, height } = useWindowSize()
  const centerPos = computed(() => ({ x: width.value / 2, y: height.value / 2 }))

  // Use window-relative mouse coordinates for the avatar's gaze.
  // The Kirie host polls the pointer and reports it relative to the window,
  // which is what the Electron build derives from screen coordinates.
  const { x: lookAtX, y: lookAtY } = useHostRelativeMouse()

  return {
    width,
    height,
    centerPos,
    lookAtX,
    lookAtY,
  }
})

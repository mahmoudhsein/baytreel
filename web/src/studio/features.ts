import { reactive } from 'vue'

/**
 * Studio parts that are built but hidden for now. Flip a flag to bring one back; nothing else needs to change.
 * - voiceNotes: recording a voice note in New note.
 * - reels: the "Make a reel" button on a post.
 */
export const studioFeatures = reactive({
  voiceNotes: true,
  reels: false,
})

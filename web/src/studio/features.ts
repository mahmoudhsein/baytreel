import { reactive } from 'vue'

/**
 * Studio parts that are built but hidden for now. Flip a flag to bring one back; nothing else needs to change.
 * - voiceNotes: recording or choosing an audio file in New note.
 * - reels: the "Make a reel" button on a post.
 */
export const studioFeatures = reactive({
  voiceNotes: false,
  reels: false,
})

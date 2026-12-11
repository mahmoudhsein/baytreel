import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import { getOverview, type FixOverview } from '@/api/fix'

/**
 * The numbers beside the Fix menu entries: changes still to review, and approved fixes not yet exported. They come
 * from the Fix overview, so the pages that load it share what they got and the menu reads it again after a change.
 */
export const useFixCountsStore = defineStore('fixCounts', () => {
  const toReview = ref(0)
  const toExport = ref(0)

  function set(overview: FixOverview) {
    toReview.value = overview.totals.openChanges
    const { approved, edited, exported } = overview.progress
    toExport.value = Math.max(0, approved + edited - exported)
  }

  async function refresh() {
    try {
      set(await getOverview())
    } catch {
      // The menu keeps its last numbers; the page being shown reports the error itself.
    }
  }

  const reset = () => {
    toReview.value = 0
    toExport.value = 0
  }

  return { toReview, toExport, set, refresh, reset, total: computed(() => toReview.value) }
})

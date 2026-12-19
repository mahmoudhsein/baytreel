import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import { getLeads, type LeadSummary } from '@/api/assistant'

/**
 * What the top bar's search and bell read: the agency's leads (already loaded by the Leads page the same way).
 * The Fix numbers come from `fixCounts`.
 */
export const useHeaderFeedStore = defineStore('headerFeed', () => {
  const leads = ref<LeadSummary[]>([])
  const loaded = ref(false)

  async function refresh() {
    try {
      leads.value = (await getLeads()).items
      loaded.value = true
    } catch {
      // The bar keeps what it had; the pages report their own errors.
    }
  }

  const reset = () => {
    leads.value = []
    loaded.value = false
  }

  /** New leads that came in on WhatsApp and nobody has opened yet. */
  const newWhatsApp = computed(
    () => leads.value.filter((l) => l.channel === 'whatsapp' && l.status === 'new').length,
  )

  return { leads, loaded, refresh, reset, newWhatsApp }
})

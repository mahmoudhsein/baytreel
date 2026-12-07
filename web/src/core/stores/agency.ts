import { ref } from 'vue'
import { defineStore } from 'pinia'
import { getAgency, type ProductName } from '@/api/agency'

/**
 * What the current agency has: its products decide which product areas the navigation shows.
 * Loaded whenever the current agency changes (sign-in, switching support views).
 */
export const useAgencyStore = defineStore('agency', () => {
  const agencyId = ref<string | null>(null)
  const products = ref<ProductName[]>([])
  /** The agency's own names from its profile, per language (empty until set). */
  const names = ref<{ en: string | null; ar: string | null }>({ en: null, ar: null })

  async function load(id: string | null) {
    agencyId.value = id
    if (!id) {
      products.value = []
      names.value = { en: null, ar: null }
      return
    }
    try {
      const agency = await getAgency()
      // A slower answer for an agency we've since left is dropped.
      if (agencyId.value === id) {
        products.value = agency.products
        names.value = { en: agency.displayNameEn ?? null, ar: agency.displayNameAr ?? null }
      }
    } catch {
      if (agencyId.value === id) products.value = []
    }
  }

  const has = (product: ProductName) => products.value.includes(product)

  /** The agency's name in the reader's language: its profile name for that language, else its account name. */
  const displayName = (locale: string, fallback: string) =>
    (locale === 'ar' ? names.value.ar : names.value.en)?.trim() || fallback

  return { agencyId, products, names, load, has, displayName }
})

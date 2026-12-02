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

  async function load(id: string | null) {
    agencyId.value = id
    if (!id) {
      products.value = []
      return
    }
    try {
      const agency = await getAgency()
      // A slower answer for an agency we've since left is dropped.
      if (agencyId.value === id) products.value = agency.products
    } catch {
      if (agencyId.value === id) products.value = []
    }
  }

  const has = (product: ProductName) => products.value.includes(product)

  return { agencyId, products, load, has }
})
